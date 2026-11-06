<#
.SYNOPSIS
  Runs the Cypress E2E suite locally against the native SQL Server instance (no Docker).

.DESCRIPTION
  1. Resets the E2E database (default FridgeFork_E2E) on the native MSSQLSERVER instance.
  2. Applies the EF Core migrations and runs `FridgeFork.Importer seed --profile e2e`
     (about 40 catalogue recipes, 40 products, the test admin with a known TOTP key, the test user).
  3. Builds the API and the web app, starts the API in the Testing environment (fake Gemini, fake Turnstile, launched,
     high rate limits) and the web app with `vite preview`, which proxies /api to the API.
  4. Runs `cypress run --e2e` (or `--component` with -Component).
  5. Stops the processes it started, whatever the result, and exits with Cypress's exit code.

  Windows authentication only, no secrets: the connection string below is the local Windows-auth one.
  Owner: qa-test. The CI job (Wave 2.4) does the same steps against a SQL Server 2025 service container.

.PARAMETER Database
  Name of the database to reset and seed. Default FridgeFork_E2E. This script DROPS it first.

.PARAMETER Server
  SQL Server instance. Default "." (the native default instance MSSQLSERVER).

.PARAMETER ApiPort
  Port of the API. Default 5180: the Vite proxy default, so `FRIDGEFORK_API_URL` is only set for other ports.

.PARAMETER WebPort
  Port of `vite preview`. Default 4173 (the port in the API's CORS list and in cypress.config.ts).

.PARAMETER Spec
  Optional spec glob passed to Cypress, e.g. "cypress/e2e/guest-smoke.cy.ts".

.PARAMETER Browser
  Cypress browser. Default "electron" (ships with Cypress; no install needed).

.PARAMETER Configuration
  MSBuild configuration for the API, the migrations and the seeder. Default Debug. Pass another name (e.g. QA) to build
  into bin/<name> while an API started from bin/Debug is still running and locking its files.

.PARAMETER SkipBuild
  Reuse the existing builds of the API and the web app.

.PARAMETER NoRun
  Prepare everything and leave the servers running until you press Enter (for `cypress open`).

.PARAMETER Component
  Run the component specs instead of the E2E specs (no database or servers needed).

.EXAMPLE
  powershell -File web/cypress/scripts/e2e-local.ps1
.EXAMPLE
  powershell -File web/cypress/scripts/e2e-local.ps1 -Spec cypress/e2e/guest-smoke.cy.ts -SkipBuild
#>
[CmdletBinding()]
param(
  [string]$Database = 'FridgeFork_E2E',
  [string]$Server = '.',
  [int]$ApiPort = 5180,
  [int]$WebPort = 4173,
  [string]$Spec = '',
  [string]$Browser = 'electron',
  [string]$Configuration = 'Debug',
  [switch]$SkipBuild,
  [switch]$NoRun,
  [switch]$Component
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$web = Join-Path $repo 'web'
$logs = Join-Path $repo '.local\e2e'
$null = New-Item -ItemType Directory -Force -Path $logs

$started = New-Object System.Collections.Generic.List[System.Diagnostics.Process]

function Write-Step([string]$message) { Write-Host "[e2e] $message" -ForegroundColor Cyan }

function Stop-Started {
  foreach ($process in $started) {
    if (-not $process.HasExited) {
      # taskkill /T also ends the children (dotnet host, node workers).
      & taskkill.exe /PID $process.Id /T /F | Out-Null
    }
  }
  $started.Clear()
}

function Invoke-Checked([string]$what, [scriptblock]$command) {
  & $command
  if ($LASTEXITCODE -ne 0) { throw "$what failed with exit code $LASTEXITCODE" }
}

function Wait-Http([string]$url, [int]$timeoutSeconds, [string]$what) {
  $deadline = (Get-Date).AddSeconds($timeoutSeconds)
  while ((Get-Date) -lt $deadline) {
    try {
      $response = Invoke-WebRequest -Uri $url -UseBasicParsing -TimeoutSec 5
      if ($response.StatusCode -eq 200) { return }
    } catch {
      Start-Sleep -Milliseconds 500
    }
  }
  throw "$what did not answer 200 at $url within $timeoutSeconds seconds. See $logs."
}

function Assert-PortFree([int]$port, [string]$what) {
  $listener = Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue
  if ($listener) { throw "Port $port ($what) is already in use. Stop that process or pass another port." }
}

# VS Code and other Electron-based terminals export ELECTRON_RUN_AS_NODE=1, which turns Cypress's Electron into plain
# Node ("bad option: --smoke-test"). Cypress must not inherit it.
Remove-Item -Path Env:ELECTRON_RUN_AS_NODE -ErrorAction SilentlyContinue

$exitCode = 1
try {
  if ($Component) {
    Write-Step 'Cypress component run'
    Push-Location $web
    try {
      & npm exec -- cypress run --component --browser $Browser
      $exitCode = $LASTEXITCODE
    } finally { Pop-Location }
    exit $exitCode
  }

  $service = Get-Service -Name MSSQLSERVER -ErrorAction SilentlyContinue
  if (-not $service -or $service.Status -ne 'Running') { throw 'The SQL Server instance MSSQLSERVER is not running (Get-Service MSSQLSERVER).' }
  if (-not (Get-Command sqlcmd -ErrorAction SilentlyContinue)) { throw 'sqlcmd was not found on the PATH.' }
  Assert-PortFree $ApiPort 'API'
  Assert-PortFree $WebPort 'vite preview'

  $connection = "Server=$Server;Database=$Database;Integrated Security=true;TrustServerCertificate=true"

  # ---- 1. reset the database
  Write-Step "Resetting $Database on $Server"
  $reset = @"
IF DB_ID(N'$Database') IS NOT NULL
BEGIN
  ALTER DATABASE [$Database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
  DROP DATABASE [$Database];
END;
CREATE DATABASE [$Database] COLLATE Latin1_General_100_CI_AI;
"@
  Invoke-Checked 'database reset' { sqlcmd -S $Server -E -C -b -Q $reset }

  # ---- 2. migrate and seed
  Push-Location $repo
  try {
    Write-Step 'Applying migrations'
    Invoke-Checked 'dotnet tool restore' { dotnet tool restore | Out-Null }
    Invoke-Checked 'dotnet ef database update' {
      dotnet ef database update --project src/FridgeFork.Infrastructure --startup-project src/FridgeFork.Api --configuration $Configuration --connection $connection
    }

    Write-Step 'Seeding the e2e profile'
    Invoke-Checked 'seed' { dotnet run -c $Configuration --project src/FridgeFork.Importer -- seed --profile e2e --target $connection }

    # ---- 3. build
    if (-not $SkipBuild) {
      Write-Step 'Building the API'
      Invoke-Checked 'dotnet build' { dotnet build src/FridgeFork.Api -c $Configuration --nologo -v quiet }
    }
  } finally { Pop-Location }

  if (-not $SkipBuild) {
    Write-Step 'Building the web app'
    Push-Location $web
    try { Invoke-Checked 'npm run build' { npm run build --silent } } finally { Pop-Location }
  }

  # ---- 4. start the API (Testing: launched, fake Turnstile, fake Gemini, 1000/min limits, e-mail to a pickup folder)
  Write-Step "Starting the API on http://localhost:$ApiPort"
  $env:ASPNETCORE_ENVIRONMENT = 'Testing'
  $env:ASPNETCORE_URLS = "http://localhost:$ApiPort"
  $env:ConnectionStrings__FridgeFork = $connection
  $env:Ai__Provider = 'Fake'
  $env:Serilog__MinimumLevel__Default = 'Warning'
  $env:Cors__AllowedOrigins__0 = "http://localhost:$WebPort"
  # Sign-up specs: the confirmation e-mail goes to a pickup folder (the cypress task 'mailLink' reads it), the link in it
  # points at the web app, and uploaded avatars go to a private folder. Both folders start empty on every run.
  $mailDir = Join-Path $logs 'mail'
  $storageDir = Join-Path $logs 'storage'
  Remove-Item -Recurse -Force $mailDir, $storageDir -ErrorAction SilentlyContinue
  $env:Email__Mode = 'Pickup'
  $env:Email__PickupDirectory = $mailDir
  $env:App__PublicWebBaseUrl = "http://localhost:$WebPort"
  $env:Storage__RootDirectory = $storageDir
  $env:FRIDGEFORK_E2E_MAIL_DIR = $mailDir
  $env:DOTNET_NOLOGO = '1'
  $api = Start-Process -FilePath 'dotnet' `
    -ArgumentList @('run', '-c', $Configuration, '--project', (Join-Path $repo 'src\FridgeFork.Api'), '--no-build', '--no-launch-profile') `
    -WorkingDirectory $repo -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput (Join-Path $logs 'api.log') -RedirectStandardError (Join-Path $logs 'api.err.log')
  $started.Add($api)
  Wait-Http "http://localhost:$ApiPort/health/ready" 120 'The API (catalogue index)'

  # ---- 5. start the web app
  Write-Step "Starting vite preview on http://localhost:$WebPort"
  $env:FRIDGEFORK_API_URL = "http://localhost:$ApiPort"
  $vite = Join-Path $web 'node_modules\vite\bin\vite.js'
  $preview = Start-Process -FilePath 'node' `
    -ArgumentList @($vite, 'preview', '--port', $WebPort, '--strictPort', '--host', 'localhost') `
    -WorkingDirectory $web -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput (Join-Path $logs 'web.log') -RedirectStandardError (Join-Path $logs 'web.err.log')
  $started.Add($preview)
  Wait-Http "http://localhost:$WebPort/" 60 'vite preview'
  Wait-Http "http://localhost:$WebPort/api/v1/site-status" 30 'The /api proxy'

  # ---- 6. Cypress
  if ($NoRun) {
    if ([Console]::IsInputRedirected) {
      # No keyboard (a CI step or an agent shell): stay up until the stop file appears, then shut down.
      $stopFile = Join-Path $logs 'stop.flag'
      Remove-Item -Path $stopFile -ErrorAction SilentlyContinue
      Write-Step "Ready: web http://localhost:$WebPort, API http://localhost:$ApiPort. Create $stopFile to stop."
      while (-not (Test-Path $stopFile)) { Start-Sleep -Seconds 2 }
      Remove-Item -Path $stopFile -ErrorAction SilentlyContinue
    } else {
      Write-Step "Ready: web http://localhost:$WebPort, API http://localhost:$ApiPort. Press Enter to stop."
      $null = Read-Host
    }
    $exitCode = 0
    exit 0
  }

  Write-Step 'Running Cypress'
  Push-Location $web
  try {
    $cypressArgs = @('exec', '--', 'cypress', 'run', '--e2e', '--browser', $Browser, '--config', "baseUrl=http://localhost:$WebPort")
    if ($Spec -ne '') { $cypressArgs += @('--spec', $Spec) }
    & npm @cypressArgs
    $exitCode = $LASTEXITCODE
  } finally { Pop-Location }
}
catch {
  Write-Host "[e2e] $($_.Exception.Message)" -ForegroundColor Red
  $exitCode = 1
}
finally {
  Write-Step 'Stopping the API and the web app'
  Stop-Started
}

exit $exitCode

<#
.SYNOPSIS
  Runs the Cypress E2E suite locally against the native SQL Server instance (no Docker).

.DESCRIPTION
  1. Resets the E2E database (default FridgeFork_E2E) on the native MSSQLSERVER instance.
  2. Applies the EF Core migrations and runs `FridgeFork.Importer seed --profile e2e`
     (about 40 catalogue recipes, 40 products, the test admin with a known TOTP key, the test user).
  3. Builds the API and the web app, starts the API in the Testing environment (fake Gemini, fake Turnstile, launched,
     high rate limits) and the web app with `vite preview`, which proxies /api to the API.
  4. Runs Cypress through web/cypress/scripts/cypress-run.cjs (the Cypress Module API) with `--e2e` (or `--component` with
     -Component). The runner writes a results file per invocation; the pass/fail verdict comes from that file, not from
     the Cypress process. The spec reporter output stays on the console.
  5. Stops the processes it started, whatever the result, and exits 0 when every spec passed, 1 otherwise.

  Each spec gets one line, `[e2e] RESULT <spec>: <passed> passed, <failed> failed (exit <n>)`, printed at the end and
  appended to <repo>/.local/e2e/summary.log. A crash or timeout with no results file is reported as such.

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

.PARAMETER ForceBuild
  Rebuild the web app even when web/dist is newer than every source file (the default skips the web build in that case).

.PARAMETER BuildTimeoutMinutes
  Limit for each build step: the web build (`npm run build`) and the API build (`dotnet build`). Default 5. Past it the
  step's process tree is killed, the run writes `setup failed: <step> timed out after N min` and exits 1. The output of
  every build step goes to .local/e2e/<step>.log (and .err.log), not to the console, so a blocked console cannot stall it.

.PARAMETER Analytics
  Build the web app with a dummy Google Analytics id (VITE_GA_MEASUREMENT_ID=G-TEST000000) so analytics-consent.cy.ts can
  exercise the consent-gated GA4 loader. The default E2E build has no id and never loads analytics; use this switch only for
  that spec. It always rebuilds (-SkipBuild is ignored): the normal web/dist is moved to web/dist.default for the run and put
  back afterwards (also after a failure), so the next default run reuses its build. Requests to Google hosts are stubbed by
  the spec itself (cy.intercept); nothing real is called.

.PARAMETER Edge
  Also start `wrangler pages dev dist` (the Cloudflare Pages Functions: recipe pages, hubs, sitemaps, the root redirect) on -EdgePort
  (default 8788, bound to 127.0.0.1) with API_ORIGIN pointing at the E2E API, and run Cypress against it instead of vite preview.
  For cypress/e2e/seo-edge.cy.ts only (cy.request specs: the SPA's own /api proxy is not there). Needs web/dist and
  web/functions-dist from the web build. The default path (vite preview) is unchanged.

.PARAMETER NoRun
  Prepare everything and leave the servers running until you press Enter (for `cypress open`).

.PARAMETER Component
  Run the component specs instead of the E2E specs (no database or servers needed).

.PARAMETER TimeoutMinutes
  Limit for the Cypress run. Default 25. Past it, the Cypress process tree is killed and the run counts as timed out,
  unless a results file was already written. When the browser (Cypress.exe / electron) has been gone for more than 60 s
  with no results file, the run counts as a browser crash. When the results file is complete but the runner is still
  alive 15 s later, its tree is stopped and the results are used. In every case the API and vite preview this run
  started are stopped (their ports are freed).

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
  [switch]$ForceBuild,
  [switch]$Analytics,
  [switch]$Edge,
  [int]$EdgePort = 8788,
  [switch]$NoRun,
  [switch]$Component,
  [int]$TimeoutMinutes = 25,
  [int]$BuildTimeoutMinutes = 5
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$web = Join-Path $repo 'web'
$logs = Join-Path $repo '.local\e2e'
$null = New-Item -ItemType Directory -Force -Path $logs
$summaryFile = Join-Path $logs 'summary.log'

# An empty file given as the stdin of every child this script starts (dotnet, npm, vite, the API, the Cypress runner).
# A child with an inherited console stdin can hang or keep the Cypress CLI alive; a file gives it EOF at once.
$emptyStdin = Join-Path $logs 'stdin-empty.txt'
[System.IO.File]::WriteAllText($emptyStdin, '')

# Limit for the non-build steps (tool restore, migrations, seed). They take seconds; this only stops a hang.
$stepTimeoutMinutes = 10

$started = New-Object System.Collections.Generic.List[System.Diagnostics.Process]

# -Analytics: the normal web/dist is parked in web/dist.default while the analytics build is served, then restored.
$analyticsSwap = $false
$defaultDist = Join-Path $web 'dist'
$parkedDist = Join-Path $web 'dist.default'

function Restore-DefaultDist {
  if (-not $script:analyticsSwap) { return }
  $script:analyticsSwap = $false
  Remove-Item -LiteralPath $defaultDist -Recurse -Force -ErrorAction SilentlyContinue
  if (Test-Path -LiteralPath $parkedDist) { Rename-Item -LiteralPath $parkedDist -NewName 'dist' }
  Remove-Item Env:VITE_GA_MEASUREMENT_ID -ErrorAction SilentlyContinue
}

function Write-Step([string]$message) { Write-Host "[e2e] $message" -ForegroundColor Cyan }

# taskkill through cmd, with its output discarded at the source: a process that already exited ("process not found")
# must not print an ERROR line to the console.
function Stop-ById([int]$id) {
  $null = & cmd.exe /d /c "taskkill.exe /PID $id /T /F >nul 2>&1"
}

function Stop-Started {
  foreach ($process in $started) {
    if (-not $process.HasExited) { Stop-ById $process.Id }
  }
  $started.Clear()
}

# The descendants (not the root) of a process, found by parent id. Returns the Win32_Process rows.
function Get-ProcessTree([int]$rootId) {
  $all = @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Select-Object ProcessId, ParentProcessId, Name)
  $found = New-Object System.Collections.Generic.List[object]
  $queue = New-Object System.Collections.Generic.Queue[int]
  $seen = @{}
  $queue.Enqueue($rootId)
  while ($queue.Count -gt 0) {
    $id = $queue.Dequeue()
    if ($seen.ContainsKey($id)) { continue }
    $seen[$id] = $true
    foreach ($row in $all) {
      if ([int]$row.ParentProcessId -eq $id -and -not $seen.ContainsKey([int]$row.ProcessId)) {
        $found.Add($row)
        $queue.Enqueue([int]$row.ProcessId)
      }
    }
  }
  return $found.ToArray()
}

# Kills a process and everything under it (taskkill /T), for the processes of this run only.
function Stop-Tree([int]$rootId) {
  $tree = @(Get-ProcessTree $rootId)
  $ids = @($rootId) + @($tree | ForEach-Object { [int]$_.ProcessId })
  foreach ($id in $ids) { Stop-ById $id }
}

# Waits (bounded) until nothing listens on the given ports; throws naming the ports still busy.
function Wait-PortsFree([int[]]$ports, [int]$seconds) {
  $deadline = (Get-Date).AddSeconds($seconds)
  do {
    $busy = @($ports | Where-Object { Get-NetTCPConnection -State Listen -LocalPort $_ -ErrorAction SilentlyContinue })
    if ($busy.Count -eq 0) { return }
    Start-Sleep -Milliseconds 500
  } while ((Get-Date) -lt $deadline)
  throw "Ports still listening after the stop: $($busy -join ', '). Another process holds them; nothing started by this run is left."
}

function Invoke-Checked([string]$what, [scriptblock]$command) {
  & $command
  if ($LASTEXITCODE -ne 0) { throw "$what failed with exit code $LASTEXITCODE" }
}

# Runs one child process with: stdin from the empty file (EOF), stdout and stderr to .local/e2e/<name>.log and
# .err.log (never the console), and a time limit. $arguments is a ready command line for ProcessStartInfo-style
# Start-Process (see ConvertTo-ProcessArg). Throws when the child fails, or when the limit passes (its tree is killed).
function Invoke-Bounded([string]$what, [string]$name, [string]$file, [string]$arguments, [string]$workingDirectory, [int]$timeoutMinutes) {
  $outLog = Join-Path $logs "$name.log"
  $errLog = Join-Path $logs "$name.err.log"
  $child = Start-Process -FilePath $file -ArgumentList $arguments -WorkingDirectory $workingDirectory -PassThru -WindowStyle Hidden `
    -RedirectStandardInput $emptyStdin -RedirectStandardOutput $outLog -RedirectStandardError $errLog
  $null = $child.Handle  # PS 5.1: cache the handle so ExitCode is readable after exit
  if (-not $child.WaitForExit($timeoutMinutes * 60000)) {
    Stop-Tree $child.Id
    throw "$what timed out after $timeoutMinutes min"
  }
  if ($child.ExitCode -ne 0) {
    $tail = @(Get-Content -LiteralPath $outLog -Tail 12 -ErrorAction SilentlyContinue) + @(Get-Content -LiteralPath $errLog -Tail 6 -ErrorAction SilentlyContinue)
    foreach ($line in $tail) { Write-Host "  $line" -ForegroundColor DarkGray }
    throw "$what failed with exit code $($child.ExitCode). See $outLog and $errLog."
  }
}

# Joins arguments into one command line, each quoted for the Windows command line parser.
function Join-ProcessArgs([string[]]$values) {
  return (($values | ForEach-Object { ConvertTo-ProcessArg $_ }) -join ' ')
}

# True when web/dist was written after the last change to anything the web build reads, so a rebuild would reproduce it.
function Test-WebBuildCurrent {
  $builtMarker = Join-Path $web 'dist\index.html'
  if (-not (Test-Path -LiteralPath $builtMarker) -or -not (Test-Path -LiteralPath (Join-Path $web 'dist\assets'))) { return $false }
  $builtAt = (Get-Item -LiteralPath $builtMarker).LastWriteTime
  $inputs = @()
  foreach ($dir in @('src', 'public')) {
    $path = Join-Path $web $dir
    if (Test-Path -LiteralPath $path) { $inputs += @(Get-ChildItem -LiteralPath $path -Recurse -File) }
  }
  $inputs += @(Get-ChildItem -LiteralPath $web -File | Where-Object {
    $_.Name -match '^(index\.html|package(-lock)?\.json|vite\.config\.[cm]?[jt]s|tsconfig.*\.json|\.env.*)$'
  })
  if ($inputs.Count -eq 0) { return $false }
  $newestInput = ($inputs | Measure-Object -Property LastWriteTime -Maximum).Maximum
  return $builtAt -gt $newestInput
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

# Arguments for ProcessStartInfo.Arguments: quoted, embedded quotes escaped.
function ConvertTo-ProcessArg([string]$value) {
  return '"' + ($value -replace '"', '\"') + '"'
}

# Prints one result line to the console and appends the same line to .local/e2e/summary.log.
function Write-ResultLine([string]$line, [ConsoleColor]$color) {
  Write-Host $line -ForegroundColor $color
  # UTF-8 without a byte-order mark on every line (Add-Content in Windows PowerShell 5.1 writes one on a new file).
  [System.IO.File]::AppendAllText($summaryFile, "$line`r`n", (New-Object System.Text.UTF8Encoding($false)))
}

# Runs Cypress through web/cypress/scripts/cypress-run.cjs and returns $true when every spec ran and passed.
# The verdict is the results file: the runner writes it complete before it exits. The process tree is only watched
# for the cases where no results file exists (browser crash, timeout) and to stop a runner that lingers after writing.
function Invoke-CypressRun([string]$kind, [string]$specPattern, [string]$baseUrl) {
  $prefix = if ($kind -eq 'component') { '[component]' } else { '[e2e]' }
  $label = if ($specPattern -ne '') { [System.IO.Path]::GetFileName($specPattern) } else { 'all specs' }
  $resultsDir = Join-Path $logs 'results'
  $null = New-Item -ItemType Directory -Force -Path $resultsDir
  $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
  $safeLabel = $label -replace '[^\w.-]', '_'
  $resultsFile = Join-Path $resultsDir "$kind-$stamp-$safeLabel.json"
  Remove-Item -LiteralPath $resultsFile -ErrorAction SilentlyContinue

  $runnerScript = Join-Path $web 'cypress\scripts\cypress-run.cjs'
  $runnerArgs = @($runnerScript, '--testing-type', $kind, '--browser', $Browser, '--results', $resultsFile)
  if ($kind -eq 'e2e') { $runnerArgs += @('--base-url', $baseUrl) }
  if ($specPattern -ne '') { $runnerArgs += @('--spec', $specPattern) }

  # The runner gets its own stdin, closed at once. Measured on 2026-11-18: with vite preview holding the console stdin,
  # the Cypress CLI stayed alive after Cypress.exe had exited; with vite's stdin redirected the same run exited on its
  # own. Giving the runner a closed stdin keeps the console out of the Cypress process too.
  $startInfo = New-Object System.Diagnostics.ProcessStartInfo
  $startInfo.FileName = 'node'
  $startInfo.Arguments = ($runnerArgs | ForEach-Object { ConvertTo-ProcessArg $_ }) -join ' '
  $startInfo.WorkingDirectory = $web
  $startInfo.UseShellExecute = $false
  $startInfo.RedirectStandardInput = $true
  $runner = [System.Diagnostics.Process]::Start($startInfo)
  $runner.StandardInput.Close()

  Write-Step "Running ${kind}: $label (limit $TimeoutMinutes min)"
  $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
  $browserSeen = $false
  $browserGoneSince = $null
  $resultsSeen = $null
  $failure = $null
  $failureShort = $null
  while (-not $runner.HasExited) {
    Start-Sleep -Seconds 2
    if ($runner.HasExited) { break }
    if (Test-Path -LiteralPath $resultsFile) {
      if ($null -eq $resultsSeen) { $resultsSeen = Get-Date }
      elseif (((Get-Date) - $resultsSeen).TotalSeconds -gt 15) {
        Write-Step 'The results are written but the Cypress runner is still alive after 15 s; stopping its process tree'
        break
      }
      continue
    }
    if ((Get-Date) -gt $deadline) {
      $failure = "Cypress timed out after $TimeoutMinutes min"
      $failureShort = 'timed out'
      break
    }
    $tree = @(Get-ProcessTree $runner.Id)
    $browserAlive = @($tree | Where-Object { $_.Name -match '^(Cypress|electron)' }).Count -gt 0
    if ($browserAlive) {
      $browserSeen = $true
      $browserGoneSince = $null
    } elseif ($browserSeen) {
      if ($null -eq $browserGoneSince) { $browserGoneSince = Get-Date }
      elseif (((Get-Date) - $browserGoneSince).TotalSeconds -gt 60) {
        $failure = 'Cypress browser died: the Electron process has been gone for more than 60 s and no results were written'
        $failureShort = 'browser died'
        break
      }
    }
  }
  if (-not $runner.HasExited) { Stop-Tree $runner.Id }

  $outcome = $null
  if (Test-Path -LiteralPath $resultsFile) {
    try { $outcome = Get-Content -LiteralPath $resultsFile -Raw | ConvertFrom-Json } catch { $outcome = $null }
  }
  if ($null -eq $outcome -or $outcome.complete -ne $true) {
    if ($null -eq $failureShort) { $failureShort = 'runner exited without results' }
    if ($null -eq $failure) { $failure = "the Cypress runner exited with code $($runner.ExitCode) and wrote no results" }
    Write-Host "[e2e] $failure" -ForegroundColor Red
    Write-ResultLine "$prefix RESULT ${label}: $failureShort, no results (exit 1)" Red
    return $false
  }

  $runs = @($outcome.runs)
  if ($runs.Count -eq 0) {
    $reason = (([string]$outcome.message) -split "`r?`n")[0]
    if ($reason -eq '') { $reason = 'no spec ran' }
    Write-ResultLine "$prefix RESULT ${label}: $reason (exit 1)" Red
  }
  foreach ($run in $runs) {
    $runFailed = ([int]$run.failures -gt 0) -or ($null -ne $run.error)
    $text = "$($run.passes) passed, $($run.failures) failed"
    if ([int]$run.pending -gt 0) { $text += ", $($run.pending) pending" }
    if ([int]$run.skipped -gt 0) { $text += ", $($run.skipped) skipped" }
    $code = if ($runFailed) { 1 } else { 0 }
    $color = if ($runFailed) { [ConsoleColor]::Red } else { [ConsoleColor]::Green }
    Write-ResultLine "$prefix RESULT $($run.spec): $text (exit $code)" $color
  }
  return [bool]$outcome.ok
}

# VS Code and other Electron-based terminals export ELECTRON_RUN_AS_NODE=1, which turns Cypress's Electron into plain
# Node ("bad option: --smoke-test"). Cypress must not inherit it.
Remove-Item -Path Env:ELECTRON_RUN_AS_NODE -ErrorAction SilentlyContinue

$exitCode = 1
$serversStarted = $false
$cypressRan = $false
$specLabel = if ($Spec -ne '') { [System.IO.Path]::GetFileName($Spec) } else { 'all specs' }
$lineKind = if ($Component) { '[component]' } else { '[e2e]' }
try {
  if ($Component) {
    Write-Step 'Cypress component run'
    $cypressRan = $true
    $ok = Invoke-CypressRun 'component' $Spec ''
    $exitCode = if ($ok) { 0 } else { 1 }
    exit $exitCode
  }

  $service = Get-Service -Name MSSQLSERVER -ErrorAction SilentlyContinue
  if (-not $service -or $service.Status -ne 'Running') { throw 'The SQL Server instance MSSQLSERVER is not running (Get-Service MSSQLSERVER).' }
  if (-not (Get-Command sqlcmd -ErrorAction SilentlyContinue)) { throw 'sqlcmd was not found on the PATH.' }
  Assert-PortFree $ApiPort 'API'
  Assert-PortFree $WebPort 'vite preview'
  if ($Edge) { Assert-PortFree $EdgePort 'wrangler pages dev' }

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
    Invoke-Bounded 'dotnet tool restore' 'tool-restore' 'dotnet' (Join-ProcessArgs @('tool', 'restore')) $repo $stepTimeoutMinutes
    Invoke-Bounded 'dotnet ef database update' 'ef-database-update' 'dotnet' (Join-ProcessArgs @(
        'ef', 'database', 'update', '--project', 'src/FridgeFork.Infrastructure', '--startup-project', 'src/FridgeFork.Api',
        '--configuration', $Configuration, '--connection', $connection)) $repo $stepTimeoutMinutes

    Write-Step 'Seeding the e2e profile'
    Invoke-Bounded 'seed' 'seed' 'dotnet' (Join-ProcessArgs @(
        'run', '-c', $Configuration, '--project', 'src/FridgeFork.Importer', '--', 'seed', '--profile', 'e2e', '--target', $connection)) $repo $stepTimeoutMinutes

    # ---- 3. build
    if (-not $SkipBuild) {
      Write-Step "Building the API (limit $BuildTimeoutMinutes min)"
      Invoke-Bounded 'api build' 'build-api' 'dotnet' (Join-ProcessArgs @(
          'build', 'src/FridgeFork.Api', '-c', $Configuration, '--nologo', '-v', 'quiet')) $repo $BuildTimeoutMinutes
    }
  } finally { Pop-Location }

  if ($Analytics) {
    # A previous analytics run that died before restoring left the parked default build: keep it, drop the analytics one.
    if (Test-Path -LiteralPath $parkedDist) {
      Remove-Item -LiteralPath $defaultDist -Recurse -Force -ErrorAction SilentlyContinue
    } elseif (Test-Path -LiteralPath $defaultDist) {
      Rename-Item -LiteralPath $defaultDist -NewName 'dist.default'
    }
    $analyticsSwap = $true
    $env:VITE_SEO_INDEXABLE = 'true'
    $env:VITE_GA_MEASUREMENT_ID = 'G-TEST000000'
    Write-Step "Building the web app WITH a dummy GA id (limit $BuildTimeoutMinutes min); the default dist is parked and restored afterwards"
    Invoke-Bounded 'web build' 'web-build' 'cmd.exe' '/d /c npm run build --silent' $web $BuildTimeoutMinutes
  } elseif (-not $SkipBuild) {
    # The default E2E build is analytics-free, whatever the caller's shell holds.
    Remove-Item Env:VITE_GA_MEASUREMENT_ID -ErrorAction SilentlyContinue
    # The web build is skipped when web/dist is newer than every source file (-ForceBuild overrides that).
    if (-not $ForceBuild -and (Test-WebBuildCurrent)) {
      Write-Step 'Web build is current (web/dist is newer than the sources); skipping it. Pass -ForceBuild to rebuild.'
    } else {
      # cmd gives npm.cmd a shell. The build's output goes to a log file: a console that is blocked (QuickEdit selection,
      # a full console buffer) stalls any process that writes to it, which matches the hang of 00:59.
      # The E2E build is the launch configuration: pages are indexable (robots index,follow) unless they opt out, so the specs
      # can tell an open page from a private one (redesign-routing, redesign-seo). Pass -ForceBuild after changing this.
      $env:VITE_SEO_INDEXABLE = 'true'
      Write-Step "Building the web app (limit $BuildTimeoutMinutes min)"
      Invoke-Bounded 'web build' 'web-build' 'cmd.exe' '/d /c npm run build --silent' $web $BuildTimeoutMinutes
    }
  }

  # ---- 4. start the API (Testing: launched, fake Turnstile, fake Gemini, 1000/min limits, e-mail to a pickup folder)
  Write-Step "Starting the API on http://localhost:$ApiPort"
  $env:ASPNETCORE_ENVIRONMENT = 'Testing'
  $env:ASPNETCORE_URLS = "http://localhost:$ApiPort"
  $env:ConnectionStrings__FridgeFork = $connection
  $env:Ai__Provider = 'Fake'
  # Sign in with Google, Facebook and Apple without a network: the test cookie ff-fake-external answers for the provider.
  $env:Auth__External__Fake = 'true'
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
  $serversStarted = $true
  $api = Start-Process -FilePath 'dotnet' `
    -ArgumentList @('run', '-c', $Configuration, '--project', (Join-Path $repo 'src\FridgeFork.Api'), '--no-build', '--no-launch-profile') `
    -WorkingDirectory $repo -PassThru -WindowStyle Hidden -RedirectStandardInput $emptyStdin `
    -RedirectStandardOutput (Join-Path $logs 'api.log') -RedirectStandardError (Join-Path $logs 'api.err.log')
  $started.Add($api)
  Wait-Http "http://localhost:$ApiPort/health/ready" 120 'The API (catalogue index)'

  # ---- 5. start the web app
  Write-Step "Starting vite preview on http://localhost:$WebPort"
  $env:FRIDGEFORK_API_URL = "http://localhost:$ApiPort"
  $vite = Join-Path $web 'node_modules\vite\bin\vite.js'
  $preview = Start-Process -FilePath 'node' `
    -ArgumentList @($vite, 'preview', '--port', $WebPort, '--strictPort', '--host', 'localhost') `
    -WorkingDirectory $web -PassThru -WindowStyle Hidden -RedirectStandardInput $emptyStdin `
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

  $runUrl = "http://localhost:$WebPort"
  if ($Edge) {
    # The Cloudflare Functions (recipe pages, hubs, sitemaps, root redirect) only run under `wrangler pages dev`; vite preview
    # does not run them. It serves web/dist on $EdgePort, with the Functions reading the API at API_ORIGIN. Specs that need
    # it (seo-edge.cy.ts) use cy.request against this base URL. vite preview above stays up for the SPA specs.
    Write-Step "Starting wrangler pages dev on http://localhost:$EdgePort (API_ORIGIN http://localhost:$ApiPort)"
    $wrangler = Join-Path $web 'node_modules\wrangler\bin\wrangler.js'
    $edgeProc = Start-Process -FilePath 'node' `
      -ArgumentList @($wrangler, 'pages', 'dev', 'dist', '--compatibility-date=2026-11-01', '--port', $EdgePort, '--ip', '127.0.0.1', '--binding', "API_ORIGIN=http://localhost:$ApiPort") `
      -WorkingDirectory $web -PassThru -WindowStyle Hidden -RedirectStandardInput $emptyStdin `
      -RedirectStandardOutput (Join-Path $logs 'edge.log') -RedirectStandardError (Join-Path $logs 'edge.err.log')
    $started.Add($edgeProc)
    Wait-Http "http://127.0.0.1:$EdgePort/robots.txt" 120 'wrangler pages dev'
    $runUrl = "http://127.0.0.1:$EdgePort"
  }

  $cypressRan = $true
  $ok = Invoke-CypressRun 'e2e' $Spec $runUrl
  $exitCode = if ($ok) { 0 } else { 1 }
}
catch {
  Write-Host "[e2e] $($_.Exception.Message)" -ForegroundColor Red
  if (-not $cypressRan) { Write-ResultLine "$lineKind RESULT ${specLabel}: setup failed: $(($_.Exception.Message -split "`r?`n")[0]) (exit 1)" Red }
  $exitCode = 1
}
finally {
  Restore-DefaultDist
  # The API and vite this run started, and nothing else. Their ports are only checked when this run started them.
  if ($serversStarted) {
    Write-Step 'Stopping the API and the web app'
    Stop-Started
    try { Wait-PortsFree @($ApiPort, $WebPort, $EdgePort) 20 } catch {
      Write-Host "[e2e] $($_.Exception.Message)" -ForegroundColor Red
      $exitCode = 1
    }
  }
}

exit $exitCode

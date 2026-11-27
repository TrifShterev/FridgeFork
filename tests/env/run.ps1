<#
.SYNOPSIS
  The one entry point of the FridgeFork tests: unit, integration, API, E2E, component and the backend-only stack.

.DESCRIPTION
  Windows PowerShell 5.1 and PowerShell 7 (Linux CI) compatible. E2E, component and backend runs happen in disposable Docker
  Compose environments (tests/env/compose.e2e.yml): own SQL Server 2025, migrated and seeded; the real API image (Testing
  environment, fake AI); the web build; Cypress in a container that shares the web container's network namespace, so every
  URL stays http://localhost:4173.

  Lifecycle of one environment: run id -> project ff-test-<suite>-s<k>-<runid> -> random SA and runtime passwords (never printed
  or written) -> sweep of orphaned ff-test-* projects older than 6 h -> build -> up -> health -> run -> collect logs, health,
  results, screenshots and diffs into .local/test-results/<runid>/<suite>-s<k>/ (+ timings.json) -> `down -v --remove-orphans`,
  also after a failure or Ctrl+C. Nothing but resources labelled com.fridgefork.test=1 and named ff-test-* is ever touched.

  Output: `[e2e] RESULT <spec>: N passed, M failed[, P pending] (exit n)` per spec (appended to
  .local/test-results/<runid>/summary.log) and `[e2e] FLAKY <spec>: <test>` for tests that passed only on a retry.
  Exit code 0 only when every leg passed.

.PARAMETER Suite
  unit | integration | api | e2e | component | backend | all | clean.
  unit = Application.Tests + ArchitectureTests (pure, no Docker).
  integration = Importer.Tests, then Api.IntegrationTests (Testcontainers: one shared SQL Server container per test process).
  api = Api.IntegrationTests only, optionally one -DbGroup shard.
  all = unit, integration, component, e2e (default variant), e2e analytics, e2e edge, one after another.
  backend = mssql + db-init + api only (future React Native tests; use -KeepEnv to keep it up).
  clean = remove labelled test resources: -RunId <id> (that run) or those older than -OlderThanHours (default 6; 0 = all).

.PARAMETER Spec
  e2e: a spec (or comma list) instead of the shard's list, e.g. guest-smoke or cypress/e2e/guest-smoke.cy.ts.
  component: wildcard patterns (comma list) over spec paths or file names.

.PARAMETER Shard
  "k/N": run only shard k of N (what CI uses). -Shards N runs all N shards, up to 2 at a time (-MaxParallelShards).

.PARAMETER Variant
  default | analytics (GA build, analytics-consent.cy.ts only) | edge (wrangler, seo-edge.cy.ts only). The default variant
  excludes those two specs by name.

.PARAMETER KeepEnv
  Debug: no teardown; publishes web 4173, api 5190 and mssql 14330 on 127.0.0.1 only (compose.debug.yml) and prints the
  `-Suite clean -RunId` command.

.PARAMETER NoBuild
  Reuse the images of the last build.

.PARAMETER UpdateImages
  Rewrites the visual baselines (FRIDGEFORK_UPDATE_IMAGES=1) in web/cypress/{e2e,component}/__image_snapshots__.

.PARAMETER RunId
  Run id (default yyyyMMddHHmmss-xxxx). Required by -Suite clean for one run.

.PARAMETER OlderThanHours
  -Suite clean without -RunId: remove ff-test-* resources older than this (default 6; 0 = every labelled one).

.PARAMETER DbGroup
  api only: one shard of Api.IntegrationTests by trait DbGroup = A | B | C | D | Serial | NonDb (comma list = union, e.g. Serial,NonDb).
  A-D are the parallel database collections (one database each), Serial runs alone, NonDb needs no database.

.PARAMETER MaxThreads
  --max-threads of the .NET test runs (default 4: the four parallel database collections, and the PC limit).

.PARAMETER TimeoutMinutes
  Limit of the test step (E2E default 120 per shard, analytics 25, edge 20, component 90, integration 240, unit 20).

.EXAMPLE
  powershell -File tests/env/run.ps1 -Suite e2e -Spec guest-smoke
.EXAMPLE
  pwsh tests/env/run.ps1 -Suite e2e -Shard 2/4
.EXAMPLE
  powershell -File tests/env/run.ps1 -Suite component -Spec 'Snap*'
.EXAMPLE
  powershell -File tests/env/run.ps1 -Suite clean -RunId 20261127103000-ab12
#>
[CmdletBinding()]
param(
  [ValidateSet('unit', 'integration', 'api', 'e2e', 'component', 'backend', 'all', 'clean')]
  [string]$Suite = 'e2e',
  [string]$Spec = '',
  [string]$Shard = '',
  [ValidateRange(1, 16)][int]$Shards = 1,
  [ValidateSet('default', 'analytics', 'edge')]
  [string]$Variant = 'default',
  [switch]$KeepEnv,
  [switch]$NoBuild,
  [switch]$UpdateImages,
  [string]$RunId = '',
  [double]$OlderThanHours = 6,
  [ValidateRange(1, 64)][int]$MaxThreads = 4,
  [int]$TimeoutMinutes = 0,
  [ValidateRange(1, 4)][int]$MaxParallelShards = 2,
  [string]$DbGroup = '',
  [string]$Configuration = 'Debug'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# VS Code and other Electron-based terminals export ELECTRON_RUN_AS_NODE=1, which breaks Cypress.
Remove-Item -Path Env:ELECTRON_RUN_AS_NODE -ErrorAction SilentlyContinue

$envDir = $PSScriptRoot
$script:Repo = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($envDir, '..', '..'))
$script:ComposeFile = [System.IO.Path]::Combine($envDir, 'compose.e2e.yml')
$script:DebugFile = [System.IO.Path]::Combine($envDir, 'compose.debug.yml')
$script:ResultsRoot = [System.IO.Path]::Combine($script:Repo, '.local', 'test-results')

. ([System.IO.Path]::Combine($envDir, 'lib', 'common.ps1'))
. ([System.IO.Path]::Combine($envDir, 'lib', 'stack.ps1'))
. ([System.IO.Path]::Combine($envDir, 'lib', 'dotnet.ps1'))

# A run id is a compose-safe, lower-case token.
if ($RunId -eq '') {
  $random = New-Object byte[] 2
  $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
  try { $rng.GetBytes($random) } finally { $rng.Dispose() }
  $RunId = (Get-Date).ToString('yyyyMMddHHmmss') + '-' + (($random | ForEach-Object { $_.ToString('x2') }) -join '')
}
if ($RunId -notmatch '^[a-z0-9][a-z0-9-]*$') { throw "RunId must be lower-case letters, digits and '-': '$RunId'" }
$script:RunId = $RunId

$shardIndex = 1
$shardCount = $Shards
if ($Shard -ne '') {
  if ($Shard -notmatch '^(\d+)/(\d+)$') { throw "-Shard must look like 2/4 (got '$Shard')" }
  $shardIndex = [int]$Matches[1]; $shardCount = [int]$Matches[2]
  if ($shardCount -lt 1 -or $shardIndex -lt 1 -or $shardIndex -gt $shardCount) { throw "-Shard $Shard is out of range" }
}

# Builds every image once, before parallel shards start (the shards then run with -NoBuild). The env values only satisfy
# the compose file's required variables; the build uses none of them.
function Build-TestImages([string]$ForVariant) {
  $webTag = 'default'; $gaId = ''
  if ($ForVariant -eq 'analytics') { $webTag = 'analytics'; $gaId = 'G-TEST000000' }
  Set-StackEnv @{ FF_TEST_RUN_ID = $script:RunId; FF_TEST_SA_PASSWORD = 'build-only'; FF_TEST_RUNTIME_PASSWORD = 'build-only'; FF_TEST_OUT = ([System.IO.Path]::GetTempPath().Replace('\', '/')); FF_TEST_WEB_TAG = $webTag; FF_TEST_GA_ID = $gaId; DOCKER_BUILDKIT = '1'; COMPOSE_BAKE = 'false'; BUILDKIT_PROGRESS = 'plain' }
  try {
    $logs = Initialize-Directory ([System.IO.Path]::Combine($script:ResultsRoot, $script:RunId, 'build'))
    $services = @('db-init', 'api', 'web', 'cypress')
    $composeArgs = (Get-ComposeArgs "ff-test-build-$($script:RunId)" @('e2e', 'cypress') $false) + @('build') + $services
    Write-Step 'e2e' "building images once: $($services -join ', ')"
    $result = Invoke-Logged -File 'docker' -Arguments $composeArgs -LogFile ([System.IO.Path]::Combine($logs, 'build.log')) -TimeoutMinutes 60
    if ($result.ExitCode -ne 0) { throw "docker compose build failed (exit $($result.ExitCode)); see $logs" }
  } finally {
    Clear-StackEnv @('FF_TEST_RUN_ID', 'FF_TEST_SA_PASSWORD', 'FF_TEST_RUNTIME_PASSWORD', 'FF_TEST_OUT', 'FF_TEST_WEB_TAG', 'FF_TEST_GA_ID', 'DOCKER_BUILDKIT', 'COMPOSE_BAKE', 'BUILDKIT_PROGRESS')
  }
}

# -Shards N: N complete environments, up to $MaxParallelShards at a time, each a child run of this script.
function Invoke-ShardedE2e {
  Build-TestImages 'default'
  $hostPath = (Get-Process -Id $PID).Path
  $pending = New-Object System.Collections.Generic.Queue[int]
  1..$shardCount | ForEach-Object { $pending.Enqueue($_) }
  $running = @{}
  $failed = 0
  $runRoot = Initialize-Directory ([System.IO.Path]::Combine($script:ResultsRoot, $script:RunId))
  while ($pending.Count -gt 0 -or $running.Count -gt 0) {
    while ($pending.Count -gt 0 -and $running.Count -lt $MaxParallelShards) {
      $k = $pending.Dequeue()
      $childArgs = @('-NoProfile')
      if (Test-IsWindows) { $childArgs += @('-ExecutionPolicy', 'Bypass') }
      $childArgs += @('-File', $PSCommandPath, '-Suite', 'e2e', '-Shard', "$k/$shardCount", '-RunId', $script:RunId, '-NoBuild')
      if ($UpdateImages) { $childArgs += '-UpdateImages' }
      if ($TimeoutMinutes -gt 0) { $childArgs += @('-TimeoutMinutes', [string]$TimeoutMinutes) }
      $console = [System.IO.Path]::Combine($runRoot, "shard-$k.console.log")
      Write-Step 'e2e' "starting shard $k/$shardCount (console: $console)"
      $child = Start-Process -FilePath $hostPath -ArgumentList (Join-NativeArgs $childArgs) -PassThru -NoNewWindow `
        -RedirectStandardInput (Get-EmptyStdin) -RedirectStandardOutput $console -RedirectStandardError "$console.stderr"
      $null = $child.Handle
      $running[$k] = $child
    }
    Start-Sleep -Seconds 5
    foreach ($k in @($running.Keys)) {
      if ($running[$k].HasExited) {
        $code = $running[$k].ExitCode
        Write-Step 'e2e' "shard $k/$shardCount finished (exit $code)"
        if ($code -ne 0) { $failed += 1 }
        $running.Remove($k)
      }
    }
  }
  $summary = [System.IO.Path]::Combine($runRoot, 'summary.log')
  if (Test-Path -LiteralPath $summary) { Get-Content -LiteralPath $summary | ForEach-Object { Write-Host $_ } }
  return ($failed -eq 0)
}

function Invoke-E2eDefault {
  if ($Shard -ne '') {
    return (Invoke-StackSuite -Kind e2e -Variant default -Shard $shardIndex -ShardCount $shardCount -Spec $Spec -KeepEnv:$KeepEnv -NoBuild:$NoBuild -UpdateImages:$UpdateImages -TimeoutMinutes $TimeoutMinutes)
  }
  if ($shardCount -gt 1 -and $Spec -eq '') { return (Invoke-ShardedE2e) }
  return (Invoke-StackSuite -Kind e2e -Variant default -Shard 1 -ShardCount 1 -Spec $Spec -KeepEnv:$KeepEnv -NoBuild:$NoBuild -UpdateImages:$UpdateImages -TimeoutMinutes $TimeoutMinutes)
}

function Invoke-E2eVariant([string]$Name) {
  return (Invoke-StackSuite -Kind e2e -Variant $Name -Shard 1 -ShardCount 1 -Spec $Spec -KeepEnv:$KeepEnv -NoBuild:$NoBuild -UpdateImages:$UpdateImages -TimeoutMinutes $TimeoutMinutes)
}

function Invoke-ComponentSuite {
  return (Invoke-StackSuite -Kind component -Spec $Spec -KeepEnv:$false -NoBuild:$NoBuild -UpdateImages:$UpdateImages -TimeoutMinutes $TimeoutMinutes)
}

# The integration projects use Testcontainers (Docker) unless FRIDGEFORK_TESTS_SQLSERVER points them at a SQL Server instance.
function Assert-IntegrationDatabase {
  if ([string]::IsNullOrWhiteSpace($env:FRIDGEFORK_TESTS_SQLSERVER)) { Assert-DockerAvailable }
}

$exitCode = 1
try {
  switch ($Suite) {
    'clean' {
      Assert-DockerAvailable
      if ($PSBoundParameters.ContainsKey('RunId')) {
        $n = Remove-TestResources $script:RunId 0 'clean'
        Write-Step 'clean' "removed $n resource(s) of run $($script:RunId); left: $(Get-LeftoverCountByRun $script:RunId)"
      } else {
        $n = Remove-TestResources '' $OlderThanHours 'clean'
        Write-Step 'clean' "removed $n labelled resource(s) older than $OlderThanHours h"
      }
      $exitCode = 0
    }
    'unit' { $exitCode = if (Invoke-DotnetSuite -Suite unit -Configuration $Configuration -NoBuild:$NoBuild -MaxThreads $MaxThreads -TimeoutMinutes $TimeoutMinutes) { 0 } else { 1 } }
    'integration' {
      Assert-IntegrationDatabase
      $exitCode = if (Invoke-DotnetSuite -Suite integration -Configuration $Configuration -NoBuild:$NoBuild -MaxThreads $MaxThreads -TimeoutMinutes $TimeoutMinutes) { 0 } else { 1 }
    }
    'api' {
      Assert-IntegrationDatabase
      $exitCode = if (Invoke-DotnetSuite -Suite api -Configuration $Configuration -NoBuild:$NoBuild -MaxThreads $MaxThreads -TimeoutMinutes $TimeoutMinutes -DbGroup $DbGroup) { 0 } else { 1 }
    }
    'backend' {
      Assert-DockerAvailable
      $exitCode = if (Invoke-StackSuite -Kind backend -Shard 1 -ShardCount 1 -KeepEnv:$KeepEnv -NoBuild:$NoBuild) { 0 } else { 1 }
    }
    'component' {
      Assert-DockerAvailable
      $exitCode = if (Invoke-ComponentSuite) { 0 } else { 1 }
    }
    'e2e' {
      Assert-DockerAvailable
      $ok = $false
      switch ($Variant) {
        'default' { $ok = Invoke-E2eDefault }
        default { $ok = Invoke-E2eVariant $Variant }
      }
      $exitCode = if ($ok) { 0 } else { 1 }
    }
    'all' {
      Assert-DockerAvailable
      $allOk = $true
      if (-not (Invoke-DotnetSuite -Suite unit -Configuration $Configuration -NoBuild:$NoBuild -MaxThreads $MaxThreads)) { $allOk = $false }
      if (-not (Invoke-DotnetSuite -Suite integration -Configuration $Configuration -NoBuild:$NoBuild -MaxThreads $MaxThreads)) { $allOk = $false }
      if (-not (Invoke-ComponentSuite)) { $allOk = $false }
      $Spec = ''
      if (-not (Invoke-E2eDefault)) { $allOk = $false }
      if (-not (Invoke-E2eVariant 'analytics')) { $allOk = $false }
      if (-not (Invoke-E2eVariant 'edge')) { $allOk = $false }
      $exitCode = if ($allOk) { 0 } else { 1 }
    }
  }
}
catch {
  Write-Host "[run] $($_.Exception.Message)" -ForegroundColor Red
  $exitCode = 1
}
finally {
  if ($null -ne $script:EmptyStdin) { Remove-Item -LiteralPath $script:EmptyStdin -ErrorAction SilentlyContinue }
}

exit $exitCode

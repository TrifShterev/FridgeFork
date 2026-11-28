# One disposable Compose environment per call: e2e shard, variant leg (analytics, edge), backend-only, or the component run.
# Dot-sourced by tests/env/run.ps1 after lib/common.ps1. Owner: qa-test.
#
# Lifecycle (every step timed into timings.json):
#   secrets -> orphan sweep -> build -> up (mssql, db-init, api, web[, edge]) -> health check -> cypress run -> collect -> down -v
# The collect and teardown steps are in `finally`, so they also run after a failure, a timeout and Ctrl+C.
# Variables the caller (run.ps1) defines: $script:Repo, $script:ComposeFile, $script:DebugFile, $script:ResultsRoot, $script:RunId.

function Get-ComposeArgs([string]$Project, [string[]]$Profiles, [bool]$WithDebug) {
  $list = @('compose', '-p', $Project, '-f', $script:ComposeFile)
  if ($WithDebug) { $list += @('-f', $script:DebugFile) }
  foreach ($profile in $Profiles) { $list += @('--profile', $profile) }
  return $list
}

function Set-StackEnv([hashtable]$Values) {
  foreach ($key in $Values.Keys) { Set-Item -Path "Env:$key" -Value ([string]$Values[$key]) }
}

function Clear-StackEnv([string[]]$Keys) {
  foreach ($key in $Keys) { Remove-Item -Path "Env:$key" -ErrorAction SilentlyContinue }
}

# "guest-smoke", "guest-smoke.cy.ts" or "cypress/e2e/x.cy.ts" (comma or semicolon separated) -> the --spec list Cypress takes.
function ConvertTo-SpecList([string]$Spec, [string]$Folder) {
  $items = @($Spec -split '[,;]' | ForEach-Object { $_.Trim() } | Where-Object { $_ -ne '' })
  $mapped = foreach ($item in $items) {
    $name = $item
    if ($name -notmatch '[\\/]') {
      if ($name -notmatch '\.cy\.tsx?$' -and $name -notmatch '\*') { $name = "$name.cy.ts" }
      $name = "$Folder/$name"
    }
    $name.Replace('\', '/')
  }
  return ($mapped -join ',')
}

# Waits until the stack is what the suite needs: mssql and api and web (and edge) healthy, db-init exited with 0. `compose up -d`
# already blocks on those depends_on conditions; this confirms the end state and fails fast with the cause.
function Wait-StackHealthy([string[]]$ComposeBase, [string[]]$Services, [int]$TimeoutMinutes, [string]$Tag) {
  $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
  # No double quotes in the template (Windows PowerShell 5.1 strips them from native arguments): the labels come as JSON.
  $format = '{{json .Config.Labels}}|{{.State.Status}}|{{.State.ExitCode}}|{{if .State.Health}}{{.State.Health.Status}}{{else}}none{{end}}'
  while ($true) {
    $ids = @((Get-DockerOutput ($ComposeBase + @('ps', '-a', '-q'))).Output | Where-Object { $_ -ne '' })
    $states = @{}
    if ($ids.Count -gt 0) {
      foreach ($row in (Get-DockerOutput (@('inspect', '--format', $format) + $ids)).Output) {
        $text = [string]$row
        $cut = $text.LastIndexOf('}|')
        if ($cut -lt 0) { continue }
        $rest = $text.Substring($cut + 2).Split('|')
        $serviceProp = ($text.Substring(0, $cut + 1) | ConvertFrom-Json).PSObject.Properties['com.docker.compose.service']
        if ($rest.Count -ge 3 -and $null -ne $serviceProp) { $states[[string]$serviceProp.Value] = @([string]$serviceProp.Value) + $rest }
      }
    }
    $pending = @()
    foreach ($service in $Services) {
      if (-not $states.ContainsKey($service)) { $pending += "$service (not created)"; continue }
      $s = $states[$service]
      if ($service -eq 'db-init') {
        if ($s[1] -eq 'exited' -and $s[2] -eq '0') { continue }
        if ($s[1] -eq 'exited') { throw "db-init failed (exit code $($s[2])); see logs/db-init.log" }
        $pending += 'db-init (running)'
        continue
      }
      if ($s[1] -ne 'running') { throw "$service is $($s[1]) (exit code $($s[2])); see logs/$service.log" }
      if ($s[3] -eq 'unhealthy') { throw "$service is unhealthy; see logs/$service.log" }
      if ($s[3] -ne 'healthy') { $pending += "$service ($($s[3]))" }
    }
    if ($pending.Count -eq 0) { return }
    if ((Get-Date) -gt $deadline) { throw "the stack is not healthy after $TimeoutMinutes min: $($pending -join ', ')" }
    Start-Sleep -Seconds 2
  }
}

# Reads a Cypress results file, prints the RESULT / FLAKY lines like e2e-local.ps1 and appends them to summary.log.
# Returns @{ Ok; Specs; Passed; Failed; Pending }.
function Write-CypressVerdict([string]$ResultsFile, [string]$Prefix, [string]$Label, [string]$SummaryFile) {
  $emit = {
    param([string]$Line, [System.ConsoleColor]$Color)
    Write-Host $Line -ForegroundColor $Color
    Write-Utf8Line $SummaryFile $Line
  }
  $outcome = $null
  if (Test-Path -LiteralPath $ResultsFile) {
    try { $outcome = [System.IO.File]::ReadAllText($ResultsFile) | ConvertFrom-Json } catch { $outcome = $null }
  }
  if ($null -eq $outcome -or $outcome.complete -ne $true) {
    & $emit "$Prefix RESULT ${Label}: runner exited without results (exit 1)" ([System.ConsoleColor]::Red)
    return [pscustomobject]@{ Ok = $false; Specs = 0; Passed = 0; Failed = 0; Pending = 0 }
  }
  $runs = @($outcome.runs)
  if ($runs.Count -eq 0) {
    $reason = (([string]$outcome.message) -split "`r?`n")[0]
    if ($reason -eq '') { $reason = 'no spec ran' }
    & $emit "$Prefix RESULT ${Label}: $reason (exit 1)" ([System.ConsoleColor]::Red)
  }
  $passed = 0; $failed = 0; $pending = 0
  foreach ($run in $runs) {
    $runFailed = ([int]$run.failures -gt 0) -or ($null -ne $run.error)
    $text = "$($run.passes) passed, $($run.failures) failed"
    if ([int]$run.pending -gt 0) { $text += ", $($run.pending) pending" }
    if ([int]$run.skipped -gt 0) { $text += ", $($run.skipped) skipped" }
    $code = 0; $color = [System.ConsoleColor]::Green
    if ($runFailed) { $code = 1; $color = [System.ConsoleColor]::Red }
    & $emit "$Prefix RESULT $($run.spec): $text (exit $code)" $color
    $passed += [int]$run.passes; $failed += [int]$run.failures; $pending += [int]$run.pending
    if ($null -ne $run.PSObject.Properties['attempts']) {
      foreach ($test in @($run.attempts)) {
        if ($test.state -eq 'passed' -and [int]$test.attempts -gt 1) { & $emit "$Prefix FLAKY $($run.spec): $($test.title)" ([System.ConsoleColor]::Yellow) }
      }
    }
  }
  return [pscustomobject]@{ Ok = [bool]$outcome.ok; Specs = $runs.Count; Passed = $passed; Failed = $failed; Pending = $pending }
}

function Get-SecondsRounded($Stopwatch) { return [Math]::Round($Stopwatch.Elapsed.TotalSeconds, 1) }

# Runs one environment end to end. $Kind: e2e | backend | component. Returns $true when everything passed.
function Invoke-StackSuite {
  param(
    [ValidateSet('e2e', 'backend', 'component')][string]$Kind,
    [ValidateSet('default', 'analytics', 'edge')][string]$Variant = 'default',
    [int]$Shard = 1,
    [int]$ShardCount = 1,
    [string]$Spec = '',
    [string]$ComponentOnly = '',
    [switch]$KeepEnv,
    [switch]$NoBuild,
    [switch]$UpdateImages,
    [int]$TimeoutMinutes = 0
  )

  $tag = $Kind
  if ($Kind -eq 'e2e' -and $Variant -ne 'default') { $tag = $Variant }
  $prefix = '[e2e]'
  if ($Kind -eq 'component') { $prefix = '[component]' }
  if ($Kind -eq 'backend') { $prefix = '[backend]' }
  $logTag = $prefix.Trim('[', ']')
  $name = "$tag-s$Shard"
  $project = "ff-test-$tag-s$Shard-$($script:RunId)"
  $runRoot = Initialize-Directory ([System.IO.Path]::Combine($script:ResultsRoot, $script:RunId))
  $out = Initialize-Directory ([System.IO.Path]::Combine($runRoot, $name))
  $logs = Initialize-Directory ([System.IO.Path]::Combine($out, 'logs'))
  $resultsDir = Initialize-Directory ([System.IO.Path]::Combine($out, 'results'))
  $null = Initialize-Directory ([System.IO.Path]::Combine($out, 'screenshots'))
  $null = Initialize-Directory ([System.IO.Path]::Combine($out, 'b2-screenshots'))
  $summaryFile = [System.IO.Path]::Combine($runRoot, 'summary.log')

  $sa = New-RandomPassword
  $runtime = New-RandomPassword
  $webTag = 'default'
  $gaId = ''
  if ($Variant -eq 'analytics') { $webTag = 'analytics'; $gaId = 'G-TEST000000' }
  $envNames = @('FF_TEST_RUN_ID', 'FF_TEST_SA_PASSWORD', 'FF_TEST_RUNTIME_PASSWORD', 'FF_TEST_OUT', 'FF_TEST_WEB_TAG', 'FF_TEST_GA_ID', 'FF_TEST_UPDATE_IMAGES', 'FF_TEST_BASE_URL', 'DOCKER_BUILDKIT', 'COMPOSE_BAKE', 'BUILDKIT_PROGRESS')
  $updateFlag = '0'
  if ($UpdateImages) { $updateFlag = '1' }
  Set-StackEnv @{
    FF_TEST_RUN_ID           = $script:RunId
    FF_TEST_SA_PASSWORD      = $sa
    FF_TEST_RUNTIME_PASSWORD = $runtime
    FF_TEST_OUT              = $out.Replace('\', '/')
    FF_TEST_WEB_TAG          = $webTag
    FF_TEST_GA_ID            = $gaId
    FF_TEST_UPDATE_IMAGES    = $updateFlag
    FF_TEST_BASE_URL         = $(if ($Variant -eq 'edge') { 'http://127.0.0.1:8788' } else { 'http://localhost:4173' })
    DOCKER_BUILDKIT          = '1'
    COMPOSE_BAKE             = 'false'
    BUILDKIT_PROGRESS        = 'plain'
  }

  $profiles = @('e2e', 'cypress')
  $services = @('mssql', 'db-init', 'api', 'web')
  $buildServices = @('db-init', 'api', 'web', 'cypress')
  $upServices = @('api', 'web')
  if ($Variant -eq 'edge') { $profiles += 'edge'; $services += 'edge'; $upServices += 'edge' }
  if ($Kind -eq 'backend') { $profiles = @('backend'); $services = @('mssql', 'db-init', 'api'); $buildServices = @('db-init', 'api'); $upServices = @('api') }
  if ($Kind -eq 'component') { $profiles = @('component', 'cypress', 'e2e'); $services = @(); $buildServices = @('cypress'); $upServices = @() }
  $compose = Get-ComposeArgs $project $profiles ([bool]$KeepEnv)

  $timings = [ordered]@{ suite = $name; project = $project; setupBuildSeconds = 0; startupToHealthySeconds = 0; testsSeconds = 0; collectSeconds = 0; teardownSeconds = 0; totalSeconds = 0 }
  $total = [System.Diagnostics.Stopwatch]::StartNew()
  $ok = $false
  $setupFailed = $null
  $verdict = $null
  $label = $name

  try {
    Write-Step $logTag "run $($script:RunId), project $project, results in $out"
    $swept = Remove-TestResources '' 6 $logTag
    if ($swept -gt 0) { Write-Step $logTag "swept $swept orphaned resource(s) older than 6 h" }

    # ---- build
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    if (-not $NoBuild) {
      Write-Step $logTag "building images: $($buildServices -join ', ')"
      $build = Invoke-Logged -File 'docker' -Arguments ($compose + @('build') + $buildServices) -LogFile ([System.IO.Path]::Combine($logs, 'build.log')) -TimeoutMinutes 60
      if ($build.ExitCode -ne 0) { throw "docker compose build failed (exit $($build.ExitCode)); see logs/build.log" }
    }
    $timings.setupBuildSeconds = Get-SecondsRounded $clock

    # ---- up
    if ($upServices.Count -gt 0) {
      $clock = [System.Diagnostics.Stopwatch]::StartNew()
      Write-Step $logTag "starting $($upServices -join ', ') (mssql and db-init first)"
      $up = Invoke-Logged -File 'docker' -Arguments ($compose + @('up', '-d', '--no-build') + $upServices) -LogFile ([System.IO.Path]::Combine($logs, 'up.log')) -TimeoutMinutes 20
      if ($up.ExitCode -ne 0) { throw "docker compose up failed (exit $($up.ExitCode)); see logs/up.log and the service logs" }
      Wait-StackHealthy $compose $services 5 $logTag
      $timings.startupToHealthySeconds = Get-SecondsRounded $clock
      Write-Step $logTag "healthy after $($timings.startupToHealthySeconds) s"
    }

    # ---- tests
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    if ($Kind -eq 'backend') {
      Write-Step $logTag 'backend stack is up (mssql, db-init done, api healthy); no tests run in this suite'
      $ok = $true
    } elseif ($Kind -eq 'component') {
      $limit = $TimeoutMinutes
      if ($limit -le 0) { $limit = 90 }
      $runArgs = @('run', '--rm', '--no-deps', '-T', 'component', 'cypress/scripts/component-run.cjs', '--results-dir', '/out/results')
      if ($Spec -ne '') { $runArgs += @('--spec', $Spec) }
      if ($ComponentOnly -ne '') { $runArgs += @('--only', $ComponentOnly) }
      Write-Step $logTag "running the component specs (limit $limit min)"
      $run = Invoke-Logged -File 'docker' -Arguments ($compose + $runArgs) -LogFile ([System.IO.Path]::Combine($logs, 'cypress.log')) -TimeoutMinutes $limit
      $summary = [System.IO.Path]::Combine($resultsDir, 'component-summary.json')
      $summaryOk = $false
      if (Test-Path -LiteralPath $summary) {
        try { $summaryOk = ([System.IO.File]::ReadAllText($summary) | ConvertFrom-Json).ok -eq $true } catch { $summaryOk = $false }
      }
      # The runner printed the RESULT / FLAKY lines itself; keep them in summary.log.
      foreach ($line in @(Get-Content -LiteralPath ([System.IO.Path]::Combine($logs, 'cypress.log')) -ErrorAction SilentlyContinue)) {
        if ($line -match '^\[component\] (RESULT|FLAKY) ') { Write-Utf8Line $summaryFile $line }
      }
      if ($run.TimedOut) { Write-Utf8Line $summaryFile "[component] RESULT all specs: timed out after $limit min (exit 1)" }
      $ok = ($summaryOk -and $run.ExitCode -eq 0 -and -not $run.TimedOut)
    } else {
      $baseUrl = 'http://localhost:4173'
      $specList = $Spec
      if ($specList -ne '') { $specList = ConvertTo-SpecList $Spec 'cypress/e2e' }
      $limit = $TimeoutMinutes
      if ($Variant -eq 'edge') {
        $baseUrl = 'http://127.0.0.1:8788'
        if ($specList -eq '') { $specList = 'cypress/e2e/seo-edge.cy.ts' }
        if ($limit -le 0) { $limit = 20 }
      } elseif ($Variant -eq 'analytics') {
        if ($specList -eq '') { $specList = 'cypress/e2e/analytics-consent.cy.ts' }
        if ($limit -le 0) { $limit = 25 }
      } else {
        if ($specList -eq '') {
          $listed = & node ([System.IO.Path]::Combine($script:Repo, 'tests', 'env', 'e2e', 'shards.mjs')) --shards $ShardCount --shard $Shard
          if ($LASTEXITCODE -ne 0 -or -not $listed) { throw 'shards.mjs did not return a spec list' }
          $specList = ([string]($listed | Select-Object -First 1)).Trim()
        }
        if ($limit -le 0) { $limit = 120 }
      }
      $specCount = @($specList.Split(',')).Count
      $label = "$name ($specCount specs)"
      Write-Step $logTag "running $specCount spec(s) against $baseUrl (limit $limit min)"
      $resultsName = "$name.json"
      $runArgs = @('run', '--rm', '--no-deps', '-T', 'cypress', 'cypress/scripts/cypress-run.cjs', '--testing-type', 'e2e', '--browser', 'electron',
        '--base-url', $baseUrl, '--spec', $specList, '--results', "/out/results/$resultsName")
      $run = Invoke-Logged -File 'docker' -Arguments ($compose + $runArgs) -LogFile ([System.IO.Path]::Combine($logs, 'cypress.log')) -TimeoutMinutes $limit
      if ($run.TimedOut) { Write-Utf8Line $summaryFile "$prefix RESULT ${name}: timed out after $limit min (exit 1)" }
      $verdict = Write-CypressVerdict ([System.IO.Path]::Combine($resultsDir, $resultsName)) $prefix $name $summaryFile
      $ok = ($verdict.Ok -and -not $run.TimedOut)
    }
    $timings.testsSeconds = Get-SecondsRounded $clock
  }
  catch {
    $setupFailed = $_.Exception.Message
    Write-Host "$prefix $setupFailed" -ForegroundColor Red
    Write-Utf8Line $summaryFile "$prefix RESULT ${name}: setup failed: $(($setupFailed -split "`r?`n")[0]) (exit 1)"
    $ok = $false
  }
  finally {
    # ---- collect (best effort: a failing collect never hides the verdict)
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    try {
      foreach ($service in $services) {
        $null = Invoke-Logged -File 'docker' -Arguments ($compose + @('logs', '--no-color', '--timestamps', $service)) -LogFile ([System.IO.Path]::Combine($logs, "$service.log")) -Quiet
        $id = (Get-DockerOutput ($compose + @('ps', '-a', '-q', $service))).Output | Select-Object -First 1
        if ($id) {
          $state = (Get-DockerOutput @('inspect', '--format', '{{json .State}}', [string]$id)).Output -join [System.Environment]::NewLine
          if ($state) { Write-Utf8File ([System.IO.Path]::Combine($logs, "$service.state.json")) $state }
        }
        $logFile = [System.IO.Path]::Combine($logs, "$service.log")
        if ((Test-Path -LiteralPath $logFile) -and (Get-Item -LiteralPath $logFile).Length -eq 0) { Remove-Item -LiteralPath $logFile }
      }
      Remove-SecretsFromFiles $logs @($sa, $runtime)
    } catch {
      Write-Host "$prefix collecting logs failed: $($_.Exception.Message)" -ForegroundColor Yellow
    }
    $timings.collectSeconds = Get-SecondsRounded $clock

    # ---- teardown
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    if ($KeepEnv) {
      Write-Step $logTag "-KeepEnv: the environment is left running (project $project)."
      Write-Step $logTag "  web http://localhost:4173, api http://localhost:5190, mssql localhost,14330 (sa; the password is in the container: docker exec <mssql container> printenv MSSQL_SA_PASSWORD)"
      Write-Step $logTag "  remove it with: powershell -File tests/env/run.ps1 -Suite clean -RunId $($script:RunId)"
    } else {
      $null = Invoke-Logged -File 'docker' -Arguments ($compose + @('down', '-v', '--remove-orphans', '--timeout', '10')) -LogFile ([System.IO.Path]::Combine($logs, 'down.log')) -TimeoutMinutes 5 -Quiet
      $left = Get-LeftoverCount $project
      if ($left -gt 0) {
        # Only this project's resources (name prefix ff-test- and the project label).
        $null = Remove-TestResources '' 0 $logTag $project
        $left = Get-LeftoverCount $project
      }
      if ($left -gt 0) {
        Write-Host "$prefix teardown left $left labelled resource(s) of project $project" -ForegroundColor Red
        $ok = $false
      }
    }
    $timings.teardownSeconds = Get-SecondsRounded $clock
    $timings.totalSeconds = Get-SecondsRounded $total
    $timings['ok'] = $ok
    if ($null -ne $verdict) {
      $timings['specs'] = $verdict.Specs; $timings['passed'] = $verdict.Passed; $timings['failed'] = $verdict.Failed; $timings['pending'] = $verdict.Pending
    }
    Write-Utf8File ([System.IO.Path]::Combine($out, 'timings.json')) (($timings | ConvertTo-Json -Depth 4) + [System.Environment]::NewLine)
    Clear-StackEnv $envNames
    $sa = $null; $runtime = $null
  }
  Write-Step $logTag "$name finished in $($timings.totalSeconds) s (setup/build $($timings.setupBuildSeconds), startup $($timings.startupToHealthySeconds), tests $($timings.testsSeconds), collect $($timings.collectSeconds), teardown $($timings.teardownSeconds)); $(if ($ok) { 'PASSED' } else { 'FAILED' })"
  return $ok
}

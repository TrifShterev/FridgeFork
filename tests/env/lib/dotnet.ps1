# The .NET test suites (unit, integration, api) of tests/env/run.ps1. Dot-sourced after lib/common.ps1. Owner: qa-test.
#
# `dotnet test` combined with the xUnit report switches fails here with an MTP "Handshake failure", so the test executables are
# run directly: tests/<P>/bin/<cfg>/net10.0/<P>.exe (Windows) or `dotnet <P>.dll`, with
#   --results-directory <dir> --report-xunit-xml --report-xunit-html --long-running 120 --max-threads N
# and, for the two integration projects, --hangdump --hangdump-timeout 15m (a dump of a stuck run lands in the results folder).
# The integration projects start SQL Server themselves (one shared Testcontainers container per process, or the instance in
# FRIDGEFORK_TESTS_SQLSERVER when set); nothing here starts Docker for them. Api.IntegrationTests splits its database tests
# into the collections Database.A-D (run in parallel, one database each) and Database.Serial (runs alone); every class carries
# [Trait("DbGroup", "A|B|C|D|Serial|NonDb")], so -DbGroup selects a CI shard.

$script:UnitProjects = @('FridgeFork.Application.Tests', 'FridgeFork.ArchitectureTests')
$script:IntegrationProjects = @('FridgeFork.Importer.Tests', 'FridgeFork.Api.IntegrationTests')
$script:ApiProjects = @('FridgeFork.Api.IntegrationTests')
$script:HangDumpProjects = @('FridgeFork.Importer.Tests', 'FridgeFork.Api.IntegrationTests')
$script:DbGroups = @('A', 'B', 'C', 'D', 'Serial', 'NonDb')

function Get-NewestXunitXml([string]$Folder) {
  return (@(Get-ChildItem -LiteralPath $Folder -Filter '*.xml' -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending) | Select-Object -First 1)
}

# Counts of an xUnit v3 XML report: @{ Total; Passed; Failed; Skipped } or $null when unreadable.
function Read-XunitCounts([string]$Folder) {
  $file = Get-NewestXunitXml $Folder
  if (-not $file) { return $null }
  try {
    [xml]$doc = [System.IO.File]::ReadAllText($file.FullName)
    $total = 0; $failed = 0; $skipped = 0; $passed = 0
    foreach ($assembly in @($doc.SelectNodes('//assembly'))) {
      $total += [int]$assembly.GetAttribute('total')
      $failed += [int]$assembly.GetAttribute('failed')
      $skipped += [int]$assembly.GetAttribute('skipped')
      $passed += [int]$assembly.GetAttribute('passed')
    }
    return @{ Total = $total; Passed = $passed; Failed = $failed; Skipped = $skipped }
  } catch { return $null }
}

# Durations from the report: per test collection (the Database.* groups; every other class is its own collection and is
# merged into "NonDb") the wall time (first start to last finish), the summed test time and the test count; and the slowest
# classes by summed test time. @{ Groups = @(...); Classes = @(...) } or $null when unreadable.
function Get-XunitDurations([string]$Folder, [int]$Top = 20) {
  $file = Get-NewestXunitXml $Folder
  if (-not $file) { return $null }
  try {
    [xml]$doc = [System.IO.File]::ReadAllText($file.FullName)
    $invariant = [System.Globalization.CultureInfo]::InvariantCulture
    $groups = @{}
    $classes = @{}
    foreach ($collection in @($doc.SelectNodes('//collection'))) {
      $name = $collection.GetAttribute('name')
      if ($name -notlike 'Database.*') { $name = 'NonDb' }
      if (-not $groups.ContainsKey($name)) { $groups[$name] = @{ Tests = 0; Sum = 0.0; First = [DateTimeOffset]::MaxValue; Last = [DateTimeOffset]::MinValue } }
      $g = $groups[$name]
      foreach ($test in @($collection.SelectNodes('test'))) {
        $seconds = [double]::Parse($test.GetAttribute('time'), $invariant)
        $type = $test.GetAttribute('type')
        $g.Tests += 1; $g.Sum += $seconds
        if (-not $classes.ContainsKey($type)) { $classes[$type] = @{ Tests = 0; Sum = 0.0 } }
        $classes[$type].Tests += 1; $classes[$type].Sum += $seconds
        $start = [DateTimeOffset]::Parse($test.GetAttribute('start-rtf'), $invariant)
        $finish = [DateTimeOffset]::Parse($test.GetAttribute('finish-rtf'), $invariant)
        if ($start -lt $g.First) { $g.First = $start }
        if ($finish -gt $g.Last) { $g.Last = $finish }
      }
    }
    $groupRows = @($groups.Keys | Sort-Object | ForEach-Object {
        $g = $groups[$_]
        [ordered]@{ group = $_; tests = $g.Tests; wallSeconds = [Math]::Round(($g.Last - $g.First).TotalSeconds, 1); sumSeconds = [Math]::Round($g.Sum, 1) }
      })
    $classRows = @($classes.Keys | ForEach-Object { [ordered]@{ class = $_; tests = $classes[$_].Tests; seconds = [Math]::Round($classes[$_].Sum, 1) } } |
        Sort-Object -Property @{ Expression = { $_.seconds }; Descending = $true } | Select-Object -First $Top)
    return @{ Groups = $groupRows; Classes = $classRows }
  } catch { return $null }
}

function Format-Seconds([double]$Seconds) {
  $span = [TimeSpan]::FromSeconds($Seconds)
  return ('{0:00}:{1:00}:{2:00}' -f [int][Math]::Floor($span.TotalHours), $span.Minutes, $span.Seconds)
}

function Invoke-DotnetSuite {
  param(
    [ValidateSet('unit', 'integration', 'api')][string]$Suite,
    [string]$Configuration = 'Debug',
    [switch]$NoBuild,
    [int]$MaxThreads = 4,
    [int]$TimeoutMinutes = 0,
    [string]$DbGroup = ''
  )
  $projects = $script:UnitProjects
  if ($Suite -eq 'integration') { $projects = $script:IntegrationProjects }
  if ($Suite -eq 'api') { $projects = $script:ApiProjects }
  if ($TimeoutMinutes -le 0) { if ($Suite -eq 'unit') { $TimeoutMinutes = 20 } else { $TimeoutMinutes = 240 } }

  $groupFilters = @()
  if ($DbGroup -ne '') {
    if ($Suite -ne 'api') { throw "-DbGroup applies to -Suite api only (got -Suite $Suite)" }
    foreach ($g in ($DbGroup -split '[,+]' | ForEach-Object { $_.Trim() } | Where-Object { $_ -ne '' })) {
      if ($script:DbGroups -notcontains $g) { throw "-DbGroup '$g' is not one of: $($script:DbGroups -join ', ')" }
      $groupFilters += @('--filter-trait', "DbGroup=$g")   # several --filter-trait values are OR-ed
    }
  }

  $runRoot = Initialize-Directory ([System.IO.Path]::Combine($script:ResultsRoot, $script:RunId))
  $out = Initialize-Directory ([System.IO.Path]::Combine($runRoot, $Suite))
  $summaryFile = [System.IO.Path]::Combine($runRoot, 'summary.log')
  $timings = [ordered]@{ suite = $Suite; dbGroup = $DbGroup; maxThreads = $MaxThreads; buildSeconds = 0; testsSeconds = 0; totalSeconds = 0; projects = @() }
  $total = [System.Diagnostics.Stopwatch]::StartNew()
  $allOk = $true

  # Build once per suite, before the first test process starts.
  $buildFailed = @{}
  $buildSeconds = @{}
  foreach ($project in $projects) {
    $projectDir = [System.IO.Path]::Combine($script:Repo, 'tests', $project)
    $results = Initialize-Directory ([System.IO.Path]::Combine($out, $project))
    $buildSeconds[$project] = 0
    if ($NoBuild) { continue }
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    Write-Step $Suite "building $project ($Configuration)"
    $build = Invoke-Logged -File 'dotnet' -Arguments @('build', [System.IO.Path]::Combine($projectDir, "$project.csproj"), '-c', $Configuration, '--nologo', '-v', 'quiet') -LogFile ([System.IO.Path]::Combine($results, 'build.log')) -TimeoutMinutes 15
    $buildSeconds[$project] = Get-SecondsRounded $clock
    if ($build.ExitCode -ne 0) { $buildFailed[$project] = $true }
  }

  foreach ($project in $projects) {
    $projectDir = [System.IO.Path]::Combine($script:Repo, 'tests', $project)
    $results = [System.IO.Path]::Combine($out, $project)
    $row = [ordered]@{ project = $project; buildSeconds = $buildSeconds[$project]; testsSeconds = 0; exitCode = 0; peakWorkingSetMB = 0; peakTreeMB = 0 }

    if ($buildFailed.ContainsKey($project)) {
      Write-Utf8Line $summaryFile "[$Suite] RESULT ${project}: build failed (exit 1)"
      Write-Host "[$Suite] RESULT ${project}: build failed (exit 1)" -ForegroundColor Red
      $row.exitCode = 1; $allOk = $false; $timings.projects += $row
      continue
    }

    $binDir = [System.IO.Path]::Combine($projectDir, 'bin', $Configuration, 'net10.0')
    $exe = [System.IO.Path]::Combine($binDir, "$project.exe")
    $testArgs = @('--results-directory', $results,
      '--report-xunit-xml', '--report-xunit-xml-filename', "$project.xml",
      '--report-xunit-html', '--report-xunit-html-filename', "$project.html",
      '--long-running', '120', '--max-threads', [string]$MaxThreads)
    if ($script:HangDumpProjects -contains $project) { $testArgs += @('--hangdump', '--hangdump-timeout', '15m') }
    if ($project -eq 'FridgeFork.Api.IntegrationTests') { $testArgs += $groupFilters }
    if ((Test-IsWindows) -and (Test-Path -LiteralPath $exe)) {
      $file = $exe; $arguments = $testArgs
    } else {
      $file = 'dotnet'; $arguments = @([System.IO.Path]::Combine($binDir, "$project.dll")) + $testArgs
    }

    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    Write-Step $Suite "running $project (limit $TimeoutMinutes min)"
    $run = Invoke-Logged -File $file -Arguments $arguments -LogFile ([System.IO.Path]::Combine($results, 'console.log')) -TimeoutMinutes $TimeoutMinutes
    $row.testsSeconds = Get-SecondsRounded $clock
    $row.exitCode = $run.ExitCode
    $row.peakWorkingSetMB = $run.PeakWorkingSetMB
    $row.peakTreeMB = $run.PeakTreeMB
    $counts = Read-XunitCounts $results
    $text = 'no report'
    if ($null -ne $counts) { $text = "$($counts.Passed) passed, $($counts.Failed) failed, $($counts.Skipped) skipped" }
    if ($run.TimedOut) { $text = "timed out after $TimeoutMinutes min" }
    $code = $run.ExitCode
    if ($run.TimedOut) { $code = 1 }
    if ($code -eq 0 -and $null -ne $counts -and $counts.Failed -gt 0) { $code = 1 }
    $color = [System.ConsoleColor]::Green
    if ($code -ne 0) { $color = [System.ConsoleColor]::Red; $allOk = $false }
    $line = "[$Suite] RESULT ${project}: $text (exit $code)"
    Write-Host $line -ForegroundColor $color
    Write-Utf8Line $summaryFile $line

    $memory = "[$Suite] MEMORY ${project}: largest process peak working set $($run.PeakWorkingSetMB) MB, process tree peak (sum, sampled every 5 s) $($run.PeakTreeMB) MB, wall $(Format-Seconds $row.testsSeconds)"
    Write-Host $memory
    Write-Utf8Line $summaryFile $memory

    $durations = Get-XunitDurations $results
    if ($null -ne $durations) {
      $row['groups'] = $durations.Groups
      $row['slowestClasses'] = $durations.Classes
      foreach ($g in $durations.Groups) {
        if ($g.group -like 'Database.*' -or $project -eq 'FridgeFork.Api.IntegrationTests') {
          $groupLine = "[$Suite] GROUP ${project} $($g.group): $($g.tests) tests, wall $(Format-Seconds $g.wallSeconds), summed $(Format-Seconds $g.sumSeconds)"
          Write-Host $groupLine
          Write-Utf8Line $summaryFile $groupLine
        }
      }
      $slow = @($durations.Classes | ForEach-Object { '{0,8:N1} s  {1,4} tests  {2}' -f $_.seconds, $_.tests, $_.class })
      Write-Utf8File ([System.IO.Path]::Combine($results, 'slowest-classes.txt')) (($slow -join [System.Environment]::NewLine) + [System.Environment]::NewLine)
    }
    $timings.projects += $row
  }

  $timings.totalSeconds = Get-SecondsRounded $total
  $timings.testsSeconds = [Math]::Round((($timings.projects | ForEach-Object { $_.testsSeconds } | Measure-Object -Sum).Sum), 1)
  $timings.buildSeconds = [Math]::Round((($timings.projects | ForEach-Object { $_.buildSeconds } | Measure-Object -Sum).Sum), 1)
  $timings['ok'] = $allOk
  Write-Utf8File ([System.IO.Path]::Combine($out, 'timings.json')) (($timings | ConvertTo-Json -Depth 6) + [System.Environment]::NewLine)

  if ($Suite -ne 'unit') {
    # Testcontainers' Ryuk removes the SQL Server container when the test process ends; say so if one is still there.
    try {
      $remaining = 0
      for ($attempt = 0; $attempt -lt 15; $attempt++) {
        # Ryuk itself (testcontainers/ryuk) lingers a few seconds after its last client is gone; it is not a test database.
        $left = Get-DockerOutput @('ps', '--filter', 'label=org.testcontainers=true', '--filter', 'status=running', '--format', '{{.Image}}')
        $remaining = @($left.Output | Where-Object { $_ -ne '' -and $_ -notlike 'testcontainers/ryuk*' }).Count
        if ($left.ExitCode -ne 0 -or $remaining -eq 0) { break }
        Start-Sleep -Seconds 2
      }
      if ($remaining -gt 0) {
        Write-Host "[$Suite] WARNING: $remaining Testcontainers container(s) still running 30 s after the test process ended" -ForegroundColor Yellow
      }
    } catch { }
  }
  return $allOk
}

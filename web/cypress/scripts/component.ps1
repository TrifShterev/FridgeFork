<#
.SYNOPSIS
  Runs the Cypress component specs in two passes: the functional specs in one run, the visual specs in small batches.

.DESCRIPTION
  A visual spec is a component spec that calls cy.matchImage() (@pixsame/cypress-plugin-visual-regression-diff). The
  split is decided by content, not by file name, so a new visual spec is picked up without editing this script. A spec
  that mixes functional and visual tests counts as visual.

  Pass 1: every functional component spec in one `cypress run --component --spec <list>` process.
  Pass 2: the visual specs in batches of -BatchSize. Each batch is a fresh Cypress process (fresh Electron, fresh spec
          bundle), so a long run never reaches the screenshot step with a heap full of earlier tests (the flake).

  Cypress runs as `node node_modules/cypress/bin/cypress` (what `npx cypress` starts), with the working directory web/.
  ELECTRON_RUN_AS_NODE is cleared first. Each process writes its full output to a log in -LogDir.

  When every pass and batch passes, the *.actual.png files the visual plugin leaves behind are deleted. On a failure they
  are kept so the diffs can be inspected.

  Exit code: 0 when every pass and batch passed (and at least one spec ran), 1 otherwise.
  Owner: qa-test. Plain `npx cypress run --component` (all specs, one process) still works as before.

.PARAMETER Only
  functional: pass 1 only. visual: pass 2 only. Default: both passes.

.PARAMETER BatchSize
  Visual specs per batch in pass 2. Default 6.

.PARAMETER Spec
  One or more wildcard patterns. A spec runs only if its path relative to web/ (e.g. 'src/ui/*') or its file name
  (e.g. 'Snap*') matches one of them. The matching specs are then split into the two passes as usual.

.PARAMETER LogDir
  Folder for the per-process logs. Default: <repo>/.local/component/<yyyyMMdd-HHmmss>.

.EXAMPLE
  powershell -File cypress/scripts/component.ps1
.EXAMPLE
  powershell -File cypress/scripts/component.ps1 -Only visual -BatchSize 4
.EXAMPLE
  powershell -File cypress/scripts/component.ps1 -Spec 'Snap*', 'ContactForm.cy.ts'
#>
[CmdletBinding()]
param(
  [ValidateSet('functional', 'visual')]
  [string]$Only,

  [ValidateRange(1, 200)]
  [int]$BatchSize = 6,

  [string[]]$Spec = @(),

  [string]$LogDir = '',

  # Visual baselines are rewritten (pluginVisualRegressionUpdateImages=true). Use only for an intentional refresh.
  [switch]$UpdateImages
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# VS Code and other Electron-based terminals export ELECTRON_RUN_AS_NODE=1, which makes Cypress's Electron run as plain Node.
Remove-Item -Path Env:ELECTRON_RUN_AS_NODE -ErrorAction SilentlyContinue

$web = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
# Cypress must run from web/ (the folder with cypress.config.ts); started from the repo root it fails.
Set-Location -LiteralPath $web

$cypressCli = Join-Path $web 'node_modules\cypress\bin\cypress'
if (-not (Test-Path -LiteralPath $cypressCli)) {
  throw "Cypress CLI not found at $cypressCli. Run 'npm ci' in web/ first."
}

# Node is started directly instead of through npx.cmd: cmd.exe would cap the --spec list at 8191 characters.
$maxSpecListChars = 24000

if ([string]::IsNullOrWhiteSpace($LogDir)) {
  $LogDir = Join-Path $web ("..\.local\component\" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
$LogDir = [System.IO.Path]::GetFullPath($LogDir)
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null

function Write-Step([string]$Message) { Write-Host "[component] $Message" -ForegroundColor Cyan }

function Test-SpecFilter([string]$RelativePath, [string]$FileName) {
  if ($Spec.Count -eq 0) { return $true }
  foreach ($pattern in $Spec) {
    if ($RelativePath -like $pattern -or $FileName -like $pattern) { return $true }
  }
  return $false
}

# ---- Discovery: the same globs as cypress.config.ts (component specPattern), classified by content ----
$files = @(Get-ChildItem -LiteralPath @((Join-Path $web 'src'), (Join-Path $web 'cypress\component')) -Recurse -File |
  Where-Object { $_.Name -match '\.cy\.tsx?$' } |
  Sort-Object FullName)

$candidates = foreach ($file in $files) {
  $relative = $file.FullName.Substring($web.Length + 1).Replace('\', '/')
  if (-not (Test-SpecFilter $relative $file.Name)) { continue }
  [pscustomobject]@{
    Path   = $relative
    Visual = [bool](Select-String -LiteralPath $file.FullName -Pattern 'matchImage' -SimpleMatch -Quiet)
  }
}
$candidates = @($candidates)

$functional = @($candidates | Where-Object { -not $_.Visual } | ForEach-Object { $_.Path })
$visual = @($candidates | Where-Object { $_.Visual } | ForEach-Object { $_.Path })

Write-Step ("{0} component specs found: {1} functional, {2} visual (matchImage)." -f $candidates.Count, $functional.Count, $visual.Count)
if ($candidates.Count -eq 0) {
  Write-Host "[component] No spec matched. Check -Spec." -ForegroundColor Red
  exit 1
}

# ---- Running one Cypress process and reading its log ----
function Invoke-CypressProcess([string[]]$SpecPaths, [string]$LogPath) {
  $list = $SpecPaths -join ','
  if ($list.Length -gt $maxSpecListChars) {
    throw "The --spec list is $($list.Length) characters (limit $maxSpecListChars). Use a smaller -Spec filter."
  }
  $previous = $ErrorActionPreference
  $ErrorActionPreference = 'Continue'   # native stderr lines must not end the script in Windows PowerShell 5.1
  # Windows PowerShell 5.1's Tee-Object has no -Encoding, so the log is written here as UTF-8 (no BOM).
  $writer = [System.IO.StreamWriter]::new($LogPath, $false, [System.Text.UTF8Encoding]::new($false))
  try {
    $extra = @()
    if ($UpdateImages) { $extra = @('--expose', 'pluginVisualRegressionUpdateImages=true') }
    # Native output is decoded with the console code page; Cypress writes UTF-8 box glyphs, which otherwise arrive as
    # multi-character mojibake and break the summary parsing (a green run was reported as CRASH).
    [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
    & node $cypressCli run --component --spec $list --reporter spec @extra 2>&1 | ForEach-Object {
      $text = "$_"
      $writer.WriteLine($text)
      Write-Host $text
    }
    return $LASTEXITCODE
  } finally {
    $writer.Dispose()
    $ErrorActionPreference = $previous
  }
}

function ConvertTo-Count([string]$Value) {
  if ($Value -eq '-') { return 0 }
  return [int]$Value
}

function Read-CypressLog([string]$LogPath) {
  # The vertical edge of Cypress's result box (U+2502), built from its code point: this file stays ASCII.
  $boxEdge = [string][char]0x2502
  $summary = $null
  $failedSpecs = @()
  $retries = @()
  $specRows = 0
  $currentSpec = ''
  foreach ($line in @(Get-Content -LiteralPath $LogPath -Encoding utf8)) {
    if ($line -match '^\s*Running:\s+(\S+)') { $currentSpec = $Matches[1]; continue }
    # A failed attempt that Cypress retried (runMode retries: 1): "(Attempt 1 of 2) <title>", then the passing run of it.
    if ($line -match '\(Attempt (\d+) of (\d+)\)\s+(.+?)\s*$') {
      $retries += [pscustomobject]@{ Spec = $currentSpec; Attempt = "$($Matches[1])/$($Matches[2])"; Title = $Matches[3] }
      continue
    }
    # Per-spec row of the "Run Finished" box: glyph, spec, duration, tests, passing, failing, pending, skipped.
    if ($line -match ('^\s*' + $boxEdge + '\s*\S+\s+(\S+\.cy\.tsx?)\s+(\S+)\s+(\S+)\s+(\S+)\s+(\S+)\s+(\S+)\s+(\S+)\s*' + $boxEdge)) {
      $specRows++
      if ((ConvertTo-Count $Matches[5]) -gt 0) { $failedSpecs += $Matches[1] }
      continue
    }
    # Totals row: "All specs passed!" or "N of M failed (P%)".
    if ($line -match '^\s*\S+\s+(All specs passed!|\d+ of \d+ failed.*?)\s{2,}(\S+)\s+(\S+)\s+(\S+)\s+(\S+)\s+(\S+)\s+(\S+)\s*$') {
      $summary = [pscustomobject]@{
        Label    = $Matches[1]
        Tests    = ConvertTo-Count $Matches[3]
        Passing  = ConvertTo-Count $Matches[4]
        Failing  = ConvertTo-Count $Matches[5]
        Pending  = ConvertTo-Count $Matches[6]
        Skipped  = ConvertTo-Count $Matches[7]
      }
    }
  }
  [pscustomobject]@{
    Summary     = $summary
    Specs       = $specRows
    FailedSpecs = @($failedSpecs)
    Retries     = @($retries)
  }
}

# ---- Passes ----
$results = New-Object System.Collections.Generic.List[object]
$retried = New-Object System.Collections.Generic.List[object]
$overall = [System.Diagnostics.Stopwatch]::StartNew()

function Invoke-Pass([string]$Pass, [string]$Batch, [string[]]$SpecPaths, [string]$LogPath) {
  Write-Step ("Pass {0} batch {1}: {2} spec(s), log {3}" -f $Pass, $Batch, $SpecPaths.Count, $LogPath)
  $clock = [System.Diagnostics.Stopwatch]::StartNew()
  $exitCode = Invoke-CypressProcess -SpecPaths $SpecPaths -LogPath $LogPath
  $clock.Stop()
  $read = Read-CypressLog -LogPath $LogPath
  $passed = ($exitCode -eq 0) -and ($null -ne $read.Summary) -and ($read.Summary.Failing -eq 0)

  foreach ($retry in $read.Retries) {
    $retried.Add([pscustomobject]@{ Pass = $Pass; Batch = $Batch; Spec = $retry.Spec; Attempt = $retry.Attempt; Title = $retry.Title })
  }
  $results.Add([pscustomobject]@{
    Pass     = $Pass
    Batch    = $Batch
    Specs    = $SpecPaths.Count
    Tests    = if ($read.Summary) { $read.Summary.Tests } else { '?' }
    Passing  = if ($read.Summary) { $read.Summary.Passing } else { '?' }
    Failing  = if ($read.Summary) { $read.Summary.Failing } else { '?' }
    Result   = if ($passed) { 'PASS' } elseif ($null -eq $read.Summary) { 'CRASH' } else { 'FAIL' }
    Seconds  = [math]::Round($clock.Elapsed.TotalSeconds)
    FailedSpecs = $read.FailedSpecs
    Log      = $LogPath
  })
  Write-Step ("Pass {0} batch {1}: {2} in {3:N0} s" -f $Pass, $Batch, $results[$results.Count - 1].Result, $clock.Elapsed.TotalSeconds)
}

if ($Only -ne 'visual' -and $functional.Count -gt 0) {
  Invoke-Pass -Pass 'functional' -Batch '1/1' -SpecPaths $functional -LogPath (Join-Path $LogDir 'functional.log')
}

if ($Only -ne 'functional' -and $visual.Count -gt 0) {
  $batchCount = [math]::Ceiling($visual.Count / $BatchSize)
  for ($b = 0; $b -lt $batchCount; $b++) {
    $first = $b * $BatchSize
    $last = [math]::Min($first + $BatchSize, $visual.Count) - 1
    $batchSpecs = @($visual[$first..$last])
    $label = "$($b + 1)/$batchCount"
    $logName = 'visual-{0:D2}.log' -f ($b + 1)
    Invoke-Pass -Pass 'visual' -Batch $label -SpecPaths $batchSpecs -LogPath (Join-Path $LogDir $logName)
  }
}

$overall.Stop()

# ---- Summary ----
$allPassed = ($results.Count -gt 0) -and (@($results | Where-Object { $_.Result -ne 'PASS' }).Count -eq 0)

Write-Host ''
Write-Host '==== Component run summary ====' -ForegroundColor Cyan
$results | Select-Object Pass, Batch, Specs, Tests, Passing, Failing, Result, Seconds | Format-Table -AutoSize | Out-Host

$totalTests = 0; $totalPassing = 0; $totalFailing = 0
foreach ($r in $results) {
  if ($r.Tests -is [int]) { $totalTests += $r.Tests }
  if ($r.Passing -is [int]) { $totalPassing += $r.Passing }
  if ($r.Failing -is [int]) { $totalFailing += $r.Failing }
}
Write-Host ("Totals: {0} tests, {1} passing, {2} failing; {3} process(es); wall time {4:N0} s ({5:N1} min)." -f `
  $totalTests, $totalPassing, $totalFailing, $results.Count, $overall.Elapsed.TotalSeconds, $overall.Elapsed.TotalMinutes)

$failedResults = @($results | Where-Object { $_.Result -ne 'PASS' })
foreach ($row in $failedResults) {
  Write-Host ("  {0} {1} {2}: failing spec(s): {3}" -f $row.Result, $row.Pass, $row.Batch, ($row.FailedSpecs -join ', ')) -ForegroundColor Red
}

if ($retried.Count -gt 0) {
  Write-Host ''
  Write-Host 'Tests that failed an attempt and were then retried (listed in the failing specs above if they did not pass):' -ForegroundColor Yellow
  $retried | Format-Table -AutoSize -Wrap | Out-Host
} else {
  Write-Host 'No test needed a retry.'
}

if ($allPassed) {
  # The visual plugin leaves <name>.actual.png beside every screenshot it takes; they are only needed for a failed diff.
  $actual = @(Get-ChildItem -LiteralPath @((Join-Path $web 'cypress'), (Join-Path $web 'src')) -Recurse -File -Filter '*.actual.png')
  $actual | Remove-Item -Force
  Write-Step "Removed $($actual.Count) leftover *.actual.png file(s)."
} else {
  Write-Host "Keeping *.actual.png files for the failed diffs (see the logs in $LogDir)." -ForegroundColor Yellow
}

Write-Step "Logs: $LogDir"
if ($allPassed) {
  Write-Host 'All component passes green.' -ForegroundColor Green
  exit 0
}
Write-Host 'Component run FAILED.' -ForegroundColor Red
exit 1

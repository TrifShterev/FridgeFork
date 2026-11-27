# Shared helpers of tests/env/run.ps1 (dot-sourced). Windows PowerShell 5.1 and PowerShell 7 (Linux CI). Owner: qa-test.
# No `&&`, `??`, ternary or other 7-only syntax. No secret is ever written to a log or printed.

function Test-IsWindows { return ([System.Environment]::OSVersion.Platform -eq [System.PlatformID]::Win32NT) }

function Write-Step([string]$Tag, [string]$Message) { Write-Host "[$Tag] $Message" -ForegroundColor Cyan }

function Write-Utf8Line([string]$Path, [string]$Line) {
  [System.IO.File]::AppendAllText($Path, $Line + [System.Environment]::NewLine, (New-Object System.Text.UTF8Encoding($false)))
}

function Write-Utf8File([string]$Path, [string]$Text) {
  [System.IO.File]::WriteAllText($Path, $Text, (New-Object System.Text.UTF8Encoding($false)))
}

function Initialize-Directory([string]$Path) {
  $null = New-Item -ItemType Directory -Force -Path $Path
  return $Path
}

# ---- command lines ----
# One argument quoted for the Windows / .NET command-line parser (also what pwsh on Linux's Start-Process expects).
function ConvertTo-NativeArg([string]$Value) {
  if ($Value -eq '') { return '""' }
  if ($Value -notmatch '[\s"]') { return $Value }
  $escaped = $Value -replace '(\\*)"', '$1$1\"'
  $escaped = $escaped -replace '(\\+)$', '$1$1'
  return '"' + $escaped + '"'
}

function Join-NativeArgs([string[]]$Values) {
  return (($Values | ForEach-Object { ConvertTo-NativeArg ([string]$_) }) -join ' ')
}

# ---- secrets ----
# Random per run. Letters and digits plus a leading "Aa1!": meets the SQL Server complexity rules and stays inside the character
# set db-init.sh accepts. Never printed, never written to a file.
function New-RandomPassword([int]$Length = 24) {
  $alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'
  $bytes = New-Object byte[] $Length
  $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
  try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
  $chars = New-Object System.Collections.Generic.List[string]
  foreach ($b in $bytes) { $chars.Add([string]$alphabet[$b % $alphabet.Length]) }
  return 'Aa1!' + ($chars -join '')
}

# Replaces every occurrence of the given secrets in the text files of a folder (container logs).
function Remove-SecretsFromFiles([string]$Folder, [string[]]$Secrets) {
  if (-not (Test-Path -LiteralPath $Folder)) { return }
  foreach ($file in @(Get-ChildItem -LiteralPath $Folder -File -Recurse)) {
    $text = [System.IO.File]::ReadAllText($file.FullName)
    $changed = $false
    foreach ($secret in $Secrets) {
      if ($secret -ne '' -and $text.Contains($secret)) { $text = $text.Replace($secret, '***'); $changed = $true }
    }
    if ($changed) { Write-Utf8File $file.FullName $text }
  }
}

# ---- native commands ----
# Short docker call, output captured. stderr is discarded (docker prints progress there); the exit code is returned.
function Get-DockerOutput([string[]]$Arguments) {
  $previous = $ErrorActionPreference
  $ErrorActionPreference = 'Continue'
  try {
    $output = & docker @Arguments 2>$null
    $code = $LASTEXITCODE
  } finally { $ErrorActionPreference = $previous }
  return [pscustomobject]@{ Output = @($output | ForEach-Object { "$_" }); ExitCode = $code }
}

$script:EmptyStdin = $null
function Get-EmptyStdin {
  if ($null -eq $script:EmptyStdin) {
    $file = [System.IO.Path]::Combine([System.IO.Path]::GetTempPath(), "ff-test-empty-stdin-$PID.txt")
    [System.IO.File]::WriteAllText($file, '')
    $script:EmptyStdin = $file
  }
  return $script:EmptyStdin
}

function Read-NewText([string]$Path, [hashtable]$State, [string]$Key) {
  if (-not (Test-Path -LiteralPath $Path)) { return '' }
  $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
  try {
    $offset = [long]$State[$Key]
    if ($stream.Length -le $offset) { return '' }
    $null = $stream.Seek($offset, [System.IO.SeekOrigin]::Begin)
    $buffer = New-Object byte[] ($stream.Length - $offset)
    $read = $stream.Read($buffer, 0, $buffer.Length)
    $State[$Key] = $offset + $read
    return [System.Text.Encoding]::UTF8.GetString($buffer, 0, $read)
  } finally { $stream.Dispose() }
}

# Runs a long command (build, up, cypress run): stdout and stderr go to files, new lines are echoed to the console as they
# appear, and the whole output ends up in $LogFile. Returns @{ ExitCode; TimedOut }. A timeout kills the client process; the
# caller's `down -v` removes whatever it started.
# Working set of a process and its descendants (the test exe may be a controller that runs the real test host as a child,
# which is the case with the hang-dump extension). @{ SumBytes; MaxPeakBytes } at this moment; MaxPeakBytes is the largest
# per-process peak working set of the tree.
function Get-ProcessTreeMemory([int]$RootId) {
  $ids = New-Object System.Collections.Generic.List[int]
  $ids.Add($RootId)
  try {
    $pairs = @()
    if (Test-IsWindows) {
      $pairs = @(Get-CimInstance -ClassName Win32_Process -Property ProcessId, ParentProcessId -ErrorAction Stop | ForEach-Object { , @([int]$_.ProcessId, [int]$_.ParentProcessId) })
    } else {
      $pairs = @(& ps -e -o 'pid=,ppid=' 2>$null | ForEach-Object { $p = ("$_").Trim() -split '\s+'; if ($p.Count -eq 2) { , @([int]$p[0], [int]$p[1]) } })
    }
    $added = $true
    while ($added) {
      $added = $false
      foreach ($pair in $pairs) { if ($ids.Contains($pair[1]) -and -not $ids.Contains($pair[0])) { $ids.Add($pair[0]); $added = $true } }
    }
  } catch { }
  $sum = 0L; $maxPeak = 0L
  foreach ($id in $ids) {
    try {
      $p = [System.Diagnostics.Process]::GetProcessById($id)
      $sum += $p.WorkingSet64
      if ($p.PeakWorkingSet64 -gt $maxPeak) { $maxPeak = $p.PeakWorkingSet64 }
      $p.Dispose()
    } catch { }
  }
  return @{ SumBytes = $sum; MaxPeakBytes = $maxPeak }
}

function Invoke-Logged {
  param(
    [string]$File,
    [string[]]$Arguments,
    [string]$LogFile,
    [int]$TimeoutMinutes = 0,
    [switch]$Quiet
  )
  $errFile = "$LogFile.stderr"
  Remove-Item -LiteralPath $LogFile, $errFile -ErrorAction SilentlyContinue
  $process = Start-Process -FilePath $File -ArgumentList (Join-NativeArgs $Arguments) -PassThru -NoNewWindow `
    -RedirectStandardInput (Get-EmptyStdin) -RedirectStandardOutput $LogFile -RedirectStandardError $errFile
  $null = $process.Handle   # Windows PowerShell 5.1: keeps ExitCode readable after exit
  $state = @{ Out = 0; Err = 0 }
  $deadline = $null
  if ($TimeoutMinutes -gt 0) { $deadline = (Get-Date).AddMinutes($TimeoutMinutes) }
  $timedOut = $false
  $peakTreeBytes = 0; $peakProcessBytes = 0; $tick = 0
  while (-not $process.HasExited) {
    $null = $process.WaitForExit(1000)
    $tick += 1
    if (($tick % 5) -eq 1) {
      $memory = Get-ProcessTreeMemory $process.Id
      if ($memory.SumBytes -gt $peakTreeBytes) { $peakTreeBytes = $memory.SumBytes }
      if ($memory.MaxPeakBytes -gt $peakProcessBytes) { $peakProcessBytes = $memory.MaxPeakBytes }
    }
    if (-not $Quiet) {
      $text = (Read-NewText $LogFile $state 'Out') + (Read-NewText $errFile $state 'Err')
      if ($text -ne '') { [System.Console]::Out.Write($text) }
    }
    if ($null -ne $deadline -and (Get-Date) -gt $deadline) {
      $timedOut = $true
      # The test exe may have a child (the real test host): end the whole tree, not only the controller.
      if (Test-IsWindows) { try { & taskkill /PID $process.Id /T /F 2>$null | Out-Null } catch { } }
      try { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue } catch { }
      break
    }
  }
  if (-not $Quiet) {
    $text = (Read-NewText $LogFile $state 'Out') + (Read-NewText $errFile $state 'Err')
    if ($text -ne '') { [System.Console]::Out.Write($text) }
  }
  # One combined log: stdout, then the stderr lines.
  if (Test-Path -LiteralPath $errFile) {
    $stderr = [System.IO.File]::ReadAllText($errFile)
    if ($stderr -ne '') { [System.IO.File]::AppendAllText($LogFile, [System.Environment]::NewLine + '--- stderr ---' + [System.Environment]::NewLine + $stderr) }
    Remove-Item -LiteralPath $errFile -ErrorAction SilentlyContinue
  }
  $code = 1
  if ($process.HasExited) { $code = $process.ExitCode }
  return [pscustomobject]@{ ExitCode = $code; TimedOut = $timedOut; PeakWorkingSetMB = [Math]::Round($peakProcessBytes / 1MB); PeakTreeMB = [Math]::Round($peakTreeBytes / 1MB) }
}

# ---- labelled resources: cleanup and the orphan sweep ----
# Everything this tooling creates carries com.fridgefork.test=1 and com.fridgefork.test.run=<run id>, and a compose project
# named ff-test-*. Cleanup matches on those labels and that prefix only: never `docker system prune`, never an unlabelled resource.
$script:ProjectLabel = 'com.docker.compose.project'

function ConvertTo-Age([string]$Stamp) {
  if ([string]::IsNullOrWhiteSpace($Stamp)) { return [TimeSpan]::Zero }
  $trimmed = $Stamp.Trim() -replace '(\.\d{7})\d+', '$1'
  $trimmed = $trimmed -replace ' [A-Z]{3,5}$', ''
  $parsed = [DateTimeOffset]::MinValue
  if ([DateTimeOffset]::TryParse($trimmed, [System.Globalization.CultureInfo]::InvariantCulture, [System.Globalization.DateTimeStyles]::AssumeUniversal, [ref]$parsed)) {
    return ([DateTimeOffset]::UtcNow - $parsed)
  }
  return [TimeSpan]::Zero
}

# The labelled resources of one kind as objects { Id; Project; Age }.
# The inspect templates contain no double quotes: Windows PowerShell 5.1 strips them from native arguments.
function Get-TestResources([string]$Kind, [string]$LabelFilter) {
  $list = @()
  $inspectFormat = '{{json .Config.Labels}}|{{.Created}}'
  switch ($Kind) {
    'container' { $ids = (Get-DockerOutput @('ps', '-a', '-q', '--no-trunc', '--filter', $LabelFilter)).Output }
    'network' { $ids = (Get-DockerOutput @('network', 'ls', '-q', '--no-trunc', '--filter', $LabelFilter)).Output; $inspectFormat = '{{json .Labels}}|{{.Created}}' }
    'volume' { $ids = (Get-DockerOutput @('volume', 'ls', '-q', '--filter', $LabelFilter)).Output; $inspectFormat = '{{json .Labels}}|{{.CreatedAt}}' }
  }
  foreach ($id in @($ids | Where-Object { $_ -ne '' })) {
    $kindArgs = @($Kind, 'inspect', '--format', $inspectFormat, $id)
    if ($Kind -eq 'container') { $kindArgs = @('inspect', '--format', $inspectFormat, $id) }
    $row = (Get-DockerOutput $kindArgs).Output | Select-Object -First 1
    if (-not $row) { continue }
    $text = [string]$row
    $cut = $text.LastIndexOf('}|')
    if ($cut -lt 0) { continue }
    $project = ''
    try { $labels = $text.Substring(0, $cut + 1) | ConvertFrom-Json; $prop = $labels.PSObject.Properties['com.docker.compose.project']; if ($null -ne $prop) { $project = [string]$prop.Value } } catch { }
    $list += [pscustomobject]@{ Kind = $Kind; Id = $id; Project = $project; Age = (ConvertTo-Age $text.Substring($cut + 2)) }
  }
  return @($list)
}

# Removes resources of the runs that carry the test labels. With -RunId: that run, whatever its age. Without: every ff-test-*
# project whose resources are older than -OlderThanHours (0 = all). Returns the number of removed resources.
function Remove-TestResources([string]$RunId, [double]$OlderThanHours, [string]$Tag, [string]$Project = '') {
  $filter = 'label=com.fridgefork.test=1'
  if ($RunId -ne '') { $filter = "label=com.fridgefork.test.run=$RunId" }
  if ($Project -ne '') { $filter = "label=com.docker.compose.project=$Project" }
  $removed = 0
  foreach ($kind in @('container', 'network', 'volume')) {
    foreach ($item in (Get-TestResources $kind $filter)) {
      if ($item.Project -notlike 'ff-test-*') { continue }
      if ($RunId -eq '' -and $Project -eq '' -and $item.Age.TotalHours -lt $OlderThanHours) { continue }
      Write-Step $Tag "removing orphaned $($item.Kind) $($(if ($item.Kind -eq 'volume') { $item.Id } else { $item.Id.Substring(0, [Math]::Min(12, $item.Id.Length)) })) (project $($item.Project), age $([Math]::Round($item.Age.TotalHours, 1)) h)"
      switch ($kind) {
        'container' { $null = Get-DockerOutput @('rm', '-f', '-v', $item.Id) }
        'network' { $null = Get-DockerOutput @('network', 'rm', $item.Id) }
        'volume' { $null = Get-DockerOutput @('volume', 'rm', '-f', $item.Id) }
      }
      $removed += 1
    }
  }
  return $removed
}

# What is left of a compose project (must be empty after teardown): containers, networks and volumes.
function Get-LeftoverCount([string]$Project) {
  $filter = "label=com.docker.compose.project=$Project"
  $count = 0
  $count += @((Get-DockerOutput @('ps', '-a', '-q', '--filter', $filter)).Output | Where-Object { $_ -ne '' }).Count
  $count += @((Get-DockerOutput @('network', 'ls', '-q', '--filter', $filter)).Output | Where-Object { $_ -ne '' }).Count
  $count += @((Get-DockerOutput @('volume', 'ls', '-q', '--filter', $filter)).Output | Where-Object { $_ -ne '' }).Count
  return $count
}

function Assert-DockerAvailable {
  $info = Get-DockerOutput @('version', '--format', '{{.Server.Version}}')
  if ($info.ExitCode -ne 0) { throw 'Docker is not available (is Docker Desktop running?). `docker version` failed.' }
  $compose = Get-DockerOutput @('compose', 'version', '--short')
  if ($compose.ExitCode -ne 0) { throw 'The `docker compose` plugin (v2) is not available.' }
}

# Resources still carrying one run id (for the clean report).
function Get-LeftoverCountByRun([string]$RunId) {
  $filter = "label=com.fridgefork.test.run=$RunId"
  $count = 0
  $count += @((Get-DockerOutput @('ps', '-a', '-q', '--filter', $filter)).Output | Where-Object { $_ -ne '' }).Count
  $count += @((Get-DockerOutput @('network', 'ls', '-q', '--filter', $filter)).Output | Where-Object { $_ -ne '' }).Count
  $count += @((Get-DockerOutput @('volume', 'ls', '-q', '--filter', $filter)).Output | Where-Object { $_ -ne '' }).Count
  return $count
}

<#
.SYNOPSIS
    Restores the source recipe catalogue (MoiteRecepti) on the local SQL Server instance.

.DESCRIPTION
    Idempotent: when the MoiteRecepti database already exists the restore is skipped, unless -Force is given.
    The data and log files go to the instance's default folders (SERVERPROPERTY InstanceDefaultDataPath /
    InstanceDefaultLogPath) and the database is set READ_ONLY afterwards.
    Uses Windows authentication only (sqlcmd -E). Compatible with Windows PowerShell 5.1.

.PARAMETER BackupPath
    Path of the backup file. Defaults to DataInit\MyRecepies.bak at the repository root.
    The SQL Server service account must be able to read it.

.PARAMETER Server
    SQL Server instance. Defaults to the local default instance (.).

.PARAMETER Force
    Restore again over an existing MoiteRecepti database.

.EXAMPLE
    powershell -File db/restore-source.ps1
    powershell -File db/restore-source.ps1 -BackupPath D:\AppsMy\FridgeFork\DataInit\MyRecepies.bak -Force
#>
[CmdletBinding()]
param(
    [string]$BackupPath = (Join-Path $PSScriptRoot '..\DataInit\MyRecepies.bak'),
    [string]$Server = '.',
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $BackupPath -PathType Leaf)) {
    throw "Backup file not found: $BackupPath"
}
$fullBackupPath = (Resolve-Path -LiteralPath $BackupPath).ProviderPath

# The path is passed to sqlcmd as a scripting variable inside an N'...' literal: refuse quotes outright.
if ($fullBackupPath.Contains("'") -or $fullBackupPath.Contains('"')) {
    throw "The backup path must not contain quote characters: $fullBackupPath"
}

$sqlcmd = Get-Command sqlcmd -ErrorAction SilentlyContinue
if ($null -eq $sqlcmd) {
    throw 'sqlcmd was not found on PATH. Install the SQL Server command-line tools (ODBC 18).'
}

$scriptFile = Join-Path $PSScriptRoot 'restore-source.sql'
$forceValue = 0
if ($Force) { $forceValue = 1 }

Write-Host "Server: $Server"
Write-Host "Backup: $fullBackupPath"

# sqlcmd reads scripting variables from the environment. This avoids the legacy sqlcmd "-v" parser,
# which splits values on the drive colon, and PowerShell 5.1's native-argument quoting.
$env:FF_BACKUP_PATH = $fullBackupPath
$env:FF_FORCE = [string]$forceValue
try {
    & $sqlcmd.Source -S $Server -E -C -b -i $scriptFile
    if ($LASTEXITCODE -ne 0) {
        throw "sqlcmd failed with exit code $LASTEXITCODE"
    }
}
finally {
    Remove-Item Env:\FF_BACKUP_PATH -ErrorAction SilentlyContinue
    Remove-Item Env:\FF_FORCE -ErrorAction SilentlyContinue
}

& $sqlcmd.Source -S $Server -E -C -b -W -h -1 -Q "SET NOCOUNT ON; SELECT N'MoiteRecepti: ' + state_desc + CASE is_read_only WHEN 1 THEN N', READ_ONLY' ELSE N', READ_WRITE' END + N', compat ' + CONVERT(nvarchar(10), compatibility_level) FROM sys.databases WHERE name = N'MoiteRecepti';"
if ($LASTEXITCODE -ne 0) {
    throw "sqlcmd failed with exit code $LASTEXITCODE"
}

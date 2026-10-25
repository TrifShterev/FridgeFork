-- Restores the Bulgarian source catalogue (MoiteRecepti, SQL Server 2017 backup) on the local instance.
-- Run through db/restore-source.ps1, which supplies these sqlcmd variables as environment variables
-- (legacy sqlcmd mis-parses "-v X=D:..." on the drive colon):
--   $(FF_BACKUP_PATH)  absolute path of MyRecepies.bak (validated by the script: no quotes)
--   $(FF_FORCE)        0 = skip when MoiteRecepti exists, 1 = restore again over it
-- Files are moved into the instance's default data and log folders. The database ends READ_ONLY.
-- No dynamic SQL: RESTORE accepts variables for the device and the MOVE targets.
:on error exit
SET NOCOUNT ON;

DECLARE @BackupPath nvarchar(4000) = N'$(FF_BACKUP_PATH)';
DECLARE @Force bit = $(FF_FORCE);
DECLARE @DataPath nvarchar(4000) = CONVERT(nvarchar(4000), SERVERPROPERTY('InstanceDefaultDataPath'));
DECLARE @LogPath nvarchar(4000) = CONVERT(nvarchar(4000), SERVERPROPERTY('InstanceDefaultLogPath'));

IF RIGHT(@DataPath, 1) <> N'\' SET @DataPath += N'\';
IF RIGHT(@LogPath, 1) <> N'\' SET @LogPath += N'\';

DECLARE @Mdf nvarchar(4000) = @DataPath + N'MoiteRecepti.mdf';
DECLARE @Ldf nvarchar(4000) = @LogPath + N'MoiteRecepti_log.ldf';

IF DB_ID(N'MoiteRecepti') IS NOT NULL AND @Force = 0
BEGIN
    PRINT N'MoiteRecepti already exists: skipped. Use -Force to restore it again.';
    RETURN;
END;

IF DB_ID(N'MoiteRecepti') IS NOT NULL
BEGIN
    PRINT N'MoiteRecepti exists and -Force was given: restoring over it.';
    ALTER DATABASE MoiteRecepti SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
END;

PRINT N'Restoring MoiteRecepti from ' + @BackupPath;
PRINT N'  data -> ' + @Mdf;
PRINT N'  log  -> ' + @Ldf;

RESTORE DATABASE MoiteRecepti
    FROM DISK = @BackupPath
    WITH MOVE N'MoiteRecepti' TO @Mdf,
         MOVE N'MoiteRecepti_log' TO @Ldf,
         REPLACE,
         RECOVERY,
         STATS = 25;

ALTER DATABASE MoiteRecepti SET MULTI_USER;
ALTER DATABASE MoiteRecepti SET READ_ONLY WITH ROLLBACK IMMEDIATE;

PRINT N'MoiteRecepti restored and set READ_ONLY.';
GO

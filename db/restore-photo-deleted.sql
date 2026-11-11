/*
  restore-photo-deleted.sql  -  ONE-OFF script

  Purpose
    On 2026-11-07 the catalogue recipes that still had no photo after the FoodiesFeed backfill were soft-deleted in
    bulk (audit action 'recipes.delete', reason 'bulk: no photo after FoodiesFeed backfill'). This script brings them
    back so they can go through the stock-photo search:
      - Recipes: DeletedAt = NULL, DeletedBy = NULL, ImageSearchStatus = 0 (NotSearched), ImageSearchedAt = NULL.
        UpdatedAt is NOT touched, on purpose: system writes do not bump it (see RecipeImageQueue.cs), so the
        admin recipe list, which is sorted by it, is not buried.
      - AuditLogs: one 'recipes.restore' row per restored recipe, same actor / TargetType / TargetId format as the
        delete row, details {"slug","deletedAt","deletedBy","reason"} (the admin restore writes the first three).

    A recipe is a target when DeletedAt IS NOT NULL and its LATEST 'recipes.delete' audit row carries the bulk reason
    above. Recipes deleted by hand (e.g. the Origin = User test recipes), or deleted again by an admin after the bulk
    run, are not targets.

  How to run
    sqlcmd -S . -E -C -I -d FridgeFork -i db/restore-photo-deleted.sql
    (-I is required: the database has filtered indexes.)
    The script ships with @DryRun = 1 (everything is rolled back). Change it to 0 to apply for real.
    Re-running after a real run is a no-op (no targets are left).

  After a real run
    The API must reload the catalogue, because CatalogueIndex is held in memory:
    POST /api/v1/admin/catalogue/reload  (or restart the API).
*/

DECLARE @DryRun bit = 1;   -- 1 = report and ROLL BACK, 0 = COMMIT

SET XACT_ABORT ON;
SET NOCOUNT ON;

DECLARE @Reason nvarchar(200) = N'bulk: restore for stock-photo search';
DECLARE @Marker nvarchar(200) = N'no photo after FoodiesFeed backfill';

BEGIN TRANSACTION;

DECLARE @DeletedBefore int = (SELECT COUNT(*) FROM dbo.Recipes WHERE DeletedAt IS NOT NULL);

-- Target ids: deleted recipes whose latest delete audit row carries the bulk marker. Carries the delete row's
-- actor / ip so the restore rows mirror them.
CREATE TABLE #Targets
(
    RecipeId  uniqueidentifier NOT NULL PRIMARY KEY,
    Slug      varchar(120)     COLLATE DATABASE_DEFAULT NOT NULL,
    DeletedAt datetime2        NOT NULL,
    DeletedBy uniqueidentifier NULL,
    ActorId   uniqueidentifier NULL,
    TargetId  nvarchar(64)     COLLATE DATABASE_DEFAULT NOT NULL,
    Ip        varchar(45)      COLLATE DATABASE_DEFAULT NULL
);

WITH LastDelete AS
(
    SELECT a.ActorId, a.TargetId, a.Ip, a.DetailsJson,
           ROW_NUMBER() OVER (PARTITION BY a.TargetId ORDER BY a.Id DESC) AS rn
    FROM dbo.AuditLogs AS a
    WHERE a.Action = 'recipes.delete' AND a.TargetType = 'Recipe'
)
INSERT INTO #Targets (RecipeId, Slug, DeletedAt, DeletedBy, ActorId, TargetId, Ip)
SELECT r.Id, r.Slug, r.DeletedAt, r.DeletedBy, d.ActorId, d.TargetId, d.Ip
FROM dbo.Recipes AS r
JOIN LastDelete AS d
  ON d.rn = 1
 AND d.TargetId = LOWER(CONVERT(nvarchar(36), r.Id))
WHERE r.DeletedAt IS NOT NULL
  AND d.DetailsJson LIKE N'%' + @Marker + N'%';

DECLARE @Targets int = (SELECT COUNT(*) FROM #Targets);

-- 1. Restore the recipes.
UPDATE r
SET DeletedAt = NULL,
    DeletedBy = NULL,
    ImageSearchStatus = 0,
    ImageSearchedAt = NULL
FROM dbo.Recipes AS r
JOIN #Targets AS t ON t.RecipeId = r.Id
WHERE r.DeletedAt IS NOT NULL;

DECLARE @Restored int = @@ROWCOUNT;

-- 2. One audit row per restored recipe. JSON built with FOR JSON, so every value is escaped.
INSERT INTO dbo.AuditLogs (ActorId, Action, TargetType, TargetId, Ip, At, DetailsJson)
SELECT t.ActorId,
       'recipes.restore',
       'Recipe',
       t.TargetId,
       t.Ip,
       SYSUTCDATETIME(),
       (SELECT t.Slug AS slug,
               CONVERT(varchar(27), t.DeletedAt, 126) + 'Z' AS deletedAt,
               LOWER(CONVERT(varchar(36), t.DeletedBy)) AS deletedBy,
               @Reason AS reason
        FOR JSON PATH, WITHOUT_ARRAY_WRAPPER, INCLUDE_NULL_VALUES)
FROM #Targets AS t;

DECLARE @AuditInserted int = @@ROWCOUNT;

IF @Restored <> @Targets OR @AuditInserted <> @Targets
BEGIN
    THROW 50001, 'restore-photo-deleted: restored / audit counts do not match the target count; aborting.', 1;
END;

DECLARE @DeletedAfter int = (SELECT COUNT(*) FROM dbo.Recipes WHERE DeletedAt IS NOT NULL);

SELECT @DryRun         AS DryRun,
       @DeletedBefore  AS DeletedBefore,
       @Targets        AS Targets,
       @Restored       AS Restored,
       @AuditInserted  AS AuditRowsInserted,
       @DeletedAfter   AS DeletedAfter;

SELECT TOP (3) t.Slug, a.Id, a.ActorId, a.Action, a.TargetType, a.TargetId, a.Ip, a.At, a.DetailsJson
FROM dbo.AuditLogs AS a
JOIN #Targets AS t ON t.TargetId = a.TargetId
WHERE a.Action = 'recipes.restore'
ORDER BY a.Id DESC;

DROP TABLE #Targets;

IF @DryRun = 1
BEGIN
    ROLLBACK TRANSACTION;
    PRINT 'DRY RUN: rolled back, nothing was changed.';
END
ELSE
BEGIN
    COMMIT TRANSACTION;
    PRINT 'COMMITTED. Reload the catalogue: POST /api/v1/admin/catalogue/reload (or restart the API).';
END;

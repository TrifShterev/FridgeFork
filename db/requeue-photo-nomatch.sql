/*
  requeue-photo-nomatch.sql  -  ONE-OFF script

  Purpose
    A Wikimedia Commons photo source is being added. The ~12,160 recipes restored by restore-photo-deleted.sql
    (audit action 'recipes.restore', reason 'bulk: restore for stock-photo search') were already searched on
    FoodiesFeed + Pixabay and many ended up NoMatch (ImageSearchStatus = 2) or Failed (3) with no photo. The worker's
    RetryNoMatchAfter is 30 days, so without this script they would only come back around 2026-12-11.
    This script puts them back in the queue now:
      - Recipes: ImageSearchStatus = 0 (NotSearched), ImageSearchedAt = NULL.
        UpdatedAt and every other column are NOT touched (system writes do not bump it, see RecipeImageQueue.cs).
      - No AuditLogs rows: this is a system re-queue, not an admin action, same as the worker's own writes.

    A recipe is a target when DeletedAt IS NULL AND ImageKey IS NULL AND ImageSearchStatus IN (2,3) AND it has a
    'recipes.restore' audit row whose DetailsJson contains 'restore for stock-photo search'. Only the restored set;
    no other recipe is ever touched.

  How to run
    sqlcmd -S . -E -C -I -d FridgeFork -i db/requeue-photo-nomatch.sql
    (-I is required: the database has filtered indexes.)
    The script ships with @DryRun = 1 (everything is rolled back). Change it to 0 to apply for real.
    Safe to re-run: after a real run the targets are status 0 and no longer match; a re-run updates 0 rows.

  After a real run
    No catalogue reload is needed: recipe cards only change when a photo is stored.
*/

DECLARE @DryRun bit = 1;   -- 1 = report and ROLL BACK, 0 = COMMIT

SET XACT_ABORT ON;
SET NOCOUNT ON;

DECLARE @Marker nvarchar(200) = N'restore for stock-photo search';

BEGIN TRANSACTION;

-- Restored set: recipes with a 'recipes.restore' audit row carrying the bulk marker (any status).
CREATE TABLE #Restored
(
    RecipeId uniqueidentifier NOT NULL PRIMARY KEY
);

INSERT INTO #Restored (RecipeId)
SELECT r.Id
FROM dbo.Recipes AS r
WHERE EXISTS
(
    SELECT 1
    FROM dbo.AuditLogs AS a
    WHERE a.Action = 'recipes.restore'
      AND a.TargetType = 'Recipe'
      AND a.TargetId = LOWER(CONVERT(nvarchar(36), r.Id))
      AND a.DetailsJson LIKE N'%' + @Marker + N'%'
);

DECLARE @RestoredSet int = (SELECT COUNT(*) FROM #Restored);

-- Targets: restored, live, no photo, searched without success.
CREATE TABLE #Targets
(
    RecipeId uniqueidentifier NOT NULL PRIMARY KEY,
    Status   int              NOT NULL
);

INSERT INTO #Targets (RecipeId, Status)
SELECT r.Id, r.ImageSearchStatus
FROM dbo.Recipes AS r
JOIN #Restored AS s ON s.RecipeId = r.Id
WHERE r.DeletedAt IS NULL
  AND r.ImageKey IS NULL
  AND r.ImageSearchStatus IN (2, 3);

DECLARE @Targets int = (SELECT COUNT(*) FROM #Targets);

SELECT @DryRun AS DryRun, @RestoredSet AS RestoredSet, @Targets AS Targets;

SELECT 'targets before' AS Report, Status AS ImageSearchStatus, COUNT(*) AS Recipes
FROM #Targets
GROUP BY Status
ORDER BY Status;

-- Re-queue.
UPDATE r
SET ImageSearchStatus = 0,
    ImageSearchedAt = NULL
FROM dbo.Recipes AS r
JOIN #Targets AS t ON t.RecipeId = r.Id
WHERE r.DeletedAt IS NULL
  AND r.ImageKey IS NULL
  AND r.ImageSearchStatus IN (2, 3);

DECLARE @Updated int = @@ROWCOUNT;

IF @Updated <> @Targets
BEGIN
    THROW 50001, 'requeue-photo-nomatch: updated count does not match the target count; aborting.', 1;
END;

SELECT @Updated AS RowsUpdated;

SELECT 'restored set after' AS Report, r.ImageSearchStatus, COUNT(*) AS Recipes
FROM dbo.Recipes AS r
JOIN #Restored AS s ON s.RecipeId = r.Id
GROUP BY r.ImageSearchStatus
ORDER BY r.ImageSearchStatus;

DROP TABLE #Targets;
DROP TABLE #Restored;

IF @DryRun = 1
BEGIN
    ROLLBACK TRANSACTION;
    PRINT 'DRY RUN: rolled back, nothing was changed.';
END
ELSE
BEGIN
    COMMIT TRANSACTION;
    PRINT 'COMMITTED. No catalogue reload needed.';
END;

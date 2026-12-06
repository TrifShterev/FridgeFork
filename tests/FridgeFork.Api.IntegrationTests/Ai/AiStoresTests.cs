using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Application.Admin.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Routing;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Ai;

/// <summary>The AI configuration, usage, test-run and retention stores against SQL Server, called directly with the runtime login.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class AiStoresTests(SqlServerFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private DbContextOptions<FridgeForkDbContext> _options = null!;

    public async ValueTask InitializeAsync()
    {
        await database.ResetAsync(Token);
        var builder = new DbContextOptionsBuilder<FridgeForkDbContext>();
        builder.UseFridgeForkSqlServer(database.ApiConnectionString, enableRetryOnFailure: false);
        _options = builder.Options;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private FridgeForkDbContext Ctx() => new(_options);

    private static AiConfigSnapshot Seed() => AiConfigSeeder.Build(new OpenRouterOptions(), Now);

    private async Task<long?> VersionAsync()
    {
        await using var db = Ctx();
        return await new AiConfigStore(db, TimeProvider.System).GetConfigVersionAsync(Token);
    }

    private async Task<AiConfigSnapshot> SeededAsync()
    {
        await using var db = Ctx();
        (await new AiConfigStore(db, TimeProvider.System).SeedIfEmptyAsync(Seed(), Token)).ShouldBeTrue();
        return (await new AiConfigStore(Ctx(), TimeProvider.System).LoadAsync(Token))!;
    }

    private static AiModelCreate NewModel(string slug) =>
        new("openrouter", slug, slug, true, 1000, ["text"], ["temperature"], 1m, 2m, null, null, false, true, false);

    // ---------------------------------------------------------------- seeding

    [Fact]
    public async Task Load_BeforeSeeding_IsNull_AndTheVersionIsNull()
    {
        await using var db = Ctx();
        var store = new AiConfigStore(db, TimeProvider.System);

        (await store.LoadAsync(Token)).ShouldBeNull();
        (await store.GetConfigVersionAsync(Token)).ShouldBeNull();
    }

    [Fact]
    public async Task SeedIfEmpty_Seeds_Once_WithOneAuditRow_AndVersionOne()
    {
        var snapshot = await SeededAsync();
        await using var db = Ctx();

        (await new AiConfigStore(db, TimeProvider.System).SeedIfEmptyAsync(Seed(), Token)).ShouldBeFalse();

        snapshot.ConfigVersion.ShouldBe(1);
        snapshot.Models.Count.ShouldBe(Seed().Models.Count);
        snapshot.Routes.Count.ShouldBe(Seed().Routes.Count);
        await using var read = Ctx();
        (await read.AuditLogs.CountAsync(a => a.Action == "ai.config.seeded", Token)).ShouldBe(1);
        (await read.AiSettings.CountAsync(Token)).ShouldBe(1);
    }

    [Fact]
    public async Task SeedIfEmpty_IsRaceSafe_ExactlyOneWins_NoDuplicates()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(async _ =>
        {
            await using var db = Ctx();
            return await new AiConfigStore(db, TimeProvider.System).SeedIfEmptyAsync(Seed(), Token);
        }));

        results.Count(r => r).ShouldBe(1);
        await using var read = Ctx();
        (await read.AiSettings.CountAsync(Token)).ShouldBe(1);
        (await read.AiModels.CountAsync(Token)).ShouldBe(Seed().Models.Count);
        (await read.AiFeatureRoutes.CountAsync(Token)).ShouldBe(Seed().Routes.Count);
        (await read.AuditLogs.CountAsync(a => a.Action == "ai.config.seeded", Token)).ShouldBe(1);
    }

    // ---------------------------------------------------------------- versioning

    [Fact]
    public async Task EveryWrite_BumpsTheConfigVersion_ByExactlyOne()
    {
        var snapshot = await SeededAsync();
        var version = snapshot.ConfigVersion;

        AiModelConfig added;
        await using (var db = Ctx())
        {
            var r = await new AiConfigStore(db, TimeProvider.System).AddModelAsync(NewModel("vendor/one"), null, Token);
            r.IsOk.ShouldBeTrue();
            added = r.Value!;
        }

        (await VersionAsync()).ShouldBe(version + 1);

        await using (var db = Ctx())
        {
            (await new AiConfigStore(db, TimeProvider.System).UpdateModelAsync(added.Id, new AiModelUpdate(DisplayName: "One"), null, null, Token)).IsOk.ShouldBeTrue();
        }

        (await VersionAsync()).ShouldBe(version + 2);

        await using (var db = Ctx())
        {
            var s = snapshot.Settings with { RequestsPerMinute = snapshot.Settings.RequestsPerMinute + 1 };
            (await new AiConfigStore(db, TimeProvider.System).UpdateSettingsAsync(new AiSettingsUpdate(s, null), null, Token)).IsOk.ShouldBeTrue();
        }

        (await VersionAsync()).ShouldBe(version + 3);

        var route = snapshot.Routes.First();
        await using (var db = Ctx())
        {
            var u = ToUpdate(route, route.PrimaryModelId, route.FallbackModelId);
            (await new AiConfigStore(db, TimeProvider.System).UpdateRouteAsync(route.FeatureKey, u, route.RowVersion, null, Token)).IsOk.ShouldBeTrue();
        }

        (await VersionAsync()).ShouldBe(version + 4);

        await using (var db = Ctx())
        {
            (await new AiConfigStore(db, TimeProvider.System).RemoveModelAsync(added.Id, null, Token)).IsOk.ShouldBeTrue();
        }

        (await VersionAsync()).ShouldBe(version + 5);
    }

    [Fact]
    public async Task AFailedWrite_DoesNotBumpTheVersion()
    {
        var snapshot = await SeededAsync();
        await using var db = Ctx();
        var store = new AiConfigStore(db, TimeProvider.System);
        var inUse = snapshot.Routes.First().PrimaryModelId;

        (await store.RemoveModelAsync(inUse, null, Token)).Status.ShouldBe(AiStoreStatus.InUse);
        (await store.RemoveModelAsync(Guid.NewGuid(), null, Token)).Status.ShouldBe(AiStoreStatus.NotFound);

        (await VersionAsync()).ShouldBe(snapshot.ConfigVersion);
    }

    private static AiRouteUpdate ToUpdate(AiFeatureRouteConfig r, Guid primary, Guid? fallback) =>
        new(r.Enabled, primary, fallback, r.AttemptTimeout, r.TotalTimeout, r.MaxRetries, r.TransientRetries, r.Temperature,
            r.MaxOutputTokens, r.StructuredOutputs, r.ImageFirst, r.DataCollectionDeny, null);

    // ---------------------------------------------------------------- Existing, conflicts

    [Fact]
    public async Task Existing_FlipsOnlyWhenAModelChanges()
    {
        var snapshot = await SeededAsync();
        var route = snapshot.Routes.First(r => r.Existing && r.FallbackModelId is not null);

        AiFeatureRouteConfig afterParams;
        await using (var db = Ctx())
        {
            var u = ToUpdate(route, route.PrimaryModelId, route.FallbackModelId) with { Temperature = 0.5 };
            afterParams = (await new AiConfigStore(db, TimeProvider.System).UpdateRouteAsync(route.FeatureKey, u, route.RowVersion, null, Token)).Value!;
        }

        afterParams.Existing.ShouldBeTrue();

        AiModelConfig other;
        await using (var db = Ctx())
        {
            other = (await new AiConfigStore(db, TimeProvider.System).AddModelAsync(NewModel("vendor/other"), null, Token)).Value!;
        }

        await using (var db = Ctx())
        {
            var u = ToUpdate(afterParams, other.Id, afterParams.FallbackModelId);
            var changed = (await new AiConfigStore(db, TimeProvider.System).UpdateRouteAsync(route.FeatureKey, u, afterParams.RowVersion, null, Token)).Value!;
            changed.Existing.ShouldBeFalse();
            changed.PrimaryModelId.ShouldBe(other.Id);
        }
    }

    [Fact]
    public async Task UpdateRoute_WithAStaleRowVersion_IsAConflict_AndUnknownFeatureIsNotFound()
    {
        var snapshot = await SeededAsync();
        var route = snapshot.Routes.First();
        var u = ToUpdate(route, route.PrimaryModelId, route.FallbackModelId);
        await using (var db = Ctx())
        {
            (await new AiConfigStore(db, TimeProvider.System).UpdateRouteAsync(route.FeatureKey, u, route.RowVersion, null, Token)).IsOk.ShouldBeTrue();
        }

        await using var db2 = Ctx();
        var store = new AiConfigStore(db2, TimeProvider.System);
        (await store.UpdateRouteAsync(route.FeatureKey, u, route.RowVersion, null, Token)).Status.ShouldBe(AiStoreStatus.Conflict);
        (await store.UpdateRouteAsync("no-such-feature", u, route.RowVersion, null, Token)).Status.ShouldBe(AiStoreStatus.NotFound);
    }

    [Fact]
    public async Task Models_DuplicateSlug_InUseDisable_AndStaleVersion()
    {
        var snapshot = await SeededAsync();
        await using var db = Ctx();
        var store = new AiConfigStore(db, TimeProvider.System);
        var seededSlug = snapshot.Models.First().Slug;

        (await store.AddModelAsync(NewModel(seededSlug), null, Token)).Status.ShouldBe(AiStoreStatus.Duplicate);
        var used = snapshot.Routes.First().PrimaryModelId;
        (await store.UpdateModelAsync(used, new AiModelUpdate(Enabled: false), null, null, Token)).Status.ShouldBe(AiStoreStatus.InUse);

        var added = (await store.AddModelAsync(NewModel("vendor/x"), null, Token)).Value!;
        var updated = (await store.UpdateModelAsync(added.Id, new AiModelUpdate(DisplayName: "X2"), added.RowVersion, null, Token)).Value!;
        updated.DisplayName.ShouldBe("X2");
        (await store.UpdateModelAsync(added.Id, new AiModelUpdate(DisplayName: "X3"), added.RowVersion, null, Token)).Status.ShouldBe(AiStoreStatus.Conflict);
        (await store.UpdateModelAsync(Guid.NewGuid(), new AiModelUpdate(DisplayName: "X"), null, null, Token)).Status.ShouldBe(AiStoreStatus.NotFound);
    }

    [Fact]
    public async Task AuditEntry_IsWrittenInTheSameTransaction_AsTheWrite()
    {
        await SeededAsync();
        await using var db = Ctx();
        var audit = new AiAuditEntry(null, "ai.model.add", "AiModel", "x", "1.2.3.4", "{\"slug\":\"vendor/a\"}");

        (await new AiConfigStore(db, TimeProvider.System).AddModelAsync(NewModel("vendor/a"), audit, Token)).IsOk.ShouldBeTrue();

        await using var read = Ctx();
        (await read.AuditLogs.CountAsync(a => a.Action == "ai.model.add", Token)).ShouldBe(1);
    }

    // ---------------------------------------------------------------- usage

    private async Task AddLogsAsync(params AiCallLog[] logs)
    {
        await using var db = Ctx();
        db.AiCallLogs.AddRange(logs);
        await db.SaveChangesAsync(Token);
    }

    private static AiCallLog Log(DateTimeOffset at, string feature = "recipe-translation", string model = "m/a",
        AiCallOutcome outcome = AiCallOutcome.Success, AiCallTier tier = AiCallTier.Primary, decimal cost = 0.01m, int latency = 100, int items = 1) =>
        new()
        {
            CreatedAt = at,
            FeatureKey = feature,
            Mode = AiExecutionMode.Sync,
            Tier = tier,
            RequestedModel = model,
            Outcome = outcome,
            PromptTokens = 10,
            CompletionTokens = 5,
            CostUsd = cost,
            LatencyMs = latency,
            ItemCount = items,
            Source = AiCallSource.Api,
        };

    [Fact]
    public async Task Recorder_WritesARow_AndABatchCompletionRow()
    {
        var recorder = new AiUsageRecorder(_options);

        await recorder.RecordAsync(new AiCallRecord(Now, "vision", AiExecutionMode.Sync, AiCallTier.Primary, "m/a", "m/a-served",
            AiCallOutcome.Success, 200, 11, 22, 3, 4, 0.5m, true, 321, null, 1, AiCallSource.Api), Token);
        await recorder.RecordBatchCompletionAsync(new AiBatchCompletionRecord(Now, "recipe-translation-batch", "m/b", "b1", 10, 10,
            1, 2, 3, 4, 1m, false, AiCallSource.Importer), Token);

        await using var db = Ctx();
        var rows = await db.AiCallLogs.AsNoTracking().OrderBy(l => l.FeatureKey).ToListAsync(Token);
        rows.Count.ShouldBe(2);
        rows.Single(r => r.FeatureKey == "vision").CostEstimated.ShouldBeTrue();
        var batch = rows.Single(r => r.BatchId == "b1");
        batch.Mode.ShouldBe(AiExecutionMode.Batch);
        batch.Outcome.ShouldBe(AiCallOutcome.HttpError);
        batch.ItemCount.ShouldBe(10);
    }

    [Fact]
    public async Task Usage_GroupsByDayFeatureAndModel_WithTotalsErrorsFallbacksAndPercentiles()
    {
        var d1 = new DateTimeOffset(2026, 12, 1, 23, 59, 0, TimeSpan.Zero);
        var d2 = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
        await AddLogsAsync(
            Log(d1, "a", "m/a", latency: 100, cost: 0.1m),
            Log(d1, "a", "m/a", outcome: AiCallOutcome.HttpError, latency: 200, cost: 0.2m),
            Log(d2, "b", "m/b", tier: AiCallTier.Fallback, latency: 300, items: 5),
            Log(d2, "b", "m/b", outcome: AiCallOutcome.Timeout, latency: 400, tier: AiCallTier.Test));
        var from = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var to = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
        await using var db = Ctx();
        var reader = new AiUsageReader(db);

        var byDay = await reader.GetUsageAsync(new AiUsageQuery(from, to, null, null, AiUsageGroupBy.Day), Token);
        var byFeature = await reader.GetUsageAsync(new AiUsageQuery(from, to, null, null, AiUsageGroupBy.Feature), Token);
        var byModel = await reader.GetUsageAsync(new AiUsageQuery(from, to, null, null, AiUsageGroupBy.Model), Token);

        byDay.Rows.Select(g => g.Key).ShouldBe(["2026-12-01", "2026-12-02"]);
        byDay.Rows[0].Calls.ShouldBe(2);
        byDay.Rows[0].Errors.ShouldBe(1);
        byFeature.Rows.Select(g => g.Key).ShouldBe(["a", "b"]);
        byFeature.Rows[1].Items.ShouldBe(6);
        byFeature.Rows[1].Fallbacks.ShouldBe(1);
        byModel.Rows.Select(g => g.Key).ShouldBe(["m/a", "m/b"]);
        byDay.Totals.Calls.ShouldBe(4);
        byDay.Totals.Errors.ShouldBe(2);
        byDay.Totals.ErrorsByOutcome[AiCallOutcome.HttpError].ShouldBe(1);
        byDay.Totals.ErrorsByOutcome[AiCallOutcome.Timeout].ShouldBe(1);
        byDay.Totals.CostUsd.ShouldBe(0.1m + 0.2m + 0.01m + 0.01m);
        byDay.Totals.P50LatencyMs.ShouldBe(200);
        byDay.Totals.P95LatencyMs.ShouldBe(400);
    }

    [Fact]
    public async Task Usage_FromIsInclusive_ToIsExclusive_AndFiltersApply()
    {
        var from = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var to = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
        await AddLogsAsync(Log(from.AddTicks(-1)), Log(from), Log(to.AddTicks(-1), "other", "m/z"), Log(to));
        await using var db = Ctx();
        var reader = new AiUsageReader(db);

        (await reader.GetUsageAsync(new AiUsageQuery(from, to, null, null, AiUsageGroupBy.Day), Token)).Totals.Calls.ShouldBe(2);
        (await reader.GetUsageAsync(new AiUsageQuery(from, to, "other", null, AiUsageGroupBy.Day), Token)).Totals.Calls.ShouldBe(1);
        (await reader.GetUsageAsync(new AiUsageQuery(from, to, null, "m/z", AiUsageGroupBy.Day), Token)).Totals.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task Usage_RangeIsCappedTo400Days()
    {
        var to = new DateTimeOffset(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
        await AddLogsAsync(Log(to.AddDays(-399)), Log(to.AddDays(-401)));
        await using var db = Ctx();

        var report = await new AiUsageReader(db).GetUsageAsync(new AiUsageQuery(to.AddDays(-1000), to, null, null, AiUsageGroupBy.Day), Token);

        report.Totals.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task MonthToDate_CoversOnlyTheCurrentUtcMonth()
    {
        await AddLogsAsync(Log(new DateTimeOffset(2026, 11, 30, 23, 0, 0, TimeSpan.Zero)), Log(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero)), Log(Now.AddHours(-1)));
        await using var db = Ctx();

        var row = await new AiUsageReader(db).GetMonthToDateAsync(Now, Token);

        row.Calls.ShouldBe(2);
        row.Key.ShouldBe("2026-12");
    }

    [Fact]
    public async Task Errors_AreNewestFirst_ExcludeSuccess_AndHonourTakeAndFilters()
    {
        var t = new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);
        await AddLogsAsync(
            Log(t.AddHours(1), outcome: AiCallOutcome.HttpError),
            Log(t.AddHours(2), outcome: AiCallOutcome.Success),
            Log(t.AddHours(3), "other", "m/z", AiCallOutcome.Timeout),
            Log(t.AddHours(4), outcome: AiCallOutcome.SchemaInvalid));
        await using var db = Ctx();
        var reader = new AiUsageReader(db);

        var all = await reader.GetErrorsAsync(t, t.AddDays(1), null, null, 50, Token);
        var two = await reader.GetErrorsAsync(t, t.AddDays(1), null, null, 2, Token);
        var filtered = await reader.GetErrorsAsync(t, t.AddDays(1), "other", null, 50, Token);

        all.Select(e => e.Outcome).ShouldBe([AiCallOutcome.SchemaInvalid, AiCallOutcome.Timeout, AiCallOutcome.HttpError]);
        two.Count.ShouldBe(2);
        filtered.Single().FeatureKey.ShouldBe("other");
    }

    // ---------------------------------------------------------------- test runs

    [Fact]
    public async Task TestStore_LatestPassing_RespectsModelFeatureSinceAndPassed()
    {
        var snapshot = await SeededAsync();
        var model = snapshot.Models.First().Id;
        await using var db = Ctx();
        var store = new AiModelTestStore(db);
        AiModelTestRun Run(string feature, bool passed, DateTimeOffset at) => new()
        {
            ModelId = model,
            FeatureKey = feature,
            Passed = passed,
            CreatedAt = at,
        };

        await store.AddAsync(Run("vision", true, Now.AddDays(-10)), Token);
        await store.AddAsync(Run("vision", false, Now.AddDays(-1)), Token);
        await store.AddAsync(Run("vision", true, Now.AddDays(-2)), Token);

        (await store.GetLatestPassingAsync(model, "vision", Now.AddDays(-7), Token))!.CreatedAt.ShouldBe(Now.AddDays(-2));
        (await store.GetLatestPassingAsync(model, "vision", Now.AddHours(-1), Token)).ShouldBeNull();
        (await store.GetLatestPassingAsync(model, "other", Now.AddDays(-30), Token)).ShouldBeNull();
        (await store.ListForModelAsync(model, 2, Token)).Select(r => r.Passed).ShouldBe([false, true]);
    }

    // ---------------------------------------------------------------- retention

    [Fact]
    public async Task Retention_DeletesOnlyOlderRows_OldestFirst_AtMostMaxRows()
    {
        var cutoff = Now.AddDays(-400);
        await AddLogsAsync(
            Log(cutoff.AddDays(-3)), Log(cutoff.AddDays(-2)), Log(cutoff.AddDays(-1)),
            Log(cutoff), Log(cutoff.AddDays(1)));
        await using (var db = Ctx())
        {
            (await new AiCallLogRetention(db).DeleteOlderThanAsync(cutoff, 2, Token)).ShouldBe(2);
            (await new AiCallLogRetention(db).DeleteOlderThanAsync(cutoff, 0, Token)).ShouldBe(0);
        }

        await using (var read = Ctx())
        {
            var left = await read.AiCallLogs.AsNoTracking().OrderBy(l => l.CreatedAt).Select(l => l.CreatedAt).ToListAsync(Token);
            left.Count.ShouldBe(3);
            left[0].ShouldBe(cutoff.AddDays(-1));
        }

        await using var db3 = Ctx();
        (await new AiCallLogRetention(db3).DeleteOlderThanAsync(cutoff, 100, Token)).ShouldBe(1);
    }

    [Fact]
    public async Task PurgeHandler_LoopsUntilABatchIsShort_AndDeletesOnly400DayOldRows()
    {
        var cutoff = Now.AddDays(-400);
        await AddLogsAsync(Log(cutoff.AddDays(-5)), Log(cutoff.AddDays(-1)), Log(cutoff.AddDays(1)), Log(Now));
        await using var db = Ctx();
        var handler = new PurgeAiCallLogsHandler(new FixedTime(Now), new AiCallLogRetention(db));

        (await handler.HandleAsync(Token)).ShouldBe(2);
        (await handler.HandleAsync(Token)).ShouldBe(0);

        await using var read = Ctx();
        (await read.AiCallLogs.CountAsync(Token)).ShouldBe(2);
    }

    [Fact]
    public async Task PurgeHandler_WithoutARetentionStore_IsSkipped() =>
        (await new PurgeAiCallLogsHandler(new FixedTime(Now)).HandleAsync(Token)).ShouldBeNull();

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

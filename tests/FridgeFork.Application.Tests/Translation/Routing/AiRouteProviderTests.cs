using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Routing;

namespace FridgeFork.Application.Tests.Translation.Routing;

/// <summary>The router (<see cref="AiRouteProvider"/>) over a stub store and a hand-moved clock.</summary>
public sealed class AiRouteProviderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static StubAiConfigStore SeededStore(OpenRouterOptions? options = null) => new() { Snapshot = AiConfigSeeder.Build(options ?? new OpenRouterOptions(), Now) };

    private static AiConfigSnapshot WithPrimary(AiConfigSnapshot snapshot, string featureKey, string slug)
    {
        var model = snapshot.Models.FirstOrDefault(m => m.Slug == slug)
            ?? snapshot.Models[0] with { Id = Guid.NewGuid(), Slug = slug, DisplayName = slug };
        var models = snapshot.Models.Any(m => m.Id == model.Id) ? snapshot.Models : [.. snapshot.Models, model];
        var routes = snapshot.Routes.Select(r => r.FeatureKey == featureKey ? r with { PrimaryModelId = model.Id } : r).ToArray();
        return snapshot with { Models = models, Routes = routes };
    }

    [Fact]
    public void Constructing_TheRouter_TouchesNoStore()
    {
        var store = SeededStore();

        using var harness = new AiRoutingHarness(store: store);

        store.LoadCalls.ShouldBe(0);
        store.VersionCalls.ShouldBe(0);
        store.SeedCalls.ShouldBe(0);
    }

    [Fact]
    public async Task SeedIfEmpty_SeedsOnce_FromTheEffectiveOptions()
    {
        var store = new StubAiConfigStore();
        using var harness = new AiRoutingHarness(new OpenRouterOptions { VisionModel = "vendor/vision-x" }, store: store, seedIfEmpty: true);

        var first = await harness.Provider.GetRouteAsync(AiTask.DetectFridgeProducts, Token);
        harness.Clock.Advance(TimeSpan.FromMinutes(5));
        var second = await harness.Provider.GetRouteAsync(AiTask.DetectFridgeProducts, Token);

        store.SeedCalls.ShouldBe(1);
        store.Snapshot!.ConfigVersion.ShouldBe(1);
        first.Primary.Slug.ShouldBe("vendor/vision-x");
        second.Primary.Slug.ShouldBe("vendor/vision-x");
    }

    [Fact]
    public async Task WithoutSeedIfEmpty_AnEmptyStoreIsNeverWritten_AndTheOptionsAreUsedInMemory()
    {
        var store = new StubAiConfigStore();
        using var harness = new AiRoutingHarness(new OpenRouterOptions { InstantModel = "vendor/instant-x" }, store: store, seedIfEmpty: false);

        var route = await harness.Provider.GetRouteAsync(AiTask.TranslateRecipes, Token);

        store.SeedCalls.ShouldBe(0);
        store.Snapshot.ShouldBeNull();
        route.Primary.Slug.ShouldBe("vendor/instant-x");
        harness.Logger.Count("does not seed it").ShouldBe(1);
    }

    [Fact]
    public async Task WithNoStoreRegistered_TheOptionsAreUsed_AndOneWarningIsLogged()
    {
        using var harness = new AiRoutingHarness(new OpenRouterOptions { ClassificationModel = "vendor/classify-x" });

        var route = await harness.Provider.GetRouteAsync(AiTask.ClassifyRecipes, Token);
        await harness.Provider.GetRouteAsync(AiTask.ClassifyRecipes, Token);

        route.Primary.Slug.ShouldBe("vendor/classify-x");
        harness.Logger.Count("No AI configuration store is registered").ShouldBe(1);
    }

    [Fact]
    public async Task WithinTheCheckInterval_NoVersionQueryIsMade()
    {
        var store = SeededStore();
        using var harness = new AiRoutingHarness(store: store);

        await harness.Provider.GetRouteAsync(AiTask.ClassifyRecipes, Token);
        store.LoadCalls.ShouldBe(1);
        for (var i = 0; i < 5; i++)
        {
            harness.Clock.Advance(TimeSpan.FromSeconds(5));
            await harness.Provider.GetRouteAsync(AiTask.ClassifyRecipes, Token);
        }

        store.VersionCalls.ShouldBe(0);
        store.LoadCalls.ShouldBe(1);
    }

    [Fact]
    public async Task AfterTheInterval_OneVersionQuery_AndAReloadOnlyWhenTheVersionChanged()
    {
        var store = SeededStore();
        using var harness = new AiRoutingHarness(store: store);
        await harness.Provider.GetRouteAsync(AiTask.ClassifyRecipes, Token);

        harness.Clock.Advance(TimeSpan.FromSeconds(31));
        await harness.Provider.GetRouteAsync(AiTask.ClassifyRecipes, Token);
        store.VersionCalls.ShouldBe(1);
        store.LoadCalls.ShouldBe(1);

        store.Bump(snapshot => WithPrimary(snapshot, AiFeatureKeys.ClassifyRecipes, "vendor/changed"));
        harness.Clock.Advance(TimeSpan.FromSeconds(31));
        var route = await harness.Provider.GetRouteAsync(AiTask.ClassifyRecipes, Token);

        store.VersionCalls.ShouldBe(2);
        store.LoadCalls.ShouldBe(2);
        route.Primary.Slug.ShouldBe("vendor/changed");
    }

    [Fact]
    public async Task Invalidate_ForcesAReload_WithoutWaitingForTheInterval()
    {
        var store = SeededStore();
        using var harness = new AiRoutingHarness(store: store);
        await harness.Provider.GetRouteAsync(AiTask.ClassifyRecipes, Token);

        store.Bump(snapshot => WithPrimary(snapshot, AiFeatureKeys.ClassifyRecipes, "vendor/changed"));
        harness.Provider.Invalidate();
        var route = await harness.Provider.GetRouteAsync(AiTask.ClassifyRecipes, Token);

        route.Primary.Slug.ShouldBe("vendor/changed");
        store.LoadCalls.ShouldBe(2);
    }

    [Fact]
    public async Task WhenTheStoreFails_TheLastGoodSnapshotStaysInUse()
    {
        var store = SeededStore();
        using var harness = new AiRoutingHarness(store: store);
        var good = await harness.Provider.GetRouteAsync(AiTask.ClassifyRecipes, Token);

        store.Throw = true;
        harness.Clock.Advance(TimeSpan.FromSeconds(31));
        var during = await harness.Provider.GetRouteAsync(AiTask.ClassifyRecipes, Token);

        during.Primary.Slug.ShouldBe(good.Primary.Slug);
        harness.Logger.Count("keeping the last good snapshot").ShouldBeGreaterThan(0);

        store.Throw = false;
        store.Bump(snapshot => WithPrimary(snapshot, AiFeatureKeys.ClassifyRecipes, "vendor/recovered"));
        harness.Clock.Advance(TimeSpan.FromSeconds(31));
        (await harness.Provider.GetRouteAsync(AiTask.ClassifyRecipes, Token)).Primary.Slug.ShouldBe("vendor/recovered");
    }

    [Fact]
    public async Task WithNoSnapshotAtAll_AFailingStoreFallsBackToTheOptions()
    {
        var store = SeededStore();
        store.Throw = true;
        using var harness = new AiRoutingHarness(new OpenRouterOptions { ClassificationModel = "vendor/from-options" }, store: store);

        var route = await harness.Provider.GetRouteAsync(AiTask.ClassifyRecipes, Token);

        route.Primary.Slug.ShouldBe("vendor/from-options");
    }

    [Fact]
    public async Task AFeatureMissingFromTheStoredRoutes_ResolvesFromTheOptions()
    {
        var store = SeededStore();
        store.Snapshot = store.Snapshot! with { Routes = store.Snapshot.Routes.Where(r => r.FeatureKey != AiFeatureKeys.DetectFridgeProducts).ToArray() };
        using var harness = new AiRoutingHarness(new OpenRouterOptions(), store: store);

        var route = await harness.Provider.GetRouteAsync(AiFeatureKeys.DetectFridgeProducts, Token);

        route.Primary.Slug.ShouldBe("google/gemini-3.5-flash-lite");
        route.NeedsImage.ShouldBeTrue();
    }

    [Fact]
    public async Task TheDriftWarning_IsLoggedOnce()
    {
        // Managed configuration says one thing, the options another.
        var store = SeededStore(new OpenRouterOptions { InstantModel = "vendor/managed" });
        using var harness = new AiRoutingHarness(new OpenRouterOptions { InstantModel = "vendor/configured" }, store: store);

        await harness.Provider.GetRouteAsync(AiTask.TranslateRecipes, Token);
        harness.Provider.Invalidate();
        await harness.Provider.GetRouteAsync(AiTask.TranslateRecipes, Token);
        harness.Provider.Invalidate();
        await harness.Provider.GetRouteAsync(AiTask.TranslateRecipes, Token);

        harness.Logger.Count("differ from the managed AI configuration").ShouldBe(1);
        (await harness.Provider.GetRouteAsync(AiTask.TranslateRecipes, Token)).Primary.Slug.ShouldBe("vendor/managed");
    }

    [Fact]
    public async Task TheKillSwitch_FromTheSettings_MakesEveryRouteUnavailable()
    {
        var store = SeededStore();
        store.Snapshot = store.Snapshot! with { Settings = store.Snapshot.Settings with { AiEnabled = false } };
        using var harness = new AiRoutingHarness(store: store);

        var route = await harness.Provider.GetRouteAsync(AiTask.ClassifyRecipes, Token);

        route.AiEnabled.ShouldBeFalse();
        route.Enabled.ShouldBeTrue();
        route.IsAvailable.ShouldBeFalse();
        (await harness.Provider.GetSettingsAsync(Token)).AiEnabled.ShouldBeFalse();
    }

    [Fact]
    public async Task GetBatchRoute_RejectsASyncFeature_AndUnknownKeysThrow()
    {
        using var harness = new AiRoutingHarness();

        (await harness.Provider.GetBatchRouteAsync(AiFeatureKeys.BulkTranslate, Token)).Mode.ShouldBe(AiExecutionMode.Batch);
        await Should.ThrowAsync<ArgumentException>(async () => await harness.Provider.GetBatchRouteAsync(AiFeatureKeys.TranslateRecipes, Token));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(async () => await harness.Provider.GetRouteAsync("no-such-feature", Token));
    }
}

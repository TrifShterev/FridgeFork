using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Application.Tests.Translation.Routing;
using FridgeFork.Domain.Ai;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Routing;

namespace FridgeFork.Application.Tests.Allergens;

/// <summary>The <c>draft-product-allergens</c> feature in the AI router: catalog, seed, top-up of an already-seeded database.</summary>
public sealed class AllergenRoutingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Catalog_HasTheFeature_AsSync_WithTheTask()
    {
        var feature = AiFeatureCatalog.Find(AiFeatureKeys.DraftProductAllergens).ShouldNotBeNull();

        feature.Key.ShouldBe("draft-product-allergens");
        feature.Mode.ShouldBe(AiExecutionMode.Sync);
        feature.Task.ShouldBe(AiTask.DraftProductAllergens);
        feature.CanBeEnabled.ShouldBeTrue();
        AiFeatureCatalog.ForTask(AiTask.DraftProductAllergens).Key.ShouldBe(feature.Key);
    }

    [Fact]
    public void BatchFeatureForTask_IsBulkShopHints() =>
        AiFeatureCatalog.BatchFeatureForTask(AiTask.DraftProductAllergens).ShouldBe(AiFeatureKeys.BulkShopHints);

    [Fact]
    public void CatalogAndKeys_AreInParity()
    {
        AiFeatureCatalog.All.Select(f => f.Key).OrderBy(k => k, StringComparer.Ordinal)
            .ShouldBe(AiFeatureKeys.All.OrderBy(k => k, StringComparer.Ordinal));
    }

    [Fact]
    public void Seed_ContainsTheRoute_ClassificationModel_WithTheFallback()
    {
        var options = new OpenRouterOptions();
        var snapshot = AiConfigSeeder.Build(options, Now);
        var route = snapshot.Routes.Single(r => r.FeatureKey == AiFeatureKeys.DraftProductAllergens);
        var slugs = snapshot.Models.ToDictionary(m => m.Id, m => m.Slug);

        slugs[route.PrimaryModelId].ShouldBe(options.ModelFor(AiTask.DraftProductAllergens));
        route.FallbackModelId.ShouldNotBeNull();
        slugs[route.FallbackModelId!.Value].ShouldBe(options.FallbackFor(AiTask.DraftProductAllergens));
    }

    private static Application.Translation.Ai.Routing.AiConfigSnapshot SnapshotWithout(string featureKey)
    {
        var full = AiConfigSeeder.Build(new OpenRouterOptions(), Now);
        return full with { Routes = [.. full.Routes.Where(r => r.FeatureKey != featureKey)] };
    }

    [Fact]
    public void MissingRoutes_ReturnsOnlyTheMissingFeature_BuiltFromExistingModels()
    {
        var snapshot = SnapshotWithout(AiFeatureKeys.DraftProductAllergens);

        var missing = AiConfigSeeder.MissingRoutes(new OpenRouterOptions(), snapshot, Now);

        var route = missing.ShouldHaveSingleItem();
        route.FeatureKey.ShouldBe(AiFeatureKeys.DraftProductAllergens);
        snapshot.Models.Select(m => m.Id).ShouldContain(route.PrimaryModelId);
    }

    [Fact]
    public void MissingRoutes_IsEmpty_WhenNothingIsMissing() =>
        AiConfigSeeder.MissingRoutes(new OpenRouterOptions(), AiConfigSeeder.Build(new OpenRouterOptions(), Now), Now).ShouldBeEmpty();

    [Fact]
    public void MissingRoutes_SkipsAFeature_WhoseModelIsNotStored_NeverInvents()
    {
        var snapshot = SnapshotWithout(AiFeatureKeys.DraftProductAllergens);
        var options = new OpenRouterOptions { ClassificationModel = "vendor/unknown-model" };

        AiConfigSeeder.MissingRoutes(options, snapshot, Now).ShouldBeEmpty();
    }


    [Fact]
    public async Task Router_TopsUpAnOldDatabase_Once_AndReloads()
    {
        var store = new StubAiConfigStore { SupportTopUp = true, Snapshot = SnapshotWithout(AiFeatureKeys.DraftProductAllergens) };
        using var harness = new AiRoutingHarness(store: store, seedIfEmpty: true);

        var route = await harness.Provider.GetRouteAsync(AiTask.DraftProductAllergens, Token);

        store.AddCalls.ShouldBe(1);
        store.Snapshot!.Routes.Count(r => r.FeatureKey == AiFeatureKeys.DraftProductAllergens).ShouldBe(1);
        route.FeatureKey.ShouldBe(AiFeatureKeys.DraftProductAllergens);

        harness.Clock.Advance(TimeSpan.FromMinutes(5));
        await harness.Provider.GetRouteAsync(AiTask.DraftProductAllergens, Token);
        store.AddCalls.ShouldBe(1, "once added, nothing is missing any more");
    }

    [Fact]
    public async Task Router_WithADefaultStore_StillResolvesFromTheOptions()
    {
        var store = new StubAiConfigStore { Snapshot = SnapshotWithout(AiFeatureKeys.DraftProductAllergens) };
        using var harness = new AiRoutingHarness(store: store, seedIfEmpty: true);

        var route = await harness.Provider.GetRouteAsync(AiTask.DraftProductAllergens, Token);

        route.Primary.Slug.ShouldNotBeNullOrWhiteSpace();
    }
}


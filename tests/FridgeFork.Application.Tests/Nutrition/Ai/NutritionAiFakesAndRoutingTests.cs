using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Ai;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Fake;
using FridgeFork.Infrastructure.Ai.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FridgeFork.Application.Tests.Nutrition.Ai;

public sealed class NutritionAiFakesAndRoutingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static ProductNutritionItemPayload Item(string key, string en, params NutritionCandidatePayload[] candidates) =>
        new(key, "", en, "", [], "", candidates);

    private static NutritionCandidatePayload Cand(string key, string name, string state = "raw", bool dish = false) =>
        new(key, name, "fineli", state, dish, "");

    [Fact]
    public void FakeMatch_IsDeterministic_AndOnlyOffersOfferedKeys()
    {
        var product = Item("p1", "Tomato", Cand("c1", "Tomato"), Cand("c2", "Potato"));

        var first = FakeNutritionMatchRules.Match(product);
        var second = FakeNutritionMatchRules.Match(product);

        first.ShouldBe(second);
        first.Choice.ShouldBe("c1");
        first.Confidence.ShouldBe("high");
        new[] { "c1", "c2", "none" }.ShouldContain(first.Choice);
    }

    [Fact]
    public void FakeMatch_NoSharedWord_IsNone_AndLowConfidence()
    {
        var result = FakeNutritionMatchRules.Match(Item("p1", "Saffron", Cand("c1", "Potato")));

        result.Choice.ShouldBe("none");
        result.Confidence.ShouldBe("low");
    }

    [Fact]
    public void FakeMatch_PrefersANonDish_AndTheCandidateState()
    {
        var result = FakeNutritionMatchRules.Match(Item("p1", "Rice", Cand("dish", "Rice pudding rice", dish: true), Cand("plain", "Rice", "cooked")));

        result.Choice.ShouldBe("plain");
        result.State.ShouldBe("cooked");
    }

    [Fact]
    public void FakeServings_UsesTheExplicitYield_ThenKcal_ThenCourse()
    {
        var explicitYield = FakeServingsRules.Verify(new("r", "Stew", "", "", [], ["Serves 6."], 3000, null));
        explicitYield.Servings.ShouldBe(6);
        explicitYield.Evidence.ShouldBe("explicit");

        var byKcal = FakeServingsRules.Verify(new("r", "Stew", "", "", [], ["Cook."], 2000, null));
        (byKcal.Servings, byKcal.Evidence).ShouldBe((4, "quantities"));

        FakeServingsRules.Verify(new("r", "Cake", "Dessert", "", [], [], null, null)).Servings.ShouldBe(8);
        FakeServingsRules.Verify(new("r", "Stew", "Main", "", [], [], null, null)).Servings.ShouldBe(4);
        FakeServingsRules.Verify(new("r", "x", "", "", [], [], 100000, null)).Servings.ShouldBe(50);
    }

    [Fact]
    public void Catalog_BatchFeatureForTask_MapsTheNutritionTasks()
    {
        AiFeatureCatalog.BatchFeatureForTask(AiTask.MatchProductNutrition).ShouldBe(AiFeatureKeys.BulkShopHints);
        AiFeatureCatalog.BatchFeatureForTask(AiTask.VerifyRecipeServings).ShouldBe(AiFeatureKeys.BulkVerifyServings);
        AiFeatureCatalog.BatchFeatureForTask(AiTask.DraftProductAllergens).ShouldBe(AiFeatureKeys.BulkShopHints);
        AiFeatureCatalog.BatchFeatureForTask(AiTask.TranslateRecipes).ShouldBe(AiFeatureKeys.BulkTranslate);
    }

    [Fact]
    public void AiFeatureKeys_AreInParityWithTheCatalog_AndWithTheApplicationConstants()
    {
        AiFeatureCatalog.All.Select(f => f.Key).OrderBy(k => k, StringComparer.Ordinal)
            .ShouldBe(AiFeatureKeys.All.OrderBy(k => k, StringComparer.Ordinal));
        AiFeatureKeys.MatchProductNutrition.ShouldBe(NutritionAiFeatureKeys.MatchProductNutrition);
        AiFeatureKeys.VerifyRecipeServings.ShouldBe(NutritionAiFeatureKeys.VerifyRecipeServings);
        AiFeatureKeys.BulkVerifyServings.ShouldBe(NutritionAiFeatureKeys.BulkVerifyServings);
        AiFeatureKeys.All.ShouldContain(AiFeatureKeys.MatchProductNutrition);
        AiFeatureKeys.All.ShouldContain(AiFeatureKeys.VerifyRecipeServings);
        AiFeatureKeys.All.ShouldContain(AiFeatureKeys.BulkVerifyServings);
    }

    [Fact]
    public void ServingsFeatures_AreMarkedNoFallback_AndTheMatcherIsNot()
    {
        AiFeatureCatalog.Find(AiFeatureKeys.VerifyRecipeServings)!.FallbackAllowed.ShouldBeFalse();
        AiFeatureCatalog.Find(AiFeatureKeys.BulkVerifyServings)!.FallbackAllowed.ShouldBeFalse();
        AiFeatureCatalog.Find(AiFeatureKeys.MatchProductNutrition)!.FallbackAllowed.ShouldBeTrue();
    }

    [Fact]
    public void Seed_ServingsRoutesHaveNoFallback_TheMatcherRouteHasOne()
    {
        var options = new OpenRouterOptions();
        var snapshot = AiConfigSeeder.Build(options, Now);
        var slugs = snapshot.Models.ToDictionary(m => m.Id, m => m.Slug);

        var sync = snapshot.Routes.Single(r => r.FeatureKey == AiFeatureKeys.VerifyRecipeServings);
        var bulk = snapshot.Routes.Single(r => r.FeatureKey == AiFeatureKeys.BulkVerifyServings);
        var match = snapshot.Routes.Single(r => r.FeatureKey == AiFeatureKeys.MatchProductNutrition);

        sync.FallbackModelId.ShouldBeNull();
        bulk.FallbackModelId.ShouldBeNull();
        slugs[sync.PrimaryModelId].ShouldBe(options.ServingsVerifierModel);
        slugs[bulk.PrimaryModelId].ShouldBe(options.ServingsVerifierBulkModel);
        match.FallbackModelId.ShouldNotBeNull();
    }

    private static AiModelConfig Model(string slug, bool batch = false) =>
        new(Guid.NewGuid(), "OpenRouter", slug, slug, true, AiModelSource.Added, 200_000, ["text"], ["structured_outputs", "temperature"],
            null, null, null, null, batch, true, false, DateTimeOffset.UnixEpoch, null, []);

    [Theory]
    [InlineData("verify-recipe-servings")]
    [InlineData("bulk-verify-servings")]
    public void Checker_RefusesAFallback_OnTheServingsRoutes(string feature)
    {
        var batch = feature.StartsWith("bulk", StringComparison.Ordinal);
        var primary = Model(batch ? "a/p:batch" : "a/p", batch);

        var withFallback = AiCompatibilityChecker.Check(new AiCompatibilityInput(feature, true, primary, Model("a/gemma"), true));
        var without = AiCompatibilityChecker.Check(new AiCompatibilityInput(feature, true, primary, null, true));

        withFallback.ShouldContain(i => i.Code == AiCompatibilityCodes.FallbackNotAllowed && i.Severity == AiIssueSeverity.Error);
        AiCompatibilityChecker.IsCompatible(withFallback).ShouldBeFalse();
        without.ShouldNotContain(i => i.Code == AiCompatibilityCodes.FallbackNotAllowed);
    }

    [Fact]
    public void Checker_AllowsAFallback_OnTheMatcherRoute()
    {
        var issues = AiCompatibilityChecker.Check(new AiCompatibilityInput(AiFeatureKeys.MatchProductNutrition, true, Model("a/p"), Model("a/f"), true));

        issues.ShouldNotContain(i => i.Code == AiCompatibilityCodes.FallbackNotAllowed);
    }

    [Fact]
    public async Task ServingsVerify_WithAFailingPrimary_NeverCallsAFallbackModel()
    {
        var gemini = new FakeGeminiClient(TranslationGlossary.Default, NullLogger<FakeGeminiClient>.Instance, Options.Create(new AiOptions()))
        {
            PrimaryFailure = FakePrimaryFailure.ProviderError,
        };
        var verifier = new RecipeServingsVerifier(gemini, new FakeAiBatchClient(gemini));

        var outcome = await Record.ExceptionAsync(() => verifier.VerifyAsync([new RecipeServingsInput("r1", "Stew", null, null, ["1 lb beef"], ["Serves 4"])], Token));

        gemini.FallbackCallCount.ShouldBe(0);
        gemini.CallCount.ShouldBeLessThanOrEqualTo(1);
        outcome?.ShouldBeAssignableTo<AiClientException>();
    }
}

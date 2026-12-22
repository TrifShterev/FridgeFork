using FridgeFork.Application.Tests.Translation.Routing;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Fake;
using FridgeFork.Infrastructure.Ai.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FridgeFork.Application.Tests.Nutrition.Ai;

/// <summary><see cref="ILabelClassifierPinning"/>: both label classifiers pinned to one catalogue model, over the offline fake.</summary>
public sealed class LabelClassifierPinningTests
{
    private const string Slug = "openai/gpt-6-luna-pro";

    private static readonly DishTypeInput[] Recipes = [new("r1", "Bread", "Main", null, ["flour"], ["Bake."])];
    private static readonly YieldGroupInput[] Products = [new("p1", "домат", "Tomato", "Vegetables", null, null)];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class SpyClient(IStructuredAiClient inner, bool fail = false) : IStructuredAiClient
    {
        public List<AiJsonRequest> Requests { get; } = [];

        public Task<AiJsonResponse> GenerateJsonAsync(AiJsonRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return fail ? throw new AiClientException("primary down") { StatusCode = 404 } : inner.GenerateJsonAsync(request, cancellationToken);
        }
    }

    private static FakeGeminiClient Fake(AiUsageSink? sink = null) =>
        new(TranslationGlossary.Default, NullLogger<FakeGeminiClient>.Instance, Options.Create(new AiOptions()), usageSink: sink);

    private static async Task<PinnedLabelClassifiers> CreateAsync(IStructuredAiClient client, string slug, StubAiConfigStore? store = null)
    {
        var services = new ServiceCollection();
        if (store is not null)
        {
            services.AddSingleton<IAiConfigStore>(store);
        }

        var provider = services.BuildServiceProvider();
        return await new LabelClassifierPinning(
            client, Options.Create(new AiOptions()), provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System)
            .CreateAsync(slug, Token);
    }

    private static AiConfigSnapshot Seed() => AiConfigSeeder.Build(new AiOptions().OpenRouter, DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData("vendor/not-in-the-catalogue")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("openai/gpt-6-luna-pro:batch")]
    [InlineData("OPENAI/GPT-6-LUNA-PRO:BATCH")]
    public async Task AnUnknownBlankOrBatchSlug_Throws(string slug) =>
        await Should.ThrowAsync<ArgumentException>(() => CreateAsync(Fake(), slug));

    [Fact]
    public async Task TheSlugMatch_IgnoresCase_AndReturnsTheCatalogueSpelling() =>
        (await CreateAsync(Fake(), "  OpenAI/GPT-6-Luna-Pro ")).ModelSlug.ShouldBe(Slug);

    [Fact]
    public async Task EveryPinnedRequest_IsATestOfTheSlug_WithTheModelFlagsAndTheFeatureKey()
    {
        var seed = Seed();
        var store = new StubAiConfigStore
        {
            Snapshot = seed with
            {
                Models = [.. seed.Models.Select(m => m.Slug == Slug ? m with { SendsTemperature = false, DisableReasoning = true } : m)],
            },
        };
        var spy = new SpyClient(Fake());
        var pinned = await CreateAsync(spy, Slug, store);

        await pinned.DishTypes.ClassifyAsync(Recipes, Token);
        await pinned.YieldGroups.ClassifyAsync(Products, Token);
        await pinned.DishTypes.SubmitAsync(new DishTypeBatchRequest(Recipes), Token);
        await pinned.YieldGroups.SubmitAsync(new YieldGroupBatchRequest(Products), Token);

        spy.Requests.Count.ShouldBe(4);
        spy.Requests.ShouldAllBe(r => r.Tier == AiModelTier.Test);
        spy.Requests.Select(r => r.ModelOverride!).ShouldBe(
        [
            new AiModelOverride(Slug, false, true, NutritionAiFeatureKeys.ClassifyDishTypes),
            new AiModelOverride(Slug, false, true, NutritionAiFeatureKeys.ClassifyYieldGroups),
            new AiModelOverride(Slug, false, true, NutritionAiFeatureKeys.ClassifyDishTypes),
            new AiModelOverride(Slug, false, true, NutritionAiFeatureKeys.ClassifyYieldGroups),
        ]);
    }

    [Fact]
    public async Task TheFake_RecordsTheCallsAsTests_OfTheSlug_AndItsFailingPrimaryTriggersNoFallback()
    {
        var recorder = new RecordingUsageRecorder();
        var services = new ServiceCollection().AddSingleton<IAiUsageRecorder>(recorder).BuildServiceProvider();
        var sink = new AiUsageSink(services, Options.Create(new AiRoutingOptions()), NullLogger<AiUsageSink>.Instance);
        var fake = Fake(sink);
        fake.PrimaryFailure = FakePrimaryFailure.ProviderError;
        var pinned = await CreateAsync(fake, Slug);

        await pinned.DishTypes.ClassifyAsync(Recipes, Token);
        await pinned.YieldGroups.ClassifyAsync(Products, Token);

        fake.FallbackCallCount.ShouldBe(0);
        fake.CallCount.ShouldBe(2);
        recorder.Rows.Select(r => (r.FeatureKey, r.Tier, r.RequestedModel)).ShouldBe(
        [
            (NutritionAiFeatureKeys.ClassifyDishTypes, Domain.Ai.AiCallTier.Test, Slug),
            (NutritionAiFeatureKeys.ClassifyYieldGroups, Domain.Ai.AiCallTier.Test, Slug),
        ]);
    }

    [Fact]
    public async Task AFailingPinnedModel_Throws_WithoutASecondCall()
    {
        var spy = new SpyClient(Fake(), fail: true);
        var pinned = await CreateAsync(spy, Slug);

        await Should.ThrowAsync<AiClientException>(() => pinned.DishTypes.ClassifyAsync(Recipes, Token));
        await Should.ThrowAsync<AiClientException>(() => pinned.YieldGroups.ClassifyAsync(Products, Token));

        spy.Requests.Count.ShouldBe(2);
        spy.Requests.ShouldAllBe(r => r.Tier == AiModelTier.Test);
    }

    [Fact]
    public async Task EstimateCostUsd_WithoutStoredPrices_IsNull() =>
        (await CreateAsync(Fake(), Slug)).EstimateCostUsd(1_000_000, 500_000, 3).ShouldBeNull();

    [Fact]
    public async Task EstimateCostUsd_UsesTheCataloguePrices()
    {
        var seed = Seed();
        var store = new StubAiConfigStore
        {
            Snapshot = seed with
            {
                Models = [.. seed.Models.Select(m => m.Slug == Slug
                    ? m with { PromptPricePerMillionUsd = 2m, CompletionPricePerMillionUsd = 8m, RequestPriceUsd = 0.01m }
                    : m)],
            },
        };

        var pinned = await CreateAsync(Fake(), Slug, store);

        pinned.EstimateCostUsd(1_000_000, 500_000, 3).ShouldBe(6.03m);
    }

    [Fact]
    public async Task TheAiStore_IsNeverWritten_EvenWhenItIsEmpty()
    {
        var store = new StubAiConfigStore { SupportTopUp = true };

        var pinned = await CreateAsync(Fake(), Slug, store);
        await pinned.DishTypes.ClassifyAsync(Recipes, Token);

        (store.SeedCalls, store.AddCalls).ShouldBe((0, 0));
        store.Snapshot.ShouldBeNull();
    }
}

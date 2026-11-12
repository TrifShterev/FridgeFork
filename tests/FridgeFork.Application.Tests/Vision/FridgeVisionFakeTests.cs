using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Vision;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Fake;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Application.Tests.Vision;

/// <summary>
/// The offline vision answer (the default Fake provider) through the real <see cref="IFridgeVisionService"/> wiring from
/// <c>AddAi</c>. No network, no key.
/// </summary>
public sealed class FridgeVisionFakeTests
{
    private const string Primary = "google/gemini-3.5-flash-lite";
    private const string Fallback = "google/gemma-4-31b-it";

    private static readonly string[] FixedNames = ["milk", "egg", "cherry tomato", "cheddar cheese", "yoghurt"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static ServiceProvider Build(Dictionary<string, string?>? settings = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).Build();
        return new ServiceCollection().AddAi(configuration).BuildServiceProvider(validateScopes: true);
    }

    private static FridgeVisionImage Photo(int bytes) => new(new byte[bytes], "image/jpeg");

    private static AiJsonRequest DetectRequest(params AiImagePart[] images) =>
        new(AiTask.DetectFridgeProducts, FridgeVisionPrompts.SystemInstruction, FridgeVisionPrompts.UserText, FridgeVisionPrompts.Schema, FridgeVisionPrompts.MaxOutputTokens, AiModelTier.Primary, images);

    // 1. Served answer --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheDefaultFake_ListsFiveFixedItems_OkQuality_OnTheFlashLitePrimary()
    {
        using var provider = Build();
        var service = provider.GetRequiredService<IFridgeVisionService>();

        var result = await service.DetectAsync(Photo(500), Token);

        result.ImageQuality.ShouldBe(ScanImageQuality.Ok);
        result.Items.Select(item => item.Name).ShouldBe(FixedNames);
        result.Model.ShouldBe(Primary);
        result.FromFallback.ShouldBeFalse();
    }

    [Fact]
    public async Task TheFixedItemNames_AllPassTheValidatorUnchanged()
    {
        using var provider = Build();
        var result = await provider.GetRequiredService<IFridgeVisionService>().DetectAsync(Photo(500), Token);

        foreach (var item in result.Items)
        {
            FridgeVisionResultValidator.CleanName(item.Name).ShouldBe(item.Name);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(99)]
    public async Task AnImageUnderOneHundredBytes_IsNotFood_WithNoItems(int bytes)
    {
        using var provider = Build();

        var result = await provider.GetRequiredService<IFridgeVisionService>().DetectAsync(Photo(bytes), Token);

        result.ImageQuality.ShouldBe(ScanImageQuality.NotFood);
        result.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnImageOfExactlyOneHundredBytes_IsNotTiny()
    {
        using var provider = Build();

        var result = await provider.GetRequiredService<IFridgeVisionService>().DetectAsync(Photo(100), Token);

        result.ImageQuality.ShouldBe(ScanImageQuality.Ok);
        result.Items.Count.ShouldBe(5);
    }

    [Fact]
    public async Task ARequestWithNoImage_IsNotFood_WithAnEmptyList()
    {
        using var provider = Build();
        var client = provider.GetRequiredService<FakeGeminiClient>();

        var response = await client.GenerateJsonAsync(new AiJsonRequest(
            AiTask.DetectFridgeProducts,
            FridgeVisionPrompts.SystemInstruction,
            FridgeVisionPrompts.UserText,
            FridgeVisionPrompts.Schema,
            FridgeVisionPrompts.MaxOutputTokens), Token);

        FridgeVisionResultValidator.TryValidate(response.Json, out var validated, out _).ShouldBeTrue();
        validated!.ImageQuality.ShouldBe(ScanImageQuality.NotFood);
        validated.Items.ShouldBeEmpty();
    }

    // 2. Failure simulation reaches the vision fallback -------------------------------------------------------------------

    [Theory]
    [InlineData("ProviderError")]
    [InlineData("InvalidOutput")]
    public async Task APrimaryFailure_IsAnsweredByTheVisionFallbackModel_FlaggedFromFallback(string failure)
    {
        using var provider = Build(new Dictionary<string, string?> { ["Ai:Fake:PrimaryFailure"] = failure });

        var result = await provider.GetRequiredService<IFridgeVisionService>().DetectAsync(Photo(500), Token);

        result.Model.ShouldBe(Fallback);
        result.FromFallback.ShouldBeTrue();
        result.Items.Count.ShouldBe(5);
    }

    [Fact]
    public async Task ATruncatedPrimary_GoesThroughTheServiceFallbackTierCall()
    {
        using var provider = Build(new Dictionary<string, string?> { ["Ai:Fake:PrimaryFailure"] = "Truncated" });
        var client = provider.GetRequiredService<FakeGeminiClient>();

        var result = await provider.GetRequiredService<IFridgeVisionService>().DetectAsync(Photo(500), Token);

        client.RequestedTiers.ShouldBe([AiModelTier.Primary, AiModelTier.Fallback]);
        result.Model.ShouldBe(Fallback);
        result.FromFallback.ShouldBeTrue();
    }

    [Fact]
    public async Task WithNoVisionFallbackModel_NoFailureIsSimulated_AndThePrimaryAnswers()
    {
        // The fake only simulates a failure when the primary and the fallback differ (documented on FakeGeminiClient).
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Ai:Fake:PrimaryFailure"] = "ProviderError",
            ["Ai:OpenRouter:VisionFallbackModel"] = string.Empty,
        });

        var result = await provider.GetRequiredService<IFridgeVisionService>().DetectAsync(Photo(500), Token);

        result.Model.ShouldBe(Primary);
        result.FromFallback.ShouldBeFalse();
    }

    [Fact]
    public async Task WithNoVisionFallbackModel_ATruncatedPrimary_ThrowsUnavailable_BecauseTheFallbackTierHasNoModel()
    {
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Ai:Fake:PrimaryFailure"] = "Truncated",
            ["Ai:OpenRouter:VisionFallbackModel"] = string.Empty,
        });

        // Truncation is only simulated when a fallback exists, so the primary answer is valid and no fallback is needed.
        var result = await provider.GetRequiredService<IFridgeVisionService>().DetectAsync(Photo(500), Token);
        result.FromFallback.ShouldBeFalse();

        var client = provider.GetRequiredService<FakeGeminiClient>();
        await Should.ThrowAsync<AiFallbackUnavailableException>(() => client.GenerateJsonAsync(
            DetectRequest() with { Tier = AiModelTier.Fallback }, Token));
    }

    [Fact]
    public async Task WhenTheVisionFallbackEqualsThePrimary_TheFallbackTierIsUnavailable()
    {
        using var provider = Build(new Dictionary<string, string?> { ["Ai:OpenRouter:VisionFallbackModel"] = Primary });
        var client = provider.GetRequiredService<FakeGeminiClient>();

        await Should.ThrowAsync<AiFallbackUnavailableException>(() => client.GenerateJsonAsync(
            DetectRequest() with { Tier = AiModelTier.Fallback }, Token));
        client.CallCount.ShouldBe(0);
    }

    [Fact]
    public async Task FakeAnswers_CarryTheVisionModelNameOnTheResponse()
    {
        using var provider = Build();
        var client = provider.GetRequiredService<FakeGeminiClient>();

        var response = await client.GenerateJsonAsync(DetectRequest(new AiImagePart(new byte[500], "image/jpeg")), Token);

        response.Model.ShouldBe(Primary);
    }
}

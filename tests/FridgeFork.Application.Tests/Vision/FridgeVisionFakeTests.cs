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
/// <c>AddAi</c>. No network, no key. The fake calls a photo "not food" when its longest side is under 32 px (read from the
/// JPEG SOF or PNG IHDR header), or, when the header cannot be read, when it is under 1,024 bytes.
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

    private static FridgeVisionImage Jpeg(int size) => new(VisionPhotos.Jpeg(size, size), "image/jpeg");

    private static AiJsonRequest DetectRequest(params AiImagePart[] images) =>
        new(AiTask.DetectFridgeProducts, FridgeVisionPrompts.SystemInstruction, FridgeVisionPrompts.UserText, FridgeVisionPrompts.Schema, FridgeVisionPrompts.MaxOutputTokens, AiModelTier.Primary, images);

    private static byte[] Image(string format, int size) => format == "png" ? VisionPhotos.Png(size, size) : VisionPhotos.Jpeg(size, size);

    // 1. Served answer --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheDefaultFake_ListsFiveFixedItems_OkQuality_OnTheFlashLitePrimary()
    {
        using var provider = Build();
        var service = provider.GetRequiredService<IFridgeVisionService>();

        var result = await service.DetectAsync(Jpeg(64), Token);

        result.ImageQuality.ShouldBe(ScanImageQuality.Ok);
        result.Items.Select(item => item.Name).ShouldBe(FixedNames);
        result.Model.ShouldBe(Primary);
        result.FromFallback.ShouldBeFalse();
    }

    [Fact]
    public async Task TheFixedItemNames_AllPassTheValidatorUnchanged()
    {
        using var provider = Build();
        var result = await provider.GetRequiredService<IFridgeVisionService>().DetectAsync(Jpeg(64), Token);

        foreach (var item in result.Items)
        {
            FridgeVisionResultValidator.CleanName(item.Name).ShouldBe(item.Name);
        }
    }

    [Theory]
    [InlineData("jpeg", 1)]
    [InlineData("png", 1)]
    [InlineData("jpeg", 31)]
    [InlineData("png", 31)]
    public async Task AnImageWhoseLongestSideIsUnder32Px_IsTiny_NotFood_WithNoItems(string format, int size)
    {
        using var provider = Build();
        var photo = new FridgeVisionImage(Image(format, size), format == "png" ? "image/png" : "image/jpeg");

        var result = await provider.GetRequiredService<IFridgeVisionService>().DetectAsync(photo, Token);

        result.ImageQuality.ShouldBe(ScanImageQuality.NotFood);
        result.Items.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("jpeg", 32)]
    [InlineData("png", 32)]
    [InlineData("jpeg", 64)]
    public async Task AnImageWhoseLongestSideIsAtLeast32Px_IsNotTiny_AndListsFiveItems(string format, int size)
    {
        using var provider = Build();
        var photo = new FridgeVisionImage(Image(format, size), format == "png" ? "image/png" : "image/jpeg");

        var result = await provider.GetRequiredService<IFridgeVisionService>().DetectAsync(photo, Token);

        result.ImageQuality.ShouldBe(ScanImageQuality.Ok);
        result.Items.Count.ShouldBe(5);
    }

    [Fact]
    public async Task AReadableImage_IsNotTinyBecauseOfItsFileSize()
    {
        // A solid 32 px JPEG is well under 1,024 bytes; the size rule applies only when the header cannot be read.
        var bytes = VisionPhotos.Jpeg(32, 32);
        bytes.Length.ShouldBeLessThan(1024);
        using var provider = Build();

        var result = await provider.GetRequiredService<IFridgeVisionService>()
            .DetectAsync(new FridgeVisionImage(bytes, "image/jpeg"), Token);

        result.ImageQuality.ShouldBe(ScanImageQuality.Ok);
        result.Items.Count.ShouldBe(5);
    }

    [Fact]
    public async Task AnUnreadableImageUnderOneKilobyte_IsNotFood()
    {
        using var provider = Build();

        var result = await provider.GetRequiredService<IFridgeVisionService>()
            .DetectAsync(new FridgeVisionImage(new byte[500], "image/jpeg"), Token);

        result.ImageQuality.ShouldBe(ScanImageQuality.NotFood);
        result.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnUnreadableImageOfOneKilobyteOrMore_IsNotTiny()
    {
        using var provider = Build();

        var result = await provider.GetRequiredService<IFridgeVisionService>()
            .DetectAsync(new FridgeVisionImage(new byte[1024], "image/jpeg"), Token);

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

        var result = await provider.GetRequiredService<IFridgeVisionService>().DetectAsync(Jpeg(64), Token);

        result.Model.ShouldBe(Fallback);
        result.FromFallback.ShouldBeTrue();
        result.Items.Count.ShouldBe(5);
    }

    [Fact]
    public async Task ATruncatedPrimary_GoesThroughTheServiceFallbackTierCall()
    {
        using var provider = Build(new Dictionary<string, string?> { ["Ai:Fake:PrimaryFailure"] = "Truncated" });
        var client = provider.GetRequiredService<FakeGeminiClient>();

        var result = await provider.GetRequiredService<IFridgeVisionService>().DetectAsync(Jpeg(64), Token);

        client.RequestedTiers.ShouldBe([AiModelTier.Primary, AiModelTier.Fallback]);
        result.Model.ShouldBe(Fallback);
        result.FromFallback.ShouldBeTrue();
    }

    [Fact]
    public async Task BothVisionModelsFailing_ThrowsFridgeVisionUnavailable()
    {
        // The scan handler turns this into a failed scan (503 scan-unavailable, no quota used).
        using var provider = Build(new Dictionary<string, string?> { ["Ai:Fake:VisionFailure"] = "Both" });

        await Should.ThrowAsync<FridgeVisionUnavailableException>(() =>
            provider.GetRequiredService<IFridgeVisionService>().DetectAsync(Jpeg(64), Token));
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

        var result = await provider.GetRequiredService<IFridgeVisionService>().DetectAsync(Jpeg(64), Token);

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
        var result = await provider.GetRequiredService<IFridgeVisionService>().DetectAsync(Jpeg(64), Token);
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

        var response = await client.GenerateJsonAsync(DetectRequest(new AiImagePart(VisionPhotos.Jpeg(64, 64), "image/jpeg")), Token);

        response.Model.ShouldBe(Primary);
    }
}

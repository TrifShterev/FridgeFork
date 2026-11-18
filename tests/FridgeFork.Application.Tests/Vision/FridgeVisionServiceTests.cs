using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Vision;
using FridgeFork.Application.Tests.Translation;
using static FridgeFork.Application.Tests.Vision.VisionAnswers;

namespace FridgeFork.Application.Tests.Vision;

/// <summary>
/// <see cref="FridgeVisionService"/> over a scripted <see cref="IStructuredAiClient"/>: the request it builds, the one
/// fallback-tier call, the unavailable mapping, cancellation and what it logs. No model, no network.
/// </summary>
public sealed class FridgeVisionServiceTests
{
    private const string Primary = "google/gemini-3.5-flash-lite";
    private const string Fallback = "google/gemma-4-31b-it";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly byte[] PhotoBytes = Enumerable.Range(0, 2_048).Select(i => (byte)(i * 31 % 251)).ToArray();

    private static FridgeVisionImage Photo => new(PhotoBytes, "image/jpeg");

    private static FridgeVisionService Service(IStructuredAiClient client, RecordingLogger<FridgeVisionService>? logger = null) =>
        new(client, TimeProvider.System, logger ?? new RecordingLogger<FridgeVisionService>());

    private static ScriptedAiClient Scripted(params AiJsonResponse[] answers) =>
        new((_, call) => answers[Math.Min(call, answers.Length) - 1]);

    // 1. The accepted answer and its request --------------------------------------------------------------------------

    [Fact]
    public async Task AValidAnswer_IsReturned_WithTheModelUsageAndQuality()
    {
        var client = Scripted(Completed(TwoItems(), Primary));

        var result = await Service(client).DetectAsync(Photo, Token);

        result.ImageQuality.ShouldBe(ScanImageQuality.Ok);
        result.Items.Select(item => item.Name).ShouldBe(["milk", "cherry tomato"]);
        result.Model.ShouldBe(Primary);
        result.FromFallback.ShouldBeFalse();
        result.Usage.Calls.ShouldBe(1);
        result.Usage.InputTokens.ShouldBe(1_200);
        result.Usage.OutputTokens.ShouldBe(80);
        result.Usage.CostUsd.ShouldBe(0.00068m);
        result.Elapsed.ShouldBeGreaterThanOrEqualTo(TimeSpan.Zero);
    }

    [Fact]
    public async Task TheRequest_IsOneVisionCall_WithTheFixedPromptSchemaAndOneImage()
    {
        var client = Scripted(Completed(TwoItems(), Primary));

        await Service(client).DetectAsync(Photo, Token);

        var request = client.Requests.Single();
        request.Task.ShouldBe(AiTask.DetectFridgeProducts);
        request.Tier.ShouldBe(AiModelTier.Primary);
        request.SystemInstruction.ShouldBe(FridgeVisionPrompts.SystemInstruction);
        request.UserContent.ShouldBe(FridgeVisionPrompts.UserText);
        request.ResponseSchema.ShouldBeSameAs(FridgeVisionPrompts.Schema);
        request.MaxOutputTokens.ShouldBe(FridgeVisionPrompts.MaxOutputTokens);
        request.Images.ShouldNotBeNull();
        request.Images.Count.ShouldBe(1);
        request.Images[0].ContentType.ShouldBe("image/jpeg");
        request.Images[0].Bytes.ToArray().ShouldBe(PhotoBytes);
    }

    [Fact]
    public async Task ASchemaInvalidPrimary_GetsOneFallbackTierCall_ThenSucceeds()
    {
        var client = new ScriptedAiClient((request, call) => request.Tier == AiModelTier.Primary
            ? Completed("{\"nope\":1}", Primary)
            : Completed(TwoItems(), Fallback, fromFallback: true));

        var result = await Service(client).DetectAsync(Photo, Token);

        client.Requests.Select(request => request.Tier).ShouldBe([AiModelTier.Primary, AiModelTier.Fallback]);
        result.Model.ShouldBe(Fallback);
        result.FromFallback.ShouldBeTrue();
        result.Items.Count.ShouldBe(2);
        result.Usage.Calls.ShouldBe(2);
    }

    [Fact]
    public async Task ATruncatedPrimary_GoesThroughTheServiceFallbackTierCall()
    {
        var client = new ScriptedAiClient((request, _) => request.Tier == AiModelTier.Primary
            ? Truncated()
            : Completed(TwoItems(), Fallback, fromFallback: true));

        var result = await Service(client).DetectAsync(Photo, Token);

        client.Requests.Select(request => request.Tier).ShouldBe([AiModelTier.Primary, AiModelTier.Fallback]);
        result.FromFallback.ShouldBeTrue();
        result.Model.ShouldBe(Fallback);
    }

    [Fact]
    public async Task AFallbackAnswerThatIsAlsoInvalid_ThrowsUnavailable_AfterExactlyTwoCalls()
    {
        var client = new ScriptedAiClient((request, _) => request.Tier == AiModelTier.Primary
            ? Completed("{\"nope\":1}", Primary)
            : Completed("{\"still\":\"wrong\"}", Fallback, fromFallback: true));

        await Should.ThrowAsync<FridgeVisionUnavailableException>(() => Service(client).DetectAsync(Photo, Token));

        client.Requests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task AnAnswerAlreadyFromTheFallback_thatIsInvalid_ThrowsUnavailable_WithNoFurtherCall()
    {
        var client = Scripted(Completed("{\"nope\":1}", Fallback, fromFallback: true));

        await Should.ThrowAsync<FridgeVisionUnavailableException>(() => Service(client).DetectAsync(Photo, Token));

        client.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task AProviderError_ThrowsUnavailable_WithTheProviderAsInnerException()
    {
        var client = new ScriptedAiClient((_, _) => throw new AiClientException("HTTP 503") { StatusCode = 503 });

        var ex = await Should.ThrowAsync<FridgeVisionUnavailableException>(() => Service(client).DetectAsync(Photo, Token));

        ex.InnerException.ShouldBeOfType<AiClientException>();
        client.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task AFallbackTierProviderError_ThrowsUnavailable()
    {
        var client = new ScriptedAiClient((request, _) => request.Tier == AiModelTier.Primary
            ? Truncated()
            : throw new AiFallbackUnavailableException("No fallback model is configured for this task."));

        await Should.ThrowAsync<FridgeVisionUnavailableException>(() => Service(client).DetectAsync(Photo, Token));

        client.Requests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task ANotFoodAnswer_IsAccepted_WithNoItems_AndNoFallbackCall()
    {
        var client = Scripted(Completed(Json("no_food_visible"), Primary));

        var result = await Service(client).DetectAsync(Photo, Token);

        result.ImageQuality.ShouldBe(ScanImageQuality.NotFood);
        result.Items.ShouldBeEmpty();
        client.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task ANoFoodVisibleAnswerThatStillListsItems_IsKeptAsOk_WithNoFallbackCall()
    {
        var client = Scripted(Completed(Json("no_food_visible", Item("milk")), Primary));

        var result = await Service(client).DetectAsync(Photo, Token);

        result.ImageQuality.ShouldBe(ScanImageQuality.Ok);
        result.Items.Select(item => item.Name).ShouldBe(["milk"]);
        client.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task ACancelledToken_PropagatesAsCancellation_NotAsUnavailable()
    {
        var client = new CancellingAiClient();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => Service(client).DetectAsync(Photo, cancelled.Token));
    }

    [Fact]
    public async Task AnEmptyImage_IsRejectedBeforeAnyCall()
    {
        var client = Scripted(Completed(TwoItems(), Primary));

        await Should.ThrowAsync<ArgumentException>(() => Service(client).DetectAsync(new FridgeVisionImage(ReadOnlyMemory<byte>.Empty, "image/jpeg"), Token));

        client.Requests.ShouldBeEmpty();
    }

    // 2. Logging never carries the photo ------------------------------------------------------------------------------

    [Fact]
    public async Task NoLogLine_ContainsTheImageBytesOrTheirBase64_OnTheSuccessPath()
    {
        var logger = new RecordingLogger<FridgeVisionService>();
        var client = new ScriptedAiClient((request, _) => Completed(TwoItems(), Primary));

        await Service(client, logger).DetectAsync(Photo, Token);

        AssertNoPhotoInLog(logger);
    }

    [Fact]
    public async Task NoLogLine_ContainsTheImageBytesOrTheirBase64_OnTheRetryAndFailurePath()
    {
        var logger = new RecordingLogger<FridgeVisionService>();
        var client = new ScriptedAiClient((_, _) => Completed("{\"nope\":\"" + new string('A', 400) + "\"}", Primary));

        await Should.ThrowAsync<FridgeVisionUnavailableException>(() => Service(client, logger).DetectAsync(Photo, Token));

        logger.Lines.ShouldNotBeEmpty();
        AssertNoPhotoInLog(logger);
    }

    private static void AssertNoPhotoInLog(RecordingLogger<FridgeVisionService> logger)
    {
        var base64Head = Convert.ToBase64String(PhotoBytes)[..40];
        var rawHead = Convert.ToBase64String(PhotoBytes.AsSpan(0, 64));
        foreach (var line in logger.Lines)
        {
            line.ShouldNotContain(base64Head);
            line.ShouldNotContain(rawHead);
            line.ShouldNotContain("base64");
        }
    }
}

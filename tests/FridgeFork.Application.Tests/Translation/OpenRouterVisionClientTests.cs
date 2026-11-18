using System.Net;
using System.Text.Json.Nodes;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Vision;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Gemini;
using FridgeFork.Infrastructure.Ai.OpenRouter;
using FridgeFork.Application.Tests.Vision;
using Microsoft.Extensions.Options;
using static FridgeFork.Application.Tests.Vision.VisionAnswers;

namespace FridgeFork.Application.Tests.Translation;

/// <summary>
/// The real OpenRouter and Gemini clients over a stub HTTP handler: no request leaves the process. Covers the envelope
/// (cost, served model), the model overwrite, the fallback chain for vision, and that vision requests never reach Gemini.
/// </summary>
public sealed class OpenRouterVisionClientTests
{
    private const string Primary = "google/gemini-3.5-flash-lite";
    private const string Fallback = "google/gemma-4-31b-it";
    private const string ApiKey = "test-key-not-a-secret";

    private static readonly byte[] Photo = Enumerable.Range(0, 300).Select(i => (byte)(i * 7)).ToArray();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static AiOptions Configured(Action<OpenRouterOptions>? edit = null)
    {
        var options = new AiOptions { Provider = AiProvider.OpenRouter };
        options.OpenRouter.ApiKey = ApiKey;
        edit?.Invoke(options.OpenRouter);
        return options;
    }

    private static OpenRouterClient Client(StubHttpHandler handler, AiOptions options, RecordingLogger<OpenRouterClient>? logger = null) =>
        new(new StubHttpClientFactory(handler), Options.Create(options), TimeProvider.System, logger ?? new RecordingLogger<OpenRouterClient>());

    private static AiJsonRequest Detect(AiModelTier tier = AiModelTier.Primary) =>
        new(
            AiTask.DetectFridgeProducts,
            FridgeVisionPrompts.SystemInstruction,
            FridgeVisionPrompts.UserText,
            FridgeVisionPrompts.Schema,
            FridgeVisionPrompts.MaxOutputTokens,
            tier,
            [new AiImagePart(Photo, "image/jpeg")]);

    /// <summary>A chat-completion envelope as OpenRouter returns it.</summary>
    private static string Envelope(string content, string servedModel = Primary, decimal? cost = 0.00068m, string finish = "stop") =>
        new JsonObject
        {
            ["id"] = "gen-test-1",
            ["model"] = servedModel,
            ["choices"] = new JsonArray(new JsonObject
            {
                ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = content },
                ["finish_reason"] = finish,
            }),
            ["usage"] = BuildUsage(cost),
        }.ToJsonString();

    private static JsonObject BuildUsage(decimal? cost)
    {
        var usage = new JsonObject { ["prompt_tokens"] = 1_200, ["completion_tokens"] = 80 };
        if (cost is not null)
        {
            usage["cost"] = JsonValue.Create(cost.Value);
        }

        return usage;
    }

    private static string ModelOf(string body) => JsonNode.Parse(body)!["model"]!.GetValue<string>();

    private static string RequestedModels(StubHttpHandler handler) => string.Join(",", handler.Requests.Select(request => ModelOf(request.Body)));

    // 1. Envelope: cost and served model -----------------------------------------------------------------------------------

    [Fact]
    public void Parser_ReadsUsageCost_IntoTheUsage()
    {
        var parsed = OpenRouterResponseParser.ParseCompletion(Envelope(TwoItems(), cost: 0.00068m));

        parsed.Response.Usage.CostUsd.ShouldBe(0.00068m);
        parsed.Response.Usage.InputTokens.ShouldBe(1_200);
        parsed.Response.Usage.OutputTokens.ShouldBe(80);
    }

    [Fact]
    public void Parser_WithoutUsageCost_LeavesTheCostUnknown()
    {
        var parsed = OpenRouterResponseParser.ParseCompletion(Envelope(TwoItems(), cost: null));

        parsed.Response.Usage.CostUsd.ShouldBeNull();
    }

    [Fact]
    public void Parser_ReadsTheEnvelopeModel_IntoTheResponse()
    {
        var parsed = OpenRouterResponseParser.ParseCompletion(Envelope(TwoItems(), servedModel: "vendor/served-model"));

        parsed.Response.Model.ShouldBe("vendor/served-model");
    }

    [Fact]
    public async Task SendAsync_OverwritesTheModelWithTheRequestedSlug()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(Envelope(TwoItems(), servedModel: "vendor/some-other-served-model")));
        var client = Client(handler, Configured());

        var response = await client.GenerateJsonAsync(Detect(), Token);

        response.Model.ShouldBe(Primary);
        response.Usage.CostUsd.ShouldBe(0.00068m);
    }

    [Fact]
    public async Task TheRequestBody_CarriesThePartsArray_TheDenyPolicy_AndNoApiKey()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(Envelope(TwoItems())));
        var client = Client(handler, Configured());

        await client.GenerateJsonAsync(Detect(), Token);

        var sent = handler.Requests.Single();
        sent.Uri.AbsoluteUri.ShouldEndWith("chat/completions");
        var body = JsonNode.Parse(sent.Body)!;
        body["messages"]![1]!["content"]!.AsArray()[1]!["type"]!.GetValue<string>().ShouldBe("image_url");
        body["provider"]!["data_collection"]!.GetValue<string>().ShouldBe("deny");
        sent.Body.ShouldNotContain(ApiKey);
    }

    // 2. Fallback chain for vision -------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASchemaInvalidPrimary_IsAnsweredByTheFallbackModel_FlaggedFromFallback_InOneClientCall()
    {
        var handler = new StubHttpHandler(request => ModelOf(request.Body) == Primary
            ? StubHttpHandler.Json(Envelope("{\"nope\":1}", servedModel: Primary))
            : StubHttpHandler.Json(Envelope(TwoItems(), servedModel: Fallback)));
        var client = Client(handler, Configured());

        var response = await client.GenerateJsonAsync(Detect(), Token);

        RequestedModels(handler).ShouldBe($"{Primary},{Fallback}");
        response.FromFallback.ShouldBeTrue();
        response.Model.ShouldBe(Fallback);
    }

    [Fact]
    public async Task AProviderError_OnThePrimary_IsAnsweredByTheFallbackModel()
    {
        var handler = new StubHttpHandler(request => ModelOf(request.Body) == Primary
            ? StubHttpHandler.Json("{\"error\":{\"code\":503,\"message\":\"unavailable\"}}", HttpStatusCode.ServiceUnavailable)
            : StubHttpHandler.Json(Envelope(TwoItems(), servedModel: Fallback)));
        var client = Client(handler, Configured());

        var response = await client.GenerateJsonAsync(Detect(), Token);

        response.FromFallback.ShouldBeTrue();
        response.Model.ShouldBe(Fallback);
    }

    [Fact]
    public async Task AnAuthError_IsNotFellBack()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json("{\"error\":{\"message\":\"bad key\"}}", HttpStatusCode.Unauthorized));
        var client = Client(handler, Configured());

        var ex = await Should.ThrowAsync<AiClientException>(() => client.GenerateJsonAsync(Detect(), Token));

        ex.StatusCode.ShouldBe(401);
        handler.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task WithNoVisionFallback_AnInvalidPrimary_IsReturnedAsIs_AndNotRetried()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(Envelope("{\"nope\":1}")));
        var client = Client(handler, Configured(router => router.VisionFallbackModel = string.Empty));

        var response = await client.GenerateJsonAsync(Detect(), Token);

        handler.Requests.Count.ShouldBe(1);
        response.FromFallback.ShouldBeFalse();
    }

    [Fact]
    public async Task WithNoVisionFallback_TheFallbackTier_ThrowsAndSendsNothing()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(Envelope(TwoItems())));
        var client = Client(handler, Configured(router => router.VisionFallbackModel = string.Empty));

        await Should.ThrowAsync<AiFallbackUnavailableException>(() => client.GenerateJsonAsync(Detect(AiModelTier.Fallback), Token));

        handler.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheVisionFallbackEqualsThePrimary_TheFallbackTierThrowsAndSendsNothing()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(Envelope(TwoItems())));
        var client = Client(handler, Configured(router => router.VisionFallbackModel = Primary));

        await Should.ThrowAsync<AiFallbackUnavailableException>(() => client.GenerateJsonAsync(Detect(AiModelTier.Fallback), Token));

        handler.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheFallbackTier_WithAFallback_IsOneCall_FlaggedFromFallback()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(Envelope(TwoItems(), servedModel: Fallback)));
        var client = Client(handler, Configured());

        var response = await client.GenerateJsonAsync(Detect(AiModelTier.Fallback), Token);

        RequestedModels(handler).ShouldBe(Fallback);
        response.FromFallback.ShouldBeTrue();
        response.Model.ShouldBe(Fallback);
    }

    // 3. The whole service over the real client ------------------------------------------------------------------------------

    [Fact]
    public async Task TheService_OverTheRealClient_ReturnsTheAnswerWithModelAndCost()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(Envelope(TwoItems())));
        var client = Client(handler, Configured());
        var service = new FridgeVisionService(client, TimeProvider.System, new RecordingLogger<FridgeVisionService>());

        var result = await service.DetectAsync(new FridgeVisionImage(Photo, "image/jpeg"), Token);

        result.Model.ShouldBe(Primary);
        result.FromFallback.ShouldBeFalse();
        result.Items.Select(item => item.Name).ShouldBe(["milk", "cherry tomato"]);
        result.Usage.CostUsd.ShouldBe(0.00068m);
    }

    [Fact]
    public async Task TheService_OverTheRealClient_SendsOneCall_WhenTheAnswerIsGood()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(Envelope(TwoItems())));
        var service = new FridgeVisionService(Client(handler, Configured()), TimeProvider.System, new RecordingLogger<FridgeVisionService>());

        await service.DetectAsync(new FridgeVisionImage(Photo, "image/jpeg"), Token);

        handler.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task TheService_OverTheRealClient_WithNoFallback_AndAnInvalidAnswer_ThrowsUnavailable_AfterOneHttpCall()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(Envelope("{\"nope\":1}")));
        var service = new FridgeVisionService(
            Client(handler, Configured(router => router.VisionFallbackModel = string.Empty)),
            TimeProvider.System,
            new RecordingLogger<FridgeVisionService>());

        await Should.ThrowAsync<FridgeVisionUnavailableException>(() => service.DetectAsync(new FridgeVisionImage(Photo, "image/jpeg"), Token));

        handler.Requests.Count.ShouldBe(1);
    }

    // 4. Logs never carry the photo ------------------------------------------------------------------------------------------

    [Fact]
    public async Task NoLogLine_FromTheRealClientOrTheService_ContainsThePhotoOrItsBase64()
    {
        var clientLog = new RecordingLogger<OpenRouterClient>();
        var serviceLog = new RecordingLogger<FridgeVisionService>();
        var handler = new StubHttpHandler(request => ModelOf(request.Body) == Primary
            ? StubHttpHandler.Json(Envelope("{\"nope\":1}"))
            : StubHttpHandler.Json(Envelope(TwoItems(), servedModel: Fallback)));
        var client = Client(handler, Configured(), clientLog);
        var service = new FridgeVisionService(client, TimeProvider.System, serviceLog);

        await service.DetectAsync(new FridgeVisionImage(Photo, "image/jpeg"), Token);

        var base64Head = Convert.ToBase64String(Photo)[..40];
        var lines = clientLog.Lines.Concat(serviceLog.Lines).ToArray();
        lines.ShouldNotBeEmpty();
        foreach (var line in lines)
        {
            line.ShouldNotContain(base64Head);
            line.ShouldNotContain("data:image");
        }
    }
}

/// <summary>The Gemini client refuses images before any HTTP call.</summary>
public sealed class GeminiVisionRefusalTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnImageRequest_ThrowsAiClientException_WithNoHttpCall()
    {
        var handler = new StubHttpHandler(_ => throw new InvalidOperationException("No HTTP call is expected."));
        var options = new AiOptions { Provider = AiProvider.Gemini };
        options.Gemini.ApiKey = "test-key-not-a-secret";
        var client = new GeminiClient(
            new StubHttpClientFactory(handler),
            Options.Create(options),
            TimeProvider.System,
            new RecordingLogger<GeminiClient>());

        var request = new AiJsonRequest(
            AiTask.DetectFridgeProducts,
            FridgeVisionPrompts.SystemInstruction,
            FridgeVisionPrompts.UserText,
            FridgeVisionPrompts.Schema,
            FridgeVisionPrompts.MaxOutputTokens,
            AiModelTier.Primary,
            [new AiImagePart(new byte[200], "image/jpeg")]);

        var ex = await Should.ThrowAsync<AiClientException>(async () => await client.GenerateJsonAsync(request, Token));

        ex.GetType().ShouldBe(typeof(AiClientException));
        handler.Requests.ShouldBeEmpty();
    }
}

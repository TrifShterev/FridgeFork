using System.Net;
using System.Text;
using System.Text.Json;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Wire;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.OpenRouter;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FridgeFork.Application.Tests.Translation;

/// <summary>
/// <see cref="OpenRouterClient"/> with <see cref="AiModelTier.Fallback"/> over a stub HTTP handler (no network): one request on
/// the configured fallback model, flagged <see cref="AiJsonResponse.FromFallback"/>; no request at all when there is no
/// distinct fallback model.
/// </summary>
public sealed class OpenRouterTierTests
{
    private const string Primary = "google/gemma-4-31b-it";
    private const string Fallback = "openai/gpt-6-luna-pro";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Records each request body and answers with a fixed chat completion.</summary>
    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {"model":"openai/gpt-6-luna-pro","choices":[{"message":{"content":"{\"picks\":[]}"},"finish_reason":"stop"}],"usage":{"prompt_tokens":3,"completion_tokens":4}}
                    """,
                    Encoding.UTF8,
                    "application/json"),
            };
            response.RequestMessage = request;
            return response;
        }
    }

    private sealed class StubClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static AiOptions AiOpts(string fallbackModel) => new()
    {
        Provider = AiProvider.OpenRouter,
        OpenRouter = new OpenRouterOptions
        {
            ApiKey = "test-key-not-a-secret",
            ClassificationModel = Primary,
            InstantModel = Primary,
            FallbackModel = fallbackModel,
        },
    };

    private static AiJsonRequest FallbackRequest() => new(
        AiTask.PickRecipePhoto,
        "system",
        "user",
        AiResponseSchemas.RecipePhotoPicks(1),
        100,
        AiModelTier.Fallback);

    private static OpenRouterClient Client(RecordingHandler handler, string fallbackModel) =>
        new(new StubClientFactory(handler), Options.Create(AiOpts(fallbackModel)), TimeProvider.System, NullLogger<OpenRouterClient>.Instance);

    [Fact]
    public async Task FallbackTier_IsOneRequest_OnTheFallbackModel_FlaggedFromFallback()
    {
        var handler = new RecordingHandler();

        var response = await Client(handler, Fallback).GenerateJsonAsync(FallbackRequest(), Token);

        handler.Bodies.Count.ShouldBe(1);
        using var body = JsonDocument.Parse(handler.Bodies[0]);
        body.RootElement.GetProperty("model").GetString().ShouldBe(Fallback);
        response.FromFallback.ShouldBeTrue();
        response.FinishReason.ShouldBe(AiFinishReason.Completed);
        response.Json.ShouldBe("{\"picks\":[]}");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ABlankFallbackModel_IsUnavailable_WithNoRequest(string fallbackModel)
    {
        var handler = new RecordingHandler();

        await Should.ThrowAsync<AiFallbackUnavailableException>(() => Client(handler, fallbackModel).GenerateJsonAsync(FallbackRequest(), Token));

        handler.Bodies.ShouldBeEmpty();
    }

    [Fact]
    public async Task AFallbackModelEqualToThePrimary_IsUnavailable_WithNoRequest()
    {
        var handler = new RecordingHandler();

        await Should.ThrowAsync<AiFallbackUnavailableException>(() => Client(handler, Primary).GenerateJsonAsync(FallbackRequest(), Token));

        handler.Bodies.ShouldBeEmpty();
    }
}

using System.Net;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.OpenRouter;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FridgeFork.Application.Tests.Translation;

/// <summary>
/// Regression: the model-id and batch-id patterns are anchored with <c>\A…\z</c>, so a single trailing line feed is
/// rejected (a <c>$</c> would let it through). Each malformed case sits next to a valid control. Zero real calls: the
/// options validator is pure, and the batch client runs over a stub HTTP handler that records what it would have sent.
/// </summary>
public sealed class AiModelIdAnchorTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private const string GeminiModel = "gemini-2.5-flash";
    private const string OpenRouterSlug = "google/gemma-4-31b-it";

    private static AiOptions Gemini(string model) => new()
    {
        Provider = AiProvider.Gemini,
        Model = model,
        Gemini = new GeminiOptions { ApiKey = "test-key-not-a-secret" },
    };

    private static AiOptions OpenRouter() => new()
    {
        Provider = AiProvider.OpenRouter,
        OpenRouter = new OpenRouterOptions { ApiKey = "test-key-not-a-secret" },
    };

    private static ValidateOptionsResult Validate(AiOptions options) => new AiOptionsValidator().Validate(null, options);

    // ---------------------------------------------------------------- Gemini model id

    [Fact]
    public void GeminiModel_WithATrailingLineFeed_FailsWithAMessage()
    {
        var result = Validate(Gemini(GeminiModel + "\n"));

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("Ai:Model");
    }

    [Fact]
    public void GeminiModel_Plain_IsAccepted_Control()
    {
        Validate(Gemini(GeminiModel)).Failed.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- OpenRouter slugs

    [Theory]
    [InlineData("InstantModel")]
    [InlineData("ClassificationModel")]
    [InlineData("WebSearchModel")]
    [InlineData("FallbackModel")]
    public void OpenRouterSlug_WithATrailingLineFeed_FailsWithAMessageNamingTheSetting(string setting)
    {
        var options = OpenRouter();
        typeof(OpenRouterOptions).GetProperty(setting)!.SetValue(options.OpenRouter, OpenRouterSlug + "\n");

        var result = Validate(options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain($"Ai:OpenRouter:{setting}");
    }

    [Fact]
    public void BulkModel_WithATrailingLineFeed_FailsWithAMessageNamingTheSetting()
    {
        var options = OpenRouter();
        options.OpenRouter.BulkModel = OpenRouterSlug + ":batch\n";

        var result = Validate(options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("Ai:OpenRouter:BulkModel");
    }

    [Fact]
    public void OpenRouterSlugs_Plain_AreAccepted_Control()
    {
        var options = OpenRouter();
        options.OpenRouter.BulkModel = OpenRouterSlug + ":batch";

        Validate(options).Failed.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- batch id guard

    /// <summary>Answers every request with 404 (so a valid id is treated as "already gone") and records what was asked.</summary>
    private sealed class RecordingNotFoundHandler : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method, request.RequestUri!.AbsolutePath));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
        }
    }

    private sealed class StubClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static OpenRouterBatchClient BatchClient(RecordingNotFoundHandler handler)
    {
        var ai = OpenRouter();
        var factory = new StubClientFactory(handler);
        var sync = new OpenRouterClient(factory, Options.Create(ai), TimeProvider.System, NullLogger<OpenRouterClient>.Instance);
        return new OpenRouterBatchClient(factory, Options.Create(ai), sync, NullLogger<OpenRouterBatchClient>.Instance);
    }

    public static TheoryData<string> MalformedBatchIds => new()
    {
        "abc123\n",
        "abc123\r\n",
        "abc 123",
        "abc/123",
        "abc123?x=1",
    };

    [Theory]
    [MemberData(nameof(MalformedBatchIds))]
    public async Task BatchId_Malformed_IsRejectedBeforeAnyRequest_ForDelete(string batchId)
    {
        var handler = new RecordingNotFoundHandler();

        await Should.ThrowAsync<ArgumentException>(() => BatchClient(handler).DeleteAsync(batchId, Token));

        handler.Requests.ShouldBeEmpty();
    }

    [Theory]
    [MemberData(nameof(MalformedBatchIds))]
    public async Task BatchId_Malformed_IsRejectedBeforeAnyRequest_ForStatus(string batchId)
    {
        var handler = new RecordingNotFoundHandler();

        await Should.ThrowAsync<ArgumentException>(() => BatchClient(handler).GetStatusAsync(batchId, Token));

        handler.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task BatchId_Valid_IsSentToTheBatchPath_Control()
    {
        var handler = new RecordingNotFoundHandler();

        // 404 counts as "already deleted": no exception, exactly one DELETE to the batch path.
        await BatchClient(handler).DeleteAsync("abc123", Token);

        handler.Requests.ShouldHaveSingleItem().ShouldBe((HttpMethod.Delete, "/api/v1/batches/abc123"));
    }
}

using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.OpenRouter;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FridgeFork.Application.Tests.Translation;

/// <summary>
/// Every bulk (batch) fallback reruns on <c>BulkFallbackModel</c> (Gemma by default), never on <c>FallbackModel</c> (luna-pro).
/// The batch client runs over a stub HTTP handler: zero real calls.
/// </summary>
public sealed class OpenRouterBulkFallbackTests
{
    private const string Gemma = "google/gemma-4-31b-it";
    private const string Luna = "openai/gpt-6-luna-pro";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly AiSchema TextSchema = AiSchema.ObjectOf(new AiSchemaProperty("text", AiSchema.Text(100)));

    private static AiBatchRequestItem Item(string id) =>
        new(id, new AiJsonRequest(AiTask.ClassifyProducts, "system", "{\"products\":[]}", TextSchema, 1_000));

    private const string ChatOk =
        "{\"model\":\"m\",\"choices\":[{\"message\":{\"content\":\"{\\\"text\\\":\\\"hi\\\"}\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":1,\"completion_tokens\":1}}";

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> SyncModels { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal))
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
                SyncModels.Add(body["model"]!.GetValue<string>());
            }

            var response = respond(request);
            response.RequestMessage = request;
            return response;
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static OpenRouterBatchClient Client(Stub stub, Action<OpenRouterOptions>? configure = null)
    {
        var ai = new AiOptions { Provider = AiProvider.OpenRouter, OpenRouter = new OpenRouterOptions { ApiKey = "test-key-not-a-secret" } };
        configure?.Invoke(ai.OpenRouter);
        var factory = new Factory(stub);
        var sync = new OpenRouterClient(factory, Options.Create(ai), TimeProvider.System, NullLogger<OpenRouterClient>.Instance);
        return new OpenRouterBatchClient(factory, Options.Create(ai), sync, NullLogger<OpenRouterBatchClient>.Instance);
    }

    private static bool IsSubmit(HttpRequestMessage r) => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath.EndsWith("/batches", StringComparison.Ordinal);

    private static HttpResponseMessage Chat(HttpRequestMessage r) => Json(HttpStatusCode.OK, ChatOk);

    [Fact]
    public void BulkFallbackModel_DefaultsToGemma_NotLuna()
    {
        new OpenRouterOptions().BulkFallbackModel.ShouldBe(Gemma);
    }

    [Fact]
    public async Task FailedSubmit_RerunsOnBulkFallbackModel_NotLuna()
    {
        var stub = new Stub(r => IsSubmit(r) ? Json(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"nope\"}}") : Chat(r));
        var client = Client(stub);

        var id = await client.SubmitAsync([Item("a"), Item("b")], Token);
        var results = await client.GetResultsAsync(id, Token);

        id.ShouldStartWith("fallback_");
        stub.SyncModels.ShouldBe([Gemma, Gemma]);
        stub.SyncModels.ShouldNotContain(Luna);
        results.Items.ShouldAllBe(i => i.Response != null);
    }

    [Fact]
    public async Task FailedBatchStatus_RerunsOnBulkFallbackModel_NotLuna()
    {
        var stub = new Stub(r =>
            IsSubmit(r) ? Json(HttpStatusCode.OK, "{\"id\":\"b1\"}")
            : r.Method == HttpMethod.Get ? Json(HttpStatusCode.OK, "{\"status\":\"failed\"}")
            : Chat(r));
        var client = Client(stub);

        var id = await client.SubmitAsync([Item("a")], Token);
        var status = await client.GetStatusAsync(id, Token);

        status.State.ShouldBe(AiBatchState.Completed);
        stub.SyncModels.ShouldBe([Gemma]);
    }

    [Fact]
    public async Task BadItems_RerunOnBulkFallbackModel_NotLuna()
    {
        const string completed =
            "{\"status\":\"completed\",\"request_counts\":{\"total\":1,\"completed\":0,\"failed\":1},\"results\":[{\"custom_id\":\"a\",\"error\":{\"message\":\"bad\"}}]}";
        var stub = new Stub(r =>
            IsSubmit(r) ? Json(HttpStatusCode.OK, "{\"id\":\"b1\"}")
            : r.Method == HttpMethod.Get ? Json(HttpStatusCode.OK, completed)
            : Chat(r));
        var client = Client(stub);

        var id = await client.SubmitAsync([Item("a")], Token);
        var results = await client.GetResultsAsync(id, Token);

        stub.SyncModels.ShouldBe([Gemma]);
        results.Items.ShouldHaveSingleItem().Response.ShouldNotBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData(Luna + ":batch")]
    public async Task NoFallback_WhenBulkFallbackIsEmptyOrEqualToBulkModel_TheFailureSurfaces(string bulkFallback)
    {
        var stub = new Stub(r => IsSubmit(r) ? Json(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"nope\"}}") : Chat(r));
        var client = Client(stub, o => o.BulkFallbackModel = bulkFallback);

        await Should.ThrowAsync<AiClientException>(() => client.SubmitAsync([Item("a")], Token));

        stub.SyncModels.ShouldBeEmpty();
    }

    [Fact]
    public async Task NoFallback_WhenBulkFallbackIsEmpty_FailedBatchStatusIsReturnedAsFailed()
    {
        var stub = new Stub(r =>
            IsSubmit(r) ? Json(HttpStatusCode.OK, "{\"id\":\"b1\"}")
            : r.Method == HttpMethod.Get ? Json(HttpStatusCode.OK, "{\"status\":\"failed\"}")
            : Chat(r));
        var client = Client(stub, o => o.BulkFallbackModel = "");

        var id = await client.SubmitAsync([Item("a")], Token);
        var status = await client.GetStatusAsync(id, Token);

        status.State.ShouldBe(AiBatchState.Failed);
        stub.SyncModels.ShouldBeEmpty();
    }
}

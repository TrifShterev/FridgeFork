using System.Net;
using FridgeFork.Application.Tests.Vision;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Discovery;
using Microsoft.Extensions.Options;

namespace FridgeFork.Application.Tests.Translation.Routing;

/// <summary>Model discovery over a stub HTTP handler (no network): parsing, caching with a fake clock, stale lists, the optional key.</summary>
public sealed class OpenRouterModelCatalogTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private const string Body = """
        {"data":[
          {"id":"vendor/alpha","name":"Vendor: Alpha","context_length":131072,
           "architecture":{"input_modalities":["text","image"]},
           "supported_parameters":["temperature","structured_outputs","reasoning"],
           "pricing":{"prompt":"0.0000005","completion":"0.000002","image":"0.0004","request":"0"}},
          {"id":"vendor/alpha:batch","name":"Vendor: Alpha (batch)","context_length":131072,
           "pricing":{"prompt":"0.00000025","completion":"0.000001"}},
          {"id":"vendor/beta"},
          {"name":"no id here"},
          "not an object",
          {"id":"vendor/gamma:batch","name":"Gamma batch"}
        ]}
        """;

    private static (OpenRouterModelCatalog Catalog, StubHttpHandler Handler, ManualTimeProvider Clock) Create(
        Func<StubRequest, HttpResponseMessage>? answer = null,
        string? apiKey = null)
    {
        var handler = new StubHttpHandler(answer ?? (_ => StubHttpHandler.Json(Body)));
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var options = new AiOptions { Provider = AiProvider.OpenRouter };
        options.OpenRouter.ApiKey = apiKey;
        var catalog = new OpenRouterModelCatalog(new StubHttpClientFactory(handler), Options.Create(options), clock, new RecordingLogger<OpenRouterModelCatalog>());
        return (catalog, handler, clock);
    }

    [Fact]
    public void Parse_ConvertsPerTokenPricesToPerMillion_AndReadsCapabilities()
    {
        var alpha = OpenRouterModelCatalog.Parse(Body).Single(m => m.Slug == "vendor/alpha");

        alpha.Name.ShouldBe("Vendor: Alpha");
        alpha.ContextLength.ShouldBe(131_072);
        alpha.PromptPricePerMillionUsd.ShouldBe(0.5m);
        alpha.CompletionPricePerMillionUsd.ShouldBe(2m);
        alpha.ImagePriceUsd.ShouldBe(0.0004m);
        alpha.RequestPriceUsd.ShouldBe(0m);
        alpha.InputModalities.ShouldBe(["text", "image"]);
        alpha.AcceptsImages.ShouldBeTrue();
        alpha.SupportsReasoning.ShouldBeTrue();
        alpha.SupportsTemperature.ShouldBeTrue();
    }

    [Fact]
    public void Parse_MarksTheBaseSlugBatchCapable_WhenItsBatchIdIsListed()
    {
        var models = OpenRouterModelCatalog.Parse(Body);

        models.Single(m => m.Slug == "vendor/alpha").BatchCapable.ShouldBeTrue();
        models.Single(m => m.Slug == "vendor/alpha:batch").BatchCapable.ShouldBeTrue();
        models.Single(m => m.Slug == "vendor/gamma:batch").BatchCapable.ShouldBeTrue();
        models.Single(m => m.Slug == "vendor/beta").BatchCapable.ShouldBeFalse();
    }

    [Fact]
    public void Parse_IsLenientAboutMissingFields_AndSkipsBadEntries()
    {
        var models = OpenRouterModelCatalog.Parse(Body);

        models.Select(m => m.Slug).ShouldBe(["vendor/alpha", "vendor/alpha:batch", "vendor/beta", "vendor/gamma:batch"]);
        var beta = models.Single(m => m.Slug == "vendor/beta");
        beta.Name.ShouldBe("vendor/beta");
        beta.ContextLength.ShouldBeNull();
        beta.InputModalities.ShouldBeEmpty();
        beta.SupportedParameters.ShouldBeEmpty();
        beta.PromptPricePerMillionUsd.ShouldBeNull();
    }

    [Theory]
    [InlineData("this is not json")]
    [InlineData("{\"nope\":[]}")]
    [InlineData("[]")]
    public void Parse_InvalidShape_ThrowsAClientException(string body) =>
        Should.Throw<AiClientException>(() => OpenRouterModelCatalog.Parse(body));

    [Fact]
    public async Task TheList_IsCachedForAnHour_AndRefetchedAfterIt()
    {
        var (catalog, handler, clock) = Create();

        await catalog.ListAsync(cancellationToken: Token);
        clock.Advance(TimeSpan.FromMinutes(59));
        await catalog.ListAsync(cancellationToken: Token);
        handler.Requests.Count.ShouldBe(1);

        clock.Advance(TimeSpan.FromMinutes(2));
        await catalog.ListAsync(cancellationToken: Token);
        handler.Requests.Count.ShouldBe(2);

        await catalog.ListAsync(forceRefresh: true, cancellationToken: Token);
        handler.Requests.Count.ShouldBe(3);
    }

    [Fact]
    public async Task WhenARefreshFails_TheStaleListIsServed()
    {
        var calls = 0;
        var (catalog, handler, clock) = Create(_ => ++calls == 1 ? StubHttpHandler.Json(Body) : StubHttpHandler.Json("{\"error\":{\"message\":\"down\"}}", HttpStatusCode.BadGateway));

        var first = await catalog.ListAsync(cancellationToken: Token);
        clock.Advance(TimeSpan.FromHours(2));
        var second = await catalog.ListAsync(cancellationToken: Token);

        second.Count.ShouldBe(first.Count);
        handler.Requests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task WithNoCachedList_AFailureIsAClientException()
    {
        var (catalog, _, _) = Create(_ => StubHttpHandler.Json("{}", HttpStatusCode.ServiceUnavailable));

        var ex = await Should.ThrowAsync<AiClientException>(async () => await catalog.ListAsync(cancellationToken: Token));

        ex.StatusCode.ShouldBe(503);
    }

    [Fact]
    public async Task Find_ReturnsTheExactSlug_OrNull()
    {
        var (catalog, _, _) = Create();

        (await catalog.FindAsync("vendor/alpha", cancellationToken: Token))!.Slug.ShouldBe("vendor/alpha");
        (await catalog.FindAsync("vendor/ALPHA", cancellationToken: Token)).ShouldBeNull();
        (await catalog.FindAsync("vendor/missing", cancellationToken: Token)).ShouldBeNull();
    }

    [Fact]
    public async Task TheKeyHeader_IsSentOnlyWhenConfigured_AndTheRequestIsAGetOnModels()
    {
        var keyed = new List<bool>();
        var handler = new ThrowingHttpHandler(request =>
        {
            keyed.Add(request.Headers.Contains("Authorization"));
            request.RequestUri!.AbsolutePath.ShouldEndWith("/models");
            request.Method.ShouldBe(HttpMethod.Get);
            return Task.FromResult(StubHttpHandler.Json(Body));
        });

        foreach (var key in new string?[] { null, "test-key-not-a-secret" })
        {
            var options = new AiOptions { Provider = AiProvider.OpenRouter };
            options.OpenRouter.ApiKey = key;
            var catalog = new OpenRouterModelCatalog(new StubHttpClientFactory(handler), Options.Create(options), TimeProvider.System, new RecordingLogger<OpenRouterModelCatalog>());
            await catalog.ListAsync(cancellationToken: Token);
        }

        keyed.ShouldBe([false, true]);
    }

    [Fact]
    public async Task TheFakeCatalogue_HoldsTheFourCurrentModels_AndTheExtras()
    {
        var fake = new FakeAiModelDiscovery();

        var slugs = (await fake.ListAsync(cancellationToken: Token)).Select(m => m.Slug).ToArray();

        slugs.ShouldContain("google/gemma-4-31b-it");
        slugs.ShouldContain("openai/gpt-6-luna-pro");
        slugs.ShouldContain("openai/gpt-6-luna-pro:batch");
        slugs.ShouldContain("google/gemini-3.5-flash-lite");
        slugs.Length.ShouldBeGreaterThan(4);
        FakeAiModelDiscovery.Models.Any(m => m.AcceptsImages && m.Slug.StartsWith("qwen", StringComparison.Ordinal)).ShouldBeTrue();
        (await fake.FindAsync("vendor/legacy-text-8k", cancellationToken: Token))!.ContextLength.ShouldBe(8_192);
        (await fake.FindAsync("nope/nope", cancellationToken: Token)).ShouldBeNull();
    }
}

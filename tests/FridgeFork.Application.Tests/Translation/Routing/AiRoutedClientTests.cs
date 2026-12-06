using System.Net;
using System.Text.Json.Nodes;
using FridgeFork.Application.Tests.Vision;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.OpenRouter;
using FridgeFork.Infrastructure.Ai.Routing;

namespace FridgeFork.Application.Tests.Translation.Routing;

/// <summary>
/// The OpenRouter clients over the real router, usage sink and a stub HTTP handler: fallback, availability, per-route resilience
/// settings, usage rows, cost and batch behaviour. No request leaves the process.
/// </summary>
public sealed class AiRoutedClientTests
{
    private const string Gemma = "google/gemma-4-31b-it";
    private const string Luna = "openai/gpt-6-luna-pro";
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static StubAiConfigStore Store(OpenRouterOptions? options = null) => new() { Snapshot = AiConfigSeeder.Build(options ?? new OpenRouterOptions(), Now) };

    private static AiJsonRequest Classify(AiModelTier tier = AiModelTier.Primary, AiModelOverride? modelOverride = null) =>
        AiRoutingHarness.TextRequest(AiTask.ClassifyRecipes, tier, modelOverride);

    private static void SetRoute(StubAiConfigStore store, string featureKey, Func<AiFeatureRouteConfig, AiFeatureRouteConfig> change) =>
        store.Snapshot = store.Snapshot! with { Routes = store.Snapshot.Routes.Select(r => r.FeatureKey == featureKey ? change(r) : r).ToArray() };

    private static void SetPrices(StubAiConfigStore store, string slug, decimal prompt, decimal completion) =>
        store.Snapshot = store.Snapshot! with
        {
            Models = store.Snapshot.Models.Select(m => m.Slug == slug ? m with { PromptPricePerMillionUsd = prompt, CompletionPricePerMillionUsd = completion } : m).ToArray(),
        };

    private static HttpResponseMessage Ok(string json = "{\"text\":\"hi\"}", decimal? cost = 0.001m) => StubHttpHandler.Json(AiRoutingHarness.Envelope(json, cost: cost));

    // 1. Fallback and usage rows ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnHttpErrorOnThePrimary_FallsBack_AndBothCallsAreRecorded()
    {
        using var harness = new AiRoutingHarness(
            store: Store(),
            answer: request => AiRoutingHarness.ModelOf(request) == Gemma ? AiRoutingHarness.Status(HttpStatusCode.InternalServerError) : Ok());

        var response = await harness.Client.GenerateJsonAsync(Classify(), Token);

        response.FromFallback.ShouldBeTrue();
        response.Model.ShouldBe(Luna);
        harness.Handler.Requests.Select(AiRoutingHarness.ModelOf).ShouldBe([Gemma, Luna]);
        var rows = harness.Recorder.Rows;
        rows.Count.ShouldBe(2);
        rows[0].Tier.ShouldBe(AiCallTier.Primary);
        rows[0].Outcome.ShouldBe(AiCallOutcome.HttpError);
        rows[0].HttpStatus.ShouldBe(500);
        rows[0].RequestedModel.ShouldBe(Gemma);
        rows[1].Tier.ShouldBe(AiCallTier.Fallback);
        rows[1].Outcome.ShouldBe(AiCallOutcome.Success);
        rows[1].RequestedModel.ShouldBe(Luna);
        rows.ShouldAllBe(r => r.FeatureKey == AiFeatureKeys.ClassifyRecipes && r.Mode == AiExecutionMode.Sync);
    }

    [Fact]
    public async Task ASchemaInvalidAnswer_FallsBack_AndBothCallsAreRecorded()
    {
        using var harness = new AiRoutingHarness(
            store: Store(),
            answer: request => AiRoutingHarness.ModelOf(request) == Gemma ? Ok("{\"nope\":1}") : Ok());

        var response = await harness.Client.GenerateJsonAsync(Classify(), Token);

        response.FromFallback.ShouldBeTrue();
        var rows = harness.Recorder.Rows;
        rows.Select(r => (r.Tier, r.Outcome)).ShouldBe([(AiCallTier.Primary, AiCallOutcome.SchemaInvalid), (AiCallTier.Fallback, AiCallOutcome.Success)]);
    }

    [Fact]
    public async Task ATaskWithNoFallback_ThrowsTheProviderError_AfterOneRecordedCall()
    {
        var store = Store();
        SetRoute(store, AiFeatureKeys.ClassifyRecipes, r => r with { FallbackModelId = null });
        using var harness = new AiRoutingHarness(store: store, answer: _ => AiRoutingHarness.Status(HttpStatusCode.BadGateway));

        var ex = await Should.ThrowAsync<AiClientException>(async () => await harness.Client.GenerateJsonAsync(Classify(), Token));

        ex.StatusCode.ShouldBe(502);
        harness.Recorder.Rows.Single().Outcome.ShouldBe(AiCallOutcome.HttpError);
    }

    [Fact]
    public async Task TheFallbackTier_GoesStraightToTheFallbackModel()
    {
        using var harness = new AiRoutingHarness(store: Store(), answer: _ => Ok());

        var response = await harness.Client.GenerateJsonAsync(Classify(AiModelTier.Fallback), Token);

        response.FromFallback.ShouldBeTrue();
        harness.Handler.Requests.Select(AiRoutingHarness.ModelOf).ShouldBe([Luna]);
        harness.Recorder.Rows.Single().Tier.ShouldBe(AiCallTier.Fallback);
    }

    // 2. Availability --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ADisabledFeature_ThrowsUnavailable_WithNoHttpCallAndNoFallback_AndOneDisabledRow()
    {
        var store = Store();
        SetRoute(store, AiFeatureKeys.ClassifyRecipes, r => r with { Enabled = false });
        using var harness = new AiRoutingHarness(store: store);

        var ex = await Should.ThrowAsync<AiFeatureUnavailableException>(async () => await harness.Client.GenerateJsonAsync(Classify(), Token));

        ex.FeatureKey.ShouldBe(AiFeatureKeys.ClassifyRecipes);
        harness.Handler.Requests.ShouldBeEmpty();
        var row = harness.Recorder.Rows.Single();
        row.Outcome.ShouldBe(AiCallOutcome.Disabled);
        row.FeatureKey.ShouldBe(AiFeatureKeys.ClassifyRecipes);
    }

    [Fact]
    public async Task TheKillSwitch_ThrowsUnavailable_WithNoFeatureKey_AndNoHttpCall()
    {
        var store = Store();
        store.Snapshot = store.Snapshot! with { Settings = store.Snapshot.Settings with { AiEnabled = false } };
        using var harness = new AiRoutingHarness(store: store);

        var ex = await Should.ThrowAsync<AiFeatureUnavailableException>(async () => await harness.Client.GenerateJsonAsync(Classify(), Token));

        ex.FeatureKey.ShouldBeNull();
        harness.Handler.Requests.ShouldBeEmpty();
        harness.Recorder.Rows.Single().Outcome.ShouldBe(AiCallOutcome.Disabled);
    }

    [Fact]
    public async Task TheTestTier_WorksWithTheFeatureDisabled_ButNotWithTheKillSwitch()
    {
        var store = Store();
        SetRoute(store, AiFeatureKeys.ClassifyRecipes, r => r with { Enabled = false });
        using var harness = new AiRoutingHarness(store: store, answer: _ => Ok());
        var request = Classify(AiModelTier.Test, new AiModelOverride("vendor/tested", true, false, AiFeatureKeys.ClassifyRecipes));

        var response = await harness.Client.GenerateJsonAsync(request, Token);

        response.Model.ShouldBe("vendor/tested");
        harness.Handler.Requests.Select(AiRoutingHarness.ModelOf).ShouldBe(["vendor/tested"]);
        var row = harness.Recorder.Rows.Single();
        row.Tier.ShouldBe(AiCallTier.Test);
        row.Mode.ShouldBe(AiExecutionMode.Sync);
        row.FeatureKey.ShouldBe(AiFeatureKeys.ClassifyRecipes);

        store.Snapshot = store.Snapshot! with { Settings = store.Snapshot.Settings with { AiEnabled = false } };
        harness.Provider.Invalidate();
        await Should.ThrowAsync<AiFeatureUnavailableException>(async () => await harness.Client.GenerateJsonAsync(request, Token));
        harness.Handler.Requests.Count.ShouldBe(1);
    }

    // 3. Per-request resilience settings ------------------------------------------------------------------------------------

    [Theory]
    [InlineData(AiTask.ClassifyRecipes, 7, 120, 420)]
    [InlineData(AiTask.TranslateUserRecipe, 7, 31, 45.5)]
    [InlineData(AiTask.DetectFridgeProducts, 3, 12, 16.5)]
    public async Task TheRequestCarriesTheRoutesRetriesAndTimeouts(AiTask task, int retries, double attemptSeconds, double callSeconds)
    {
        int? seenRetries = null;
        TimeSpan? seenAttempt = null;
        TimeSpan? seenCall = null;
        var capture = new ThrowingHttpHandler(request =>
        {
            request.Options.TryGetValue(new HttpRequestOptionsKey<int>("FridgeFork.Ai.Retries"), out var r);
            request.Options.TryGetValue(new HttpRequestOptionsKey<TimeSpan>("FridgeFork.Ai.AttemptTimeout"), out var a);
            request.Options.TryGetValue(new HttpRequestOptionsKey<TimeSpan>("FridgeFork.Ai.CallTimeout"), out var c);
            (seenRetries, seenAttempt, seenCall) = (r, a, c);
            return Task.FromResult(Ok());
        });
        using var harness = new AiRoutingHarness(AiOptionScenarios.Build(AiOptionScenarios.Overridden), store: new StubAiConfigStore());
        var client = new OpenRouterClient(new StubHttpClientFactory(capture), harness.Options.AsOptions(), harness.Clock, new RecordingLogger<OpenRouterClient>(), harness.Provider, harness.Sink);

        await client.GenerateJsonAsync(AiRoutingHarness.TextRequest(task), Token);

        seenRetries.ShouldBe(retries);
        seenAttempt.ShouldBe(TimeSpan.FromSeconds(attemptSeconds));
        seenCall.ShouldBe(TimeSpan.FromSeconds(callSeconds));
    }

    [Fact]
    public async Task ARouteOverride_ChangesTheRetriesOfThatFeatureOnly()
    {
        var store = Store();
        SetRoute(store, AiFeatureKeys.ClassifyRecipes, r => r with { TransientRetries = 9, AttemptTimeout = TimeSpan.FromSeconds(77) });
        var seen = new List<(int Retries, TimeSpan Attempt)>();
        var capture = new ThrowingHttpHandler(request =>
        {
            request.Options.TryGetValue(new HttpRequestOptionsKey<int>("FridgeFork.Ai.Retries"), out var r);
            request.Options.TryGetValue(new HttpRequestOptionsKey<TimeSpan>("FridgeFork.Ai.AttemptTimeout"), out var a);
            seen.Add((r, a));
            return Task.FromResult(Ok());
        });
        using var harness = new AiRoutingHarness(store: store);
        var client = new OpenRouterClient(new StubHttpClientFactory(capture), harness.Options.AsOptions(), harness.Clock, new RecordingLogger<OpenRouterClient>(), harness.Provider, harness.Sink);

        await client.GenerateJsonAsync(AiRoutingHarness.TextRequest(AiTask.ClassifyRecipes), Token);
        await client.GenerateJsonAsync(AiRoutingHarness.TextRequest(AiTask.ClassifyProducts), Token);

        seen[0].ShouldBe((9, TimeSpan.FromSeconds(77)));
        seen[1].ShouldBe((4, TimeSpan.FromMinutes(3)));
    }

    // 4. Usage rows ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true, AiCallSource.Api)]
    [InlineData(false, AiCallSource.Importer)]
    public async Task TheUsageRowSource_FollowsTheHost(bool seedIfEmpty, AiCallSource expected)
    {
        using var harness = new AiRoutingHarness(store: Store(), seedIfEmpty: seedIfEmpty, answer: _ => Ok());

        await harness.Client.GenerateJsonAsync(Classify(), Token);

        harness.Recorder.Rows.Single().Source.ShouldBe(expected);
    }

    [Fact]
    public async Task ARecorderThatThrows_NeverBreaksTheAiCall()
    {
        using var harness = new AiRoutingHarness(store: Store(), answer: _ => Ok());
        harness.Recorder.Throw = true;

        var response = await harness.Client.GenerateJsonAsync(Classify(), Token);

        response.Json.ShouldBe("{\"text\":\"hi\"}");
        harness.Recorder.Rows.ShouldBeEmpty();
    }

    [Fact]
    public async Task WithNoRecorderRegistered_TheCallStillWorks()
    {
        using var harness = new AiRoutingHarness(store: Store(), answer: _ => Ok(), registerRecorder: false);

        (await harness.Client.GenerateJsonAsync(Classify(), Token)).Json.ShouldBe("{\"text\":\"hi\"}");
    }

    [Fact]
    public async Task AMissingCost_IsEstimatedFromTheStoredPrices_AndFlagged()
    {
        var store = Store();
        SetPrices(store, Gemma, 1m, 2m);
        using var harness = new AiRoutingHarness(store: store, answer: _ => Ok(cost: null));

        await harness.Client.GenerateJsonAsync(Classify(), Token);

        var row = harness.Recorder.Rows.Single();
        row.CostEstimated.ShouldBeTrue();
        row.CostUsd.ShouldBe(0.002m);
        row.PromptTokens.ShouldBe(1_000);
        row.CompletionTokens.ShouldBe(500);
    }

    [Fact]
    public async Task AReportedCost_IsRecordedAsIs_NotEstimated()
    {
        var store = Store();
        SetPrices(store, Gemma, 1m, 2m);
        using var harness = new AiRoutingHarness(store: store, answer: _ => Ok(cost: 0.0042m));

        await harness.Client.GenerateJsonAsync(Classify(), Token);

        var row = harness.Recorder.Rows.Single();
        row.CostEstimated.ShouldBeFalse();
        row.CostUsd.ShouldBe(0.0042m);
    }

    [Fact]
    public async Task AMissingCostWithNoPrices_IsRecordedAsZero_NotEstimated()
    {
        using var harness = new AiRoutingHarness(store: Store(), answer: _ => Ok(cost: null));

        await harness.Client.GenerateJsonAsync(Classify(), Token);

        var row = harness.Recorder.Rows.Single();
        row.CostUsd.ShouldBe(0m);
        row.CostEstimated.ShouldBeFalse();
    }

    // 5. Batch --------------------------------------------------------------------------------------------------------------

    private static AiBatchRequestItem BatchItem(string id) => new(id, AiRoutingHarness.TextRequest(AiTask.TranslateRecipes));

    private static string CompletedBatch(string customId, string usageJson) =>
        "{\"status\":\"completed\",\"request_counts\":{\"total\":1,\"completed\":1,\"failed\":0},\"results\":[{\"custom_id\":\""
        + customId + "\",\"response\":{\"status_code\":200,\"body\":" + AiRoutingHarness.Envelope("{\"text\":\"hi\"}") + "}}],\"usage\":" + usageJson + "}";

    private static HttpResponseMessage BatchAnswer(StubRequest request, string batchGet)
    {
        var path = request.Uri.AbsolutePath;
        if (path.EndsWith("/chat/completions", StringComparison.Ordinal))
        {
            return Ok();
        }

        return path.EndsWith("/batches", StringComparison.Ordinal)
            ? StubHttpHandler.Json("{\"id\":\"b1\"}")
            : StubHttpHandler.Json(batchGet);
    }

    [Fact]
    public async Task TheBatchSubmit_UsesTheBatchRoutesModel()
    {
        var options = AiOptionScenarios.Build(AiOptionScenarios.Overridden);
        using var harness = new AiRoutingHarness(options, store: new StubAiConfigStore(), answer: request => BatchAnswer(request, "{\"status\":\"in_progress\"}"));

        await harness.Batch.SubmitAsync(AiFeatureKeys.BulkTranslate, [BatchItem("a")], Token);

        var body = JsonNode.Parse(harness.Handler.Requests.Single().Body)!;
        body["model"]!.GetValue<string>().ShouldBe("vendor/bulk-x:batch");
        body["requests"]![0]!["body"]!["max_tokens"]!.GetValue<int>().ShouldBe(1_000);
    }

    [Fact]
    public async Task TheBatchCost_IsCarriedInTheUsage_AndOneCompletionRowIsRecorded()
    {
        using var harness = new AiRoutingHarness(
            store: Store(),
            answer: request => BatchAnswer(request, CompletedBatch("a", "{\"prompt_tokens\":100,\"completion_tokens\":50,\"cost\":0.5}")));

        var id = await harness.Batch.SubmitAsync(AiFeatureKeys.BulkTranslate, [BatchItem("a")], Token);
        var results = await harness.Batch.GetResultsAsync(id, Token);
        await harness.Batch.GetResultsAsync(id, Token);

        results.Usage.CostUsd.ShouldBe(0.5m);
        var batch = harness.Recorder.Batches.Single();
        batch.CostUsd.ShouldBe(0.5m);
        batch.CostEstimated.ShouldBeFalse();
        batch.ItemCount.ShouldBe(1);
        batch.FailedItems.ShouldBe(0);
        batch.FeatureKey.ShouldBe(AiFeatureKeys.BulkTranslate);
        batch.BatchId.ShouldBe("b1");
        batch.PromptTokens.ShouldBe(100);
    }

    [Fact]
    public async Task ABatchWithNoReportedCost_IsEstimatedFromThePrices()
    {
        var store = Store();
        SetPrices(store, "openai/gpt-6-luna-pro:batch", 10m, 20m);
        using var harness = new AiRoutingHarness(
            store: store,
            answer: request => BatchAnswer(request, CompletedBatch("a", "{\"prompt_tokens\":100000,\"completion_tokens\":50000}")));

        var id = await harness.Batch.SubmitAsync(AiFeatureKeys.BulkTranslate, [BatchItem("a")], Token);
        await harness.Batch.GetResultsAsync(id, Token);

        var batch = harness.Recorder.Batches.Single();
        batch.CostEstimated.ShouldBeTrue();
        batch.CostUsd.ShouldBe(2m);
    }

    [Fact]
    public async Task ADisabledBatchFeature_ThrowsUnavailable_AndSendsNothing()
    {
        var store = Store();
        SetRoute(store, AiFeatureKeys.BulkShopHints, r => r with { Enabled = false });
        using var harness = new AiRoutingHarness(store: store);

        await Should.ThrowAsync<AiFeatureUnavailableException>(async () =>
            await harness.Batch.SubmitAsync(AiFeatureKeys.BulkShopHints, [BatchItem("a")], Token));

        harness.Handler.Requests.ShouldBeEmpty();
        var row = harness.Recorder.Rows.Single();
        row.Outcome.ShouldBe(AiCallOutcome.Disabled);
        row.Mode.ShouldBe(AiExecutionMode.Batch);
        row.ItemCount.ShouldBe(1);
    }

    [Fact]
    public async Task AFailedBatch_IsRerunOnTheBatchRoutesFallback_RecordedAsFallbackBatchRows()
    {
        var options = AiOptionScenarios.Build(AiOptionScenarios.Overridden);
        using var harness = new AiRoutingHarness(options, store: new StubAiConfigStore(), answer: request => BatchAnswer(request, "{\"status\":\"failed\"}"));

        var id = await harness.Batch.SubmitAsync(AiFeatureKeys.BulkTranslate, [BatchItem("a")], Token);
        var status = await harness.Batch.GetStatusAsync(id, Token);

        status.State.ShouldBe(AiBatchState.Completed);
        var chats = harness.Handler.Requests.Where(r => r.Uri.AbsolutePath.EndsWith("/chat/completions", StringComparison.Ordinal)).Select(AiRoutingHarness.ModelOf);
        chats.ShouldBe(["vendor/bulk-fallback"]);
        var fallbackRow = harness.Recorder.Rows.Single(r => r.Tier == AiCallTier.Fallback);
        fallbackRow.FeatureKey.ShouldBe(AiFeatureKeys.BulkTranslate);
        fallbackRow.Mode.ShouldBe(AiExecutionMode.Batch);
        fallbackRow.RequestedModel.ShouldBe("vendor/bulk-fallback");
        harness.Recorder.Batches.Single().FeatureKey.ShouldBe(AiFeatureKeys.BulkTranslate);
    }
}

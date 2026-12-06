using FridgeFork.Application.Tests.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Application.Translation.Ai.Routing.Testing;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Domain.Ai;
using FridgeFork.Infrastructure.Ai.Fake;
using Microsoft.Extensions.Logging.Abstractions;

namespace FridgeFork.Application.Tests.Translation.Routing;

/// <summary>The model tester over the offline fake (no HTTP) and over throwing stub clients.</summary>
public sealed class AiModelTesterTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static AiModelConfig Model(string slug = "vendor/tested-model") =>
        new(Guid.NewGuid(), "OpenRouter", slug, slug, true, AiModelSource.Added, 200_000, ["text", "image"], ["structured_outputs"], null, null, null, null, false, true, false, DateTimeOffset.UnixEpoch, null, []);

    private static FakeGeminiClient Fake() => new(TranslationGlossary.Default, NullLogger<FakeGeminiClient>.Instance);

    private static AiModelTester Tester(IStructuredAiClient client, IAiModelTestStore? store = null) =>
        new(client, TranslationGlossary.Default, TimeProvider.System, NullLoggerFactory.Instance, store);

    public static TheoryData<string> TestableFeatures()
    {
        var data = new TheoryData<string>();
        foreach (var feature in AiFeatureCatalog.All.Where(f => f.Canary != AiCanaryKind.None))
        {
            data.Add(feature.Key);
        }

        return data;
    }

    private sealed class ThrowingClient(Func<AiClientException> create) : IStructuredAiClient
    {
        public Task<AiJsonResponse> GenerateJsonAsync(AiJsonRequest request, CancellationToken cancellationToken = default) => throw create();
    }

    private sealed class MemoryTestStore : IAiModelTestStore
    {
        public List<AiModelTestRun> Runs { get; } = [];

        public Task AddAsync(AiModelTestRun run, CancellationToken cancellationToken = default)
        {
            Runs.Add(run);
            return Task.CompletedTask;
        }

        public Task<AiModelTestRun?> GetLatestPassingAsync(Guid modelId, string featureKey, DateTimeOffset since, CancellationToken cancellationToken = default) =>
            Task.FromResult<AiModelTestRun?>(null);

        public Task<IReadOnlyList<AiModelTestRun>> ListForModelAsync(Guid modelId, int take, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AiModelTestRun>>(Runs);
    }

    [Theory]
    [MemberData(nameof(TestableFeatures))]
    public async Task EveryTestableFeature_PassesThroughTheFake(string featureKey)
    {
        var result = await Tester(Fake()).RunAsync(Model(), featureKey, null, Token);

        result.Passed.ShouldBeTrue($"{featureKey}: {result.ErrorCode} {result.ErrorDetail}");
        result.ErrorCode.ShouldBeNull();
        result.FeatureKey.ShouldBe(featureKey);
        result.ModelSlug.ShouldBe("vendor/tested-model");
    }

    [Fact]
    public async Task WebRecipeSearch_IsNotTestable()
    {
        var result = await Tester(Fake()).RunAsync(Model(), AiFeatureKeys.WebRecipeSearch, null, Token);

        result.Passed.ShouldBeFalse();
        result.ErrorCode.ShouldBe(AiModelTestCodes.FeatureNotTestable);
    }

    [Fact]
    public async Task AnUnknownFeature_Throws()
    {
        await Should.ThrowAsync<ArgumentOutOfRangeException>(async () => await Tester(Fake()).RunAsync(Model(), "no-such-feature", null, Token));
    }

    [Fact]
    public async Task ATranslationTest_ReportsAnIngredientAccuracy()
    {
        var result = await Tester(Fake()).RunAsync(Model(), AiFeatureKeys.TranslateProducts, null, Token);

        result.Passed.ShouldBeTrue();
        result.IngredientAccuracy.ShouldNotBeNull();
        result.IngredientAccuracy.Value.ShouldBeInRange(0d, 1d);
    }

    [Theory]
    [InlineData(503, "http-503")]
    [InlineData(429, "http-429")]
    [InlineData(404, "http-404")]
    public async Task AnHttpFailure_IsAResultWithAnHttpCode_NotAnException(int status, string code)
    {
        var client = new ThrowingClient(() => new AiClientException("boom") { StatusCode = status });

        var result = await Tester(client).RunAsync(Model(), AiFeatureKeys.ClassifyProducts, null, Token);

        result.Passed.ShouldBeFalse();
        result.ErrorCode.ShouldBe(code);
    }

    [Fact]
    public async Task ATimeout_BecomesTheTimeoutCode()
    {
        var client = new ThrowingClient(() => new AiClientException("The AI call exceeded its time budget."));

        var result = await Tester(client).RunAsync(Model(), AiFeatureKeys.ClassifyProducts, null, Token);

        result.ErrorCode.ShouldBe(AiModelTestCodes.Timeout);
    }

    [Fact]
    public async Task AnExhaustedBudget_BecomesTheBudgetCode()
    {
        var client = new ThrowingClient(() => new AiBudgetExceededException("daily cap"));

        var result = await Tester(client).RunAsync(Model(), AiFeatureKeys.ClassifyProducts, null, Token);

        result.ErrorCode.ShouldBe(AiModelTestCodes.BudgetExceeded);
    }

    [Fact]
    public async Task TheKillSwitch_BecomesTheUnavailableCode()
    {
        var client = new ThrowingClient(() => new AiFeatureUnavailableException("AI is switched off"));

        var result = await Tester(client).RunAsync(Model(), AiFeatureKeys.ClassifyProducts, null, Token);

        result.ErrorCode.ShouldBe(AiModelTestCodes.Unavailable);
    }

    [Fact]
    public async Task AnInvalidAnswer_BecomesAValidationFailure()
    {
        var client = new ScriptedAiClient((_, _) => AiTestDoubles.Completed("{\"nope\":1}"));

        var result = await Tester(client).RunAsync(Model(), AiFeatureKeys.ClassifyProducts, null, Token);

        result.Passed.ShouldBeFalse();
        result.ErrorCode.ShouldBe(AiModelTestCodes.ValidationFailed);
    }

    [Fact]
    public async Task EveryRequest_IsPinnedToTheTestedModel_WithTheTestTierAndTheFeatureKey()
    {
        var client = new ScriptedAiClient((_, _) => AiTestDoubles.Completed("{\"nope\":1}"));

        await Tester(client).RunAsync(Model("vendor/pinned"), AiFeatureKeys.ClassifyProducts, null, Token);

        client.Requests.ShouldNotBeEmpty();
        client.Requests.ShouldAllBe(r => r.Tier == AiModelTier.Test
            && r.ModelOverride != null
            && r.ModelOverride.Slug == "vendor/pinned"
            && r.ModelOverride.FeatureKey == AiFeatureKeys.ClassifyProducts);
    }

    [Fact]
    public async Task ABatchFeature_IsTestedOnTheBaseSlug_WithoutTheBatchSuffix()
    {
        var client = new ScriptedAiClient((_, _) => AiTestDoubles.Completed("{\"nope\":1}"));

        var result = await Tester(client).RunAsync(Model("vendor/bulk:batch"), AiFeatureKeys.BulkTranslate, null, Token);

        result.ModelSlug.ShouldBe("vendor/bulk:batch");
        client.Requests.ShouldAllBe(r => r.ModelOverride!.Slug == "vendor/bulk");
    }

    [Fact]
    public async Task TheRun_IsStored_WithTheActor()
    {
        var store = new MemoryTestStore();
        var actor = Guid.NewGuid();
        var model = Model();

        var result = await Tester(Fake(), store).RunAsync(model, AiFeatureKeys.ClassifyProducts, actor, Token);

        var run = store.Runs.Single();
        result.RunId.ShouldBe(run.Id);
        run.ModelId.ShouldBe(model.Id);
        run.FeatureKey.ShouldBe(AiFeatureKeys.ClassifyProducts);
        run.ActorId.ShouldBe(actor);
        run.Passed.ShouldBeTrue();
    }

    [Fact]
    public async Task WithNoStore_TheRunIdIsNull_AndTheResultIsStillReturned()
    {
        var result = await Tester(Fake()).RunAsync(Model(), AiFeatureKeys.ClassifyProducts, null, Token);

        result.RunId.ShouldBeNull();
        result.Passed.ShouldBeTrue();
    }

    // The canary picture and the scorer -------------------------------------------------------------------------------------

    [Fact]
    public void TheCanaryImage_IsAValidPng_WithCorrectChunkChecksums()
    {
        var bytes = AiCanaryImage.Bytes.ToArray();

        AiCanaryImage.ContentType.ShouldBe("image/png");
        bytes.Take(8).ShouldBe([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var offset = 8;
        var chunks = new List<string>();
        while (offset < bytes.Length)
        {
            var length = (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];
            var type = System.Text.Encoding.ASCII.GetString(bytes, offset + 4, 4);
            var crcStored = (uint)((bytes[offset + 8 + length] << 24) | (bytes[offset + 9 + length] << 16) | (bytes[offset + 10 + length] << 8) | bytes[offset + 11 + length]);
            Crc32(bytes.AsSpan(offset + 4, 4 + length)).ShouldBe(crcStored, $"CRC of {type}");
            chunks.Add(type);
            offset += 12 + length;
        }

        offset.ShouldBe(bytes.Length);
        chunks[0].ShouldBe("IHDR");
        chunks.ShouldContain("IDAT");
        chunks[^1].ShouldBe("IEND");
        var width = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
        var height = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
        (width, height).ShouldBe((240, 160));
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }

    [Theory]
    [InlineData("tomatoes", "tomatoes", 1d)]
    [InlineData("Tomatoes ", " tomatoes", 1d)]
    [InlineData("sunflower oil", "oil", 0.5d)]
    [InlineData("oil", "sunflower oil", 0.5d)]
    [InlineData("onion", "garlic", 0d)]
    [InlineData("auringonkukkaöljy", "auringonkukkaoljy", 1d)]
    [InlineData("kurkut", "KURKUT", 1d)]
    [InlineData("tomaatit", "", 0d)]
    public void AiIngredientAccuracy_Match(string expected, string actual, double score) =>
        AiIngredientAccuracy.Match(expected, actual).ShouldBe(score);

    [Fact]
    public void AiIngredientAccuracy_Score_AveragesInOrder_AndMissingNamesAreMisses()
    {
        string[] expected = ["tomatoes", "cucumbers", "onion", "parsley"];

        AiIngredientAccuracy.Score(expected, ["tomatoes", "cucumbers", "onion", "parsley"]).ShouldBe(1d);
        AiIngredientAccuracy.Score(expected, ["tomatoes", "cucumbers"]).ShouldBe(0.5d);
        AiIngredientAccuracy.Score(expected, ["cucumbers", "tomatoes", "onion", "parsley"]).ShouldBe(0.5d);
        AiIngredientAccuracy.Score(expected, ["tomatoes", "cucumbers", "onions", "parsley"]).ShouldBe(0.875d);
        AiIngredientAccuracy.Score([], ["anything"]).ShouldBe(1d);
        AiIngredientAccuracy.Score(expected, []).ShouldBe(0d);
    }

    [Fact]
    public void AiIngredientAccuracy_Normalize_FoldsCaseAccentsAndPunctuation()
    {
        AiIngredientAccuracy.Normalize("  Crème-Fraîche, 20%! ").ShouldBe("creme fraiche 20");
        AiIngredientAccuracy.Normalize(null).ShouldBe(string.Empty);
        AiIngredientAccuracy.Normalize("Äiti Ö").ShouldBe("aiti o");
    }

    // The sync adapter -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SyncBatchAdapter_AnswersABatchAtOnce_AndCollectsFailuresPerItem()
    {
        var client = new ScriptedAiClient((_, call) => call == 2
            ? throw new AiClientException("bad item")
            : AiTestDoubles.Completed("{\"text\":\"ok\"}"));
        var adapter = new SyncBatchAdapter(client);
        var schema = AiSchema.ObjectOf(new AiSchemaProperty("text", AiSchema.Text(10)));
        var requests = new[] { "a", "b", "c" }.Select(id => new AiBatchRequestItem(id, new AiJsonRequest(AiTask.ClassifyProducts, "s", "u", schema, 100))).ToArray();

        var id = await adapter.SubmitAsync(requests, Token);
        var status = await adapter.GetStatusAsync(id, Token);
        var results = await adapter.GetResultsAsync(id, Token);

        status.State.ShouldBe(AiBatchState.Completed);
        (status.Total, status.Completed, status.Failed).ShouldBe((3, 2, 1));
        results.Items.Single(i => i.CustomId == "b").Response.ShouldBeNull();
        results.Items.Count(i => i.Response is not null).ShouldBe(2);

        await adapter.DeleteAsync(id, Token);
        (await adapter.GetStatusAsync(id, Token)).State.ShouldBe(AiBatchState.Failed);
        await Should.ThrowAsync<AiClientException>(async () => await adapter.GetResultsAsync(id, Token));
    }

    [Fact]
    public async Task SyncBatchAdapter_LetsTheKillSwitchThrough()
    {
        var client = new ThrowingClient(() => new AiFeatureUnavailableException("off"));
        var adapter = new SyncBatchAdapter(client);
        var schema = AiSchema.ObjectOf(new AiSchemaProperty("text", AiSchema.Text(10)));

        await Should.ThrowAsync<AiFeatureUnavailableException>(async () =>
            await adapter.SubmitAsync([new AiBatchRequestItem("a", new AiJsonRequest(AiTask.ClassifyProducts, "s", "u", schema, 100))], Token));
    }
}

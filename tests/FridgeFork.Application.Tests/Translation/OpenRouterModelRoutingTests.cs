using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Wire;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Fake;
using FridgeFork.Infrastructure.Ai.OpenRouter;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Application.Tests.Translation;

/// <summary>
/// The default OpenRouter model routing: Gemma is primary for every task, <c>openai/gpt-6-luna-pro</c> is the one-shot
/// fallback. Pure and offline: no HTTP, no real AI call.
/// </summary>
public sealed class OpenRouterModelRoutingTests
{
    private const string Gemma = "google/gemma-4-31b-it";
    private const string GemmaBatch = "google/gemma-4-31b-it:batch";
    private const string LunaBatch = "openai/gpt-6-luna-pro:batch";
    private const string Luna = "openai/gpt-6-luna-pro";

    private static readonly AiSchema SingleTextSchema =
        AiSchema.ObjectOf(new AiSchemaProperty("text", AiSchema.Text(100)));

    private static AiJsonRequest TextRequest(AiTask task = AiTask.ClassifyProducts) =>
        new(task, "system instruction", "{\"products\":[]}", SingleTextSchema, 1_000);

    // 1. Default routing ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(AiTask.TranslateRecipes)]
    [InlineData(AiTask.TranslateProducts)]
    [InlineData(AiTask.ClassifyRecipes)]
    [InlineData(AiTask.ClassifyProducts)]
    [InlineData(AiTask.ClassifyProductDiets)]
    [InlineData(AiTask.ClassifyRecipeDiets)]
    public void ModelFor_EveryTask_DefaultsToGemma(AiTask task)
    {
        new OpenRouterOptions().ModelFor(task).ShouldBe(Gemma);
    }

    [Fact]
    public void Defaults_InstantClassificationWebSearchAreGemma_BulkIsLunaBatch_BulkFallbackIsGemma_AndFallbackIsLuna()
    {
        var options = new OpenRouterOptions();

        options.InstantModel.ShouldBe(Gemma);
        options.ClassificationModel.ShouldBe(Gemma);
        options.WebSearchModel.ShouldBe(Gemma);
        options.BulkModel.ShouldBe(LunaBatch);
        options.EffectiveBulkModel.ShouldBe(LunaBatch);
        options.BulkFallbackModel.ShouldBe(Gemma);
        options.FallbackModel.ShouldBe(Luna);
    }

    [Fact]
    public void ModelFor_HonoursPerTaskOverrides()
    {
        var options = new OpenRouterOptions { InstantModel = "vendor/translate-x", ClassificationModel = "vendor/classify-x" };

        options.ModelFor(AiTask.TranslateRecipes).ShouldBe("vendor/translate-x");
        options.ModelFor(AiTask.TranslateProducts).ShouldBe("vendor/translate-x");
        options.ModelFor(AiTask.ClassifyRecipeDiets).ShouldBe("vendor/classify-x");
    }

    [Fact]
    public void Defaults_BindFromAnEmptyConfiguration_ToTheSameRouting()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        var options = new AiOptions();
        configuration.GetSection(AiOptions.SectionName).Bind(options);

        options.OpenRouter.ModelFor(AiTask.ClassifyRecipes).ShouldBe(Gemma);
        options.OpenRouter.EffectiveBulkModel.ShouldBe(LunaBatch);
        options.OpenRouter.BulkFallbackModel.ShouldBe(Gemma);
        options.OpenRouter.FallbackModel.ShouldBe(Luna);
    }

    // 2. Temperature is decided per request on the model used --------------------------------------------------------

    [Fact]
    public void BuildChat_OnGemma_IncludesTemperature()
    {
        var options = new OpenRouterOptions();

        var body = OpenRouterRequestBuilder.BuildChat(TextRequest(), options, Gemma);

        body["model"]!.GetValue<string>().ShouldBe(Gemma);
        body["temperature"].ShouldNotBeNull();
        body["temperature"]!.GetValue<double>().ShouldBe(options.Temperature);
    }

    [Fact]
    public void BuildChat_OnLunaFallback_OmitsTemperature()
    {
        var body = OpenRouterRequestBuilder.BuildChat(TextRequest(), new OpenRouterOptions(), Luna);

        body["model"]!.GetValue<string>().ShouldBe(Luna);
        body.ContainsKey("temperature").ShouldBeFalse();
    }

    [Theory]
    [InlineData("openai/gpt-6-luna-pro", false)]
    [InlineData("openai/gpt-6", false)]
    [InlineData("OpenAI/GPT-6-Mini", false)]
    [InlineData("google/gemma-4-31b-it", true)]
    [InlineData("openai/gpt-5", true)]
    public void BuildChat_TemperatureFollowsTheOmitPrefixes(string model, bool expectTemperature)
    {
        var body = OpenRouterRequestBuilder.BuildChat(TextRequest(), new OpenRouterOptions(), model);

        body.ContainsKey("temperature").ShouldBe(expectTemperature);
    }

    [Fact]
    public void BuildChat_SameRequest_DiffersOnlyByTemperatureAndModelBetweenPrimaryAndFallback()
    {
        var options = new OpenRouterOptions();

        var gemma = OpenRouterRequestBuilder.BuildChat(TextRequest(), options, Gemma);
        var luna = OpenRouterRequestBuilder.BuildChat(TextRequest(), options, Luna);

        gemma.Remove("temperature");
        gemma["model"] = Luna;
        gemma.ToJsonString().ShouldBe(luna.ToJsonString());
    }

    // 3. Batch submit uses the configured :batch slug ----------------------------------------------------------------

    [Fact]
    public void BuildBatchSubmit_UsesTheDefaultBatchSlug_ExactlyAsConfigured()
    {
        var submit = OpenRouterRequestBuilder.BuildBatchSubmit([new AiBatchRequestItem("a-1", TextRequest())], new OpenRouterOptions());

        submit["model"]!.GetValue<string>().ShouldBe(LunaBatch);
        submit["endpoint"]!.GetValue<string>().ShouldBe(OpenRouterRequestBuilder.ChatEndpoint);
        submit["completion_window"]!.GetValue<string>().ShouldBe("24h");
    }

    [Fact]
    public void BuildBatchSubmit_UsesAConfiguredBatchSlug_NotTheInstantModel()
    {
        var options = new OpenRouterOptions { BulkModel = "vendor/other-model:batch" };

        var submit = OpenRouterRequestBuilder.BuildBatchSubmit([new AiBatchRequestItem("a-1", TextRequest())], options);

        submit["model"]!.GetValue<string>().ShouldBe("vendor/other-model:batch");
    }

    [Fact]
    public void BuildBatchSubmit_PutsRoutingFieldsBeforeRequests_AndKeepsModelOutOfEachItemBody()
    {
        var submit = OpenRouterRequestBuilder.BuildBatchSubmit(
            [new AiBatchRequestItem("a-1", TextRequest()), new AiBatchRequestItem("a-2", TextRequest())],
            new OpenRouterOptions());

        submit.Select(pair => pair.Key).ToArray().ShouldBe(["endpoint", "model", "completion_window", "requests"]);
        var requests = submit["requests"]!.AsArray();
        requests.Count.ShouldBe(2);
        foreach (var item in requests)
        {
            item!["body"]!.AsObject().ContainsKey("model").ShouldBeFalse();
        }
    }

    [Fact]
    public void BuildBatchSubmit_Bodies_OmitTemperature_ForTheDefaultLunaBatchSlug()
    {
        var submit = OpenRouterRequestBuilder.BuildBatchSubmit([new AiBatchRequestItem("a-1", TextRequest())], new OpenRouterOptions());

        submit["requests"]![0]!["body"]!.AsObject().ContainsKey("temperature").ShouldBeFalse();
    }

    [Fact]
    public void BuildBatchSubmit_Bodies_CarryTemperature_WhenBulkModelIsOverriddenToAGemmaLikeSlug()
    {
        var options = new OpenRouterOptions { BulkModel = GemmaBatch };

        var submit = OpenRouterRequestBuilder.BuildBatchSubmit([new AiBatchRequestItem("a-1", TextRequest())], options);

        var body = submit["requests"]![0]!["body"]!.AsObject();
        body["temperature"]!.GetValue<double>().ShouldBe(options.Temperature);
    }

    [Fact]
    public void BuildBatchSubmit_Bodies_OmitTemperature_WhenTheBatchSlugIsAGpt6Model()
    {
        var options = new OpenRouterOptions { BulkModel = Luna + ":batch" };

        var submit = OpenRouterRequestBuilder.BuildBatchSubmit([new AiBatchRequestItem("a-1", TextRequest())], options);

        submit["requests"]![0]!["body"]!.AsObject().ContainsKey("temperature").ShouldBeFalse();
    }

    // 4. The fake serves the fallback after a simulated primary failure ----------------------------------------------

    private static FakeGeminiClient FakeClient(FakePrimaryFailure failure)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Ai:Fake:PrimaryFailure"] = failure.ToString() })
            .Build();
        var provider = new ServiceCollection().AddAi(configuration).BuildServiceProvider();
        return provider.GetRequiredService<FakeGeminiClient>();
    }

    private static AiJsonRequest ProductClassificationRequest() =>
        new(
            AiTask.ClassifyProducts,
            "system instruction",
            AiJson.Serialize(new ProductClassificationInputPayload([new ProductClassificationItemPayload("p1", "Tomato")])),
            AiResponseSchemas.ProductClassification(1),
            1_000);

    [Fact]
    public async Task Fake_WithNoFailure_ServesTheGemmaPrimary_AndNeverTheFallback()
    {
        var client = FakeClient(FakePrimaryFailure.None);

        var response = await client.GenerateJsonAsync(ProductClassificationRequest(), TestContext.Current.CancellationToken);

        AiSchemaValidator.Validate(response.Json, AiResponseSchemas.ProductClassification(1)).ShouldBeNull();
        client.LastServedModel.ShouldBe(Gemma);
        client.FallbackCallCount.ShouldBe(0);
        client.CallCount.ShouldBe(1);
    }

    [Theory]
    [InlineData(FakePrimaryFailure.ProviderError)]
    [InlineData(FakePrimaryFailure.InvalidOutput)]
    public async Task Fake_WhenThePrimaryFails_ServesTheLunaFallbackOnce(FakePrimaryFailure failure)
    {
        var client = FakeClient(failure);

        var response = await client.GenerateJsonAsync(ProductClassificationRequest(), TestContext.Current.CancellationToken);

        AiSchemaValidator.Validate(response.Json, AiResponseSchemas.ProductClassification(1)).ShouldBeNull();
        client.LastServedModel.ShouldBe(Luna);
        client.FallbackCallCount.ShouldBe(1);
        client.CallCount.ShouldBe(1);
    }

    [Theory]
    [InlineData(AiTask.ClassifyRecipes)]
    [InlineData(AiTask.ClassifyProducts)]
    [InlineData(AiTask.ClassifyProductDiets)]
    [InlineData(AiTask.ClassifyRecipeDiets)]
    public void Fake_ProviderError_IsSimulatedForEveryTaskWhosePrimaryDiffersFromTheFallback(AiTask task)
    {
        var options = new OpenRouterOptions();

        AiModelFallback.HasFallback(options.ModelFor(task), options.FallbackModel).ShouldBeTrue();
    }

    [Fact]
    public async Task Fake_WhenPrimaryEqualsTheFallback_FailureIsNotSimulated()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ai:Fake:PrimaryFailure"] = nameof(FakePrimaryFailure.ProviderError),
                ["Ai:OpenRouter:ClassificationModel"] = Luna,
            })
            .Build();
        using var provider = new ServiceCollection().AddAi(configuration).BuildServiceProvider();
        var client = provider.GetRequiredService<FakeGeminiClient>();

        await client.GenerateJsonAsync(ProductClassificationRequest(), TestContext.Current.CancellationToken);

        client.LastServedModel.ShouldBe(Luna);
        client.FallbackCallCount.ShouldBe(0);
    }

    // 5. AiOptionsValidator accepts the new defaults -----------------------------------------------------------------

    [Fact]
    public void Validator_AcceptsTheNewDefaults_WithOpenRouterAndAKey()
    {
        var options = new AiOptions { Provider = AiProvider.OpenRouter };
        options.OpenRouter.ApiKey = "test-key-not-a-secret";

        var result = new AiOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeFalse(result.FailureMessage);
    }

    [Fact]
    public void Validator_AcceptsTheDefaults_WithTheFakeProvider()
    {
        new AiOptionsValidator().Validate(null, new AiOptions()).Failed.ShouldBeFalse();
    }

    [Fact]
    public void Validator_RejectsAnInvalidBulkFallbackModelSlug()
    {
        var options = new AiOptions { Provider = AiProvider.OpenRouter };
        options.OpenRouter.ApiKey = "test-key-not-a-secret";
        options.OpenRouter.BulkFallbackModel = "not a slug";

        var result = new AiOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("Ai:OpenRouter:BulkFallbackModel");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validator_AcceptsAnEmptyBulkFallbackModel(string value)
    {
        var options = new AiOptions { Provider = AiProvider.OpenRouter };
        options.OpenRouter.ApiKey = "test-key-not-a-secret";
        options.OpenRouter.BulkFallbackModel = value;

        new AiOptionsValidator().Validate(null, options).Failed.ShouldBeFalse();
    }

    [Fact]
    public void Validator_OpenRouterWithoutAKey_StillFails()
    {
        var result = new AiOptionsValidator().Validate(null, new AiOptions { Provider = AiProvider.OpenRouter });

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain("Ai:OpenRouter:ApiKey");
    }

    [Theory]
    [InlineData("BulkModel", "gemma-4-31b-it:batch")]
    [InlineData("InstantModel", "not a slug")]
    [InlineData("ClassificationModel", "")]
    [InlineData("WebSearchModel", "/gemma")]
    [InlineData("FallbackModel", "openai/")]
    public void Validator_RejectsAMalformedModelSlug(string setting, string value)
    {
        var options = new AiOptions { Provider = AiProvider.OpenRouter };
        options.OpenRouter.ApiKey = "test-key-not-a-secret";
        typeof(OpenRouterOptions).GetProperty(setting)!.SetValue(options.OpenRouter, value);

        var result = new AiOptionsValidator().Validate(null, options);

        result.Failed.ShouldBeTrue();
        result.FailureMessage.ShouldContain($"Ai:OpenRouter:{setting}");
    }

    [Fact]
    public void ChatBody_SerializesToValidJson_WithoutTheApiKeyOrAnyPlugins()
    {
        var body = OpenRouterRequestBuilder.BuildChat(TextRequest(), new OpenRouterOptions { ApiKey = "sk-secret" }, Gemma);

        var json = Encoding.UTF8.GetString(OpenRouterRequestBuilder.Serialize(body));

        using var _ = JsonDocument.Parse(json);
        json.ShouldNotContain("sk-secret");
        body.ContainsKey("plugins").ShouldBeFalse();
        body.ContainsKey("tools").ShouldBeFalse();
    }
}

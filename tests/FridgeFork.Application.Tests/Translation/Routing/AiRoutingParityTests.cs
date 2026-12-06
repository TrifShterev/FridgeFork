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
/// The seed-parity guarantee of the AI router: seeding the managed configuration from the EFFECTIVE options and resolving it
/// gives, for every task, exactly what the legacy option-driven clients used (models, fallback, timeouts, retries, temperature,
/// token caps, request flags). Pure and offline.
/// </summary>
public sealed class AiRoutingParityTests
{
    private const string Gemma = "google/gemma-4-31b-it";
    private const string Luna = "openai/gpt-6-luna-pro";
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static AiRoute Resolve(OpenRouterOptions options, string featureKey) =>
        AiRouteResolver.Resolve(AiConfigSeeder.Build(options, Now), featureKey) ?? throw new InvalidOperationException(featureKey);

    private static string? LegacyFallback(OpenRouterOptions options, AiTask task)
    {
        var fallback = options.FallbackFor(task);
        return string.IsNullOrWhiteSpace(fallback) || string.Equals(fallback, options.ModelFor(task), StringComparison.OrdinalIgnoreCase) ? null : fallback;
    }

    private static bool Sends(OpenRouterOptions options, string slug) =>
        !options.OmitTemperatureForModelPrefixes.Any(prefix => slug.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static bool NoReasoning(OpenRouterOptions options, string slug) =>
        options.VisionDisableReasoningForModelPrefixes.Any(prefix => slug.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private static TimeSpan HalfBudget(TimeSpan total, TimeSpan attempt) => TimeSpan.FromTicks(Math.Min(total.Ticks, Math.Max(total.Ticks / 2, attempt.Ticks)));

    public static TheoryData<string, AiTask> ScenarioTasks()
    {
        var data = new TheoryData<string, AiTask>();
        foreach (var scenario in new[] { AiOptionScenarios.Defaults, AiOptionScenarios.Overridden, AiOptionScenarios.BlankFallbacks })
        {
            foreach (var task in Enum.GetValues<AiTask>())
            {
                data.Add(scenario, task);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ScenarioTasks))]
    public void EveryTask_ResolvesLikeTheLegacyOptions(string scenario, AiTask task)
    {
        var options = AiOptionScenarios.Build(scenario);
        var route = Resolve(options, AiFeatureCatalog.ForTask(task).Key);
        var vision = task == AiTask.DetectFridgeProducts;
        var userRecipe = task == AiTask.TranslateUserRecipe;

        route.Primary.Slug.ShouldBe(options.ModelFor(task));
        route.Fallback?.Slug.ShouldBe(LegacyFallback(options, task));
        (route.Fallback is null).ShouldBe(LegacyFallback(options, task) is null);
        route.Mode.ShouldBe(AiExecutionMode.Sync);
        route.Enabled.ShouldBeTrue();
        route.AiEnabled.ShouldBeTrue();
        route.Existing.ShouldBeTrue();

        var attempt = vision ? options.Vision.AttemptTimeout : userRecipe ? options.UserRecipe.AttemptTimeout : options.AttemptTimeout;
        var total = vision ? options.Vision.TotalTimeout : userRecipe ? options.UserRecipe.TotalTimeout : options.TotalTimeout;
        route.AttemptTimeout.ShouldBe(attempt);
        if (vision || userRecipe)
        {
            route.OverallBudget.ShouldBe(total);
            route.CallTimeout.ShouldBe(HalfBudget(total, attempt));
        }
        else
        {
            route.OverallBudget.ShouldBeNull();
            route.CallTimeout.ShouldBe(total);
        }

        route.MaxRetries.ShouldBe(options.MaxRetryAttempts);
        route.TransientRetries.ShouldBe(vision ? Math.Max(1, options.Vision.TransientRetries) : options.MaxRetryAttempts);
        route.Temperature.ShouldBe(vision ? 0d : options.Temperature);
        route.MaxOutputTokens.ShouldBe(options.MaxOutputTokens);
        route.StructuredOutputs.ShouldBe(options.StructuredOutputs);
        route.ImageFirst.ShouldBe(vision && options.VisionImageFirst);
        route.DataCollectionDeny.ShouldBe(vision);
        route.NeedsImage.ShouldBe(vision);
        route.UserFacing.ShouldBe(vision || userRecipe);

        route.Primary.SendsTemperature.ShouldBe(Sends(options, route.Primary.Slug));
        route.Primary.DisableReasoning.ShouldBe(NoReasoning(options, route.Primary.Slug));
        if (route.Fallback is { } fallback)
        {
            fallback.SendsTemperature.ShouldBe(Sends(options, fallback.Slug));
            fallback.DisableReasoning.ShouldBe(NoReasoning(options, fallback.Slug));
        }
    }

    [Theory]
    [InlineData(AiFeatureKeys.BulkTranslate)]
    [InlineData(AiFeatureKeys.BulkShopHints)]
    public void BatchRoutes_FollowTheBulkOptions_InEveryScenario(string featureKey)
    {
        foreach (var scenario in new[] { AiOptionScenarios.Defaults, AiOptionScenarios.Overridden, AiOptionScenarios.BlankFallbacks })
        {
            var options = AiOptionScenarios.Build(scenario);
            var route = Resolve(options, featureKey);

            route.Mode.ShouldBe(AiExecutionMode.Batch, scenario);
            route.Primary.Slug.ShouldBe(options.EffectiveBulkModel, scenario);
            var expectedFallback = string.IsNullOrWhiteSpace(options.BulkFallbackModel)
                || string.Equals(options.BulkFallbackModel, options.EffectiveBulkModel, StringComparison.OrdinalIgnoreCase)
                    ? null
                    : options.BulkFallbackModel;
            route.Fallback?.Slug.ShouldBe(expectedFallback, scenario);
            (route.Fallback is null).ShouldBe(expectedFallback is null, scenario);
            route.MaxOutputTokens.ShouldBe(options.BulkMaxOutputTokens, scenario);
            route.CallTimeout.ShouldBe(options.TotalTimeout, scenario);
            route.AttemptTimeout.ShouldBe(options.AttemptTimeout, scenario);
            route.Enabled.ShouldBeTrue(scenario);
            route.Primary.SendsTemperature.ShouldBe(Sends(options, options.EffectiveBulkModel), scenario);
        }
    }

    [Theory]
    [InlineData(AiOptionScenarios.Defaults)]
    [InlineData(AiOptionScenarios.Overridden)]
    public void WebRecipeSearch_IsSeededDisabled_WithTheWebSearchModels(string scenario)
    {
        var options = AiOptionScenarios.Build(scenario);
        var route = Resolve(options, AiFeatureKeys.WebRecipeSearch);

        route.Enabled.ShouldBeFalse();
        route.IsAvailable.ShouldBeFalse();
        route.Primary.Slug.ShouldBe(options.WebSearchModel);
        route.Fallback?.Slug.ShouldBe(options.FallbackModel);
    }

    [Fact]
    public void SeededDefaults_AreTheDocumentedModels()
    {
        var options = new OpenRouterOptions();
        foreach (var key in new[]
        {
            AiFeatureKeys.TranslateRecipes, AiFeatureKeys.TranslateProducts, AiFeatureKeys.TranslateUserRecipe, AiFeatureKeys.ClassifyRecipes,
            AiFeatureKeys.ClassifyProducts, AiFeatureKeys.ClassifyProductDiets, AiFeatureKeys.ClassifyRecipeDiets, AiFeatureKeys.PickRecipePhoto,
            AiFeatureKeys.StructureRecipes, AiFeatureKeys.DraftShopHints,
        })
        {
            var route = Resolve(options, key);
            route.Primary.Slug.ShouldBe(Gemma, key);
            route.Fallback!.Slug.ShouldBe(Luna, key);
        }

        var vision = Resolve(options, AiFeatureKeys.DetectFridgeProducts);
        vision.Primary.Slug.ShouldBe("google/gemini-3.5-flash-lite");
        vision.Fallback!.Slug.ShouldBe(Gemma);
        vision.Temperature.ShouldBe(0d);

        foreach (var key in new[] { AiFeatureKeys.BulkTranslate, AiFeatureKeys.BulkShopHints })
        {
            var route = Resolve(options, key);
            route.Primary.Slug.ShouldBe("openai/gpt-6-luna-pro:batch", key);
            route.Fallback!.Slug.ShouldBe(Gemma, key);
        }
    }

    [Fact]
    public void SeededDefaults_FlagLunaAndGeminiWithoutTemperature_AndGemmaWith()
    {
        var snapshot = AiConfigSeeder.Build(new OpenRouterOptions(), Now);

        snapshot.Models.Single(m => m.Slug == Gemma).SendsTemperature.ShouldBeTrue();
        snapshot.Models.Single(m => m.Slug == Luna).SendsTemperature.ShouldBeFalse();
        snapshot.Models.Single(m => m.Slug == "google/gemini-3.5-flash-lite").SendsTemperature.ShouldBeFalse();
        snapshot.Models.Single(m => m.Slug == Luna).DisableReasoning.ShouldBeTrue();
        snapshot.Models.Single(m => m.Slug == "google/gemini-3.5-flash-lite").DisableReasoning.ShouldBeFalse();
        snapshot.Models.Single(m => m.Slug == "openai/gpt-6-luna-pro:batch").BatchCapable.ShouldBeTrue();
        snapshot.Models.ShouldAllBe(m => m.Source == AiModelSource.Seeded && m.Enabled);
        snapshot.Routes.ShouldAllBe(r => r.Existing);
        snapshot.ConfigVersion.ShouldBe(1);
        snapshot.Routes.Count.ShouldBe(AiFeatureKeys.All.Count);
    }

    [Theory]
    [MemberData(nameof(ScenarioTasks))]
    public void RequestBody_FromTheRoute_EqualsTheOptionsOverload(string scenario, AiTask task)
    {
        var options = AiOptionScenarios.Build(scenario);
        var route = Resolve(options, AiFeatureCatalog.ForTask(task).Key);
        var request = AiRoutingHarness.TextRequest(task);

        foreach (var model in new[] { route.Primary, route.Fallback }.OfType<AiRouteModel>())
        {
            var fromRoute = OpenRouterRequestBuilder.BuildChat(request, route, model).ToJsonString();
            var fromOptions = OpenRouterRequestBuilder.BuildChat(request, options, model.Slug).ToJsonString();
            fromRoute.ShouldBe(fromOptions);

            var body = JsonNode.Parse(fromRoute)!;
            body["model"]!.GetValue<string>().ShouldBe(model.Slug);
            (body["temperature"] is null).ShouldBe(!Sends(options, model.Slug));
            (body["reasoning"] is null).ShouldBe(!(task == AiTask.DetectFridgeProducts && NoReasoning(options, model.Slug)));
            (body["provider"]?["data_collection"] is null).ShouldBe(task != AiTask.DetectFridgeProducts);
            body["max_tokens"]!.GetValue<int>().ShouldBe(Math.Min(1_000, options.MaxOutputTokens));
            body["response_format"]!["type"]!.GetValue<string>().ShouldBe(options.StructuredOutputs ? "json_schema" : "json_object");
        }
    }

    [Theory]
    [InlineData(AiOptionScenarios.Defaults)]
    [InlineData(AiOptionScenarios.Overridden)]
    public void BatchSubmitBody_FromTheRoute_EqualsTheOptionsOverload(string scenario)
    {
        var options = AiOptionScenarios.Build(scenario);
        var items = new[] { new AiBatchRequestItem("a", AiRoutingHarness.TextRequest(AiTask.TranslateRecipes)), new AiBatchRequestItem("b", AiRoutingHarness.TextRequest(AiTask.TranslateRecipes)) };
        var route = Resolve(options, AiFeatureKeys.BulkTranslate);

        var fromRoute = OpenRouterRequestBuilder.BuildBatchSubmit(items, route).ToJsonString();
        var fromOptions = OpenRouterRequestBuilder.BuildBatchSubmit(items, options).ToJsonString();

        fromRoute.ShouldBe(fromOptions);
        JsonNode.Parse(fromRoute)!["model"]!.GetValue<string>().ShouldBe(options.EffectiveBulkModel);
    }

    [Theory]
    [InlineData(AiOptionScenarios.Defaults)]
    [InlineData(AiOptionScenarios.Overridden)]
    [InlineData(AiOptionScenarios.BlankFallbacks)]
    public async Task ClientsOverTheOptionsAndOverTheManagedStore_SendByteIdenticalBodies(string scenario)
    {
        var tasks = Enum.GetValues<AiTask>();

        // Every answer is schema-invalid, so each task also reaches its fallback model (when it has one).
        static HttpResponseMessage Invalid(StubRequest _) => StubHttpHandler.Json(AiRoutingHarness.Envelope("{\"nope\":1}"));

        var legacyOptions = new AiOptions { Provider = AiProvider.OpenRouter, OpenRouter = AiOptionScenarios.Build(scenario) };
        legacyOptions.OpenRouter.ApiKey = AiRoutingHarness.Key;
        var legacyHandler = new StubHttpHandler(Invalid);
        var legacy = new OpenRouterClient(
            new StubHttpClientFactory(legacyHandler),
            Microsoft.Extensions.Options.Options.Create(legacyOptions),
            TimeProvider.System,
            new RecordingLogger<OpenRouterClient>());
        using var managed = new AiRoutingHarness(AiOptionScenarios.Build(scenario), Invalid, store: new StubAiConfigStore());

        foreach (var task in tasks)
        {
            var request = AiRoutingHarness.TextRequest(task);
            await legacy.GenerateJsonAsync(request, Token);
            await managed.Client.GenerateJsonAsync(request, Token);
        }

        managed.Store!.SeedCalls.ShouldBe(1);
        managed.Handler.Requests.Count.ShouldBe(legacyHandler.Requests.Count);
        legacyHandler.Requests.Count.ShouldBeGreaterThanOrEqualTo(tasks.Length);
        for (var i = 0; i < legacyHandler.Requests.Count; i++)
        {
            managed.Handler.Requests[i].Body.ShouldBe(legacyHandler.Requests[i].Body, $"request {i} ({scenario})");
        }
    }

    [Theory]
    [InlineData(AiOptionScenarios.Defaults)]
    [InlineData(AiOptionScenarios.Overridden)]
    [InlineData(AiOptionScenarios.BlankFallbacks)]
    public void DescribeDrift_IsEmpty_AgainstItsOwnSeed(string scenario)
    {
        var options = AiOptionScenarios.Build(scenario);

        AiConfigSeeder.DescribeDrift(options, AiConfigSeeder.Build(options, Now)).ShouldBeEmpty();
    }

    [Fact]
    public void DescribeDrift_NamesTheFeaturesWhoseModelsChanged()
    {
        var seed = AiConfigSeeder.Build(new OpenRouterOptions(), Now);

        var drift = AiConfigSeeder.DescribeDrift(new OpenRouterOptions { VisionModel = "vendor/new-vision" }, seed);

        drift.Count.ShouldBe(1);
        drift[0].ShouldStartWith(AiFeatureKeys.DetectFridgeProducts + ":");
    }
}

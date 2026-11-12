using FridgeFork.Application.Translation.Ai;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.OpenRouter;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FridgeFork.Application.Tests.Translation;

/// <summary>
/// The vision task's own routing: model, fallback, options validation, its time budget and its transient retry.
/// Pure and offline. <c>AiCallBudget</c> is internal to Infrastructure, so it is reached by reflection.
/// </summary>
public sealed class OpenRouterVisionRoutingTests
{
    private const string Primary = "google/gemini-3.5-flash-lite";
    private const string Fallback = "google/gemma-4-31b-it";
    private const string Luna = "openai/gpt-6-luna-pro";

    private static readonly Type CallBudget = typeof(OpenRouterClient).Assembly.GetType("FridgeFork.Infrastructure.Ai.AiCallBudget", throwOnError: true)!;

    private static bool IsUserFacing(AiTask task) =>
        (bool)CallBudget.GetMethod("IsUserFacing")!.Invoke(null, new object[] { task })!;

    private static TimeSpan TotalFor(AiTask task, OpenRouterOptions router) =>
        (TimeSpan)CallBudget.GetMethod("TotalFor")!.Invoke(null, new object[] { task, router })!;

    private static AiOptions Configured(Action<OpenRouterOptions>? edit = null)
    {
        var options = new AiOptions { Provider = AiProvider.OpenRouter };
        options.OpenRouter.ApiKey = "test-key-not-a-secret";
        edit?.Invoke(options.OpenRouter);
        return options;
    }

    private static FailureResult Validate(AiOptions options)
    {
        var result = new AiOptionsValidator().Validate(null, options);
        return new FailureResult(result.Failed, result.FailureMessage ?? string.Empty);
    }

    private sealed record FailureResult(bool Failed, string Message);

    // 1. Defaults and per-task routing ---------------------------------------------------------------------------------

    [Fact]
    public void Defaults_VisionIsFlashLite_WithGemmaFallback_TextFirst_AndTheReasoningPrefixes()
    {
        var router = new OpenRouterOptions();

        router.VisionModel.ShouldBe(Primary);
        router.VisionFallbackModel.ShouldBe(Fallback);
        router.VisionImageFirst.ShouldBeFalse();
        router.VisionDisableReasoningForModelPrefixes.ShouldBe(["qwen/", "openai/gpt-6"]);
    }

    [Fact]
    public void Defaults_VisionTimeouts_AreTwentyPerAttempt_FortyFiveTotal_OneRetry()
    {
        var vision = new OpenRouterOptions().Vision;

        vision.AttemptTimeout.ShouldBe(TimeSpan.FromSeconds(20));
        vision.TotalTimeout.ShouldBe(TimeSpan.FromSeconds(45));
        vision.TransientRetries.ShouldBe(1);
    }

    [Fact]
    public void ModelFor_DetectFridgeProducts_IsTheVisionModel()
    {
        new OpenRouterOptions().ModelFor(AiTask.DetectFridgeProducts).ShouldBe(Primary);
        new OpenRouterOptions { VisionModel = "vendor/vision-x" }.ModelFor(AiTask.DetectFridgeProducts).ShouldBe("vendor/vision-x");
    }

    [Fact]
    public void FallbackFor_DetectFridgeProducts_IsTheVisionFallback()
    {
        new OpenRouterOptions().FallbackFor(AiTask.DetectFridgeProducts).ShouldBe(Fallback);
    }

    [Theory]
    [InlineData(AiTask.TranslateRecipes)]
    [InlineData(AiTask.ClassifyProducts)]
    [InlineData(AiTask.TranslateUserRecipe)]
    [InlineData(AiTask.PickRecipePhoto)]
    [InlineData(AiTask.StructureRecipes)]
    public void FallbackFor_EveryOtherTask_StillUsesTheTextFallback(AiTask task)
    {
        new OpenRouterOptions().FallbackFor(task).ShouldBe(Luna);
    }

    [Fact]
    public void VisionFallbackModel_EmptyOrEqualToThePrimary_MeansNoFallback()
    {
        HasFallbackFor(new OpenRouterOptions { VisionFallbackModel = string.Empty }).ShouldBeFalse();
        HasFallbackFor(new OpenRouterOptions { VisionFallbackModel = Primary }).ShouldBeFalse();
        HasFallbackFor(new OpenRouterOptions { VisionFallbackModel = "  " }).ShouldBeFalse();
        HasFallbackFor(new OpenRouterOptions()).ShouldBeTrue();

        static bool HasFallbackFor(OpenRouterOptions router) =>
            AiModelFallback.HasFallback(router.ModelFor(AiTask.DetectFridgeProducts), router.FallbackFor(AiTask.DetectFridgeProducts));
    }

    // 2. Time budget and retries ---------------------------------------------------------------------------------------

    [Fact]
    public void AiCallBudget_TreatsTheVisionTaskAsUserFacing()
    {
        IsUserFacing(AiTask.DetectFridgeProducts).ShouldBeTrue();
        IsUserFacing(AiTask.TranslateUserRecipe).ShouldBeTrue();
        IsUserFacing(AiTask.ClassifyProducts).ShouldBeFalse();
    }

    [Fact]
    public void AiCallBudget_VisionTotalIsFortyFiveSeconds_AndTheUserRecipeTotalIsItsOwn()
    {
        var router = new OpenRouterOptions();

        TotalFor(AiTask.DetectFridgeProducts, router).ShouldBe(TimeSpan.FromSeconds(45));
        TotalFor(AiTask.TranslateUserRecipe, router).ShouldBe(router.UserRecipe.TotalTimeout);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(0, 1)]
    public void VisionRetryPolicy_UsesTransientRetries_WithAFloorOfOne(int configured, int expected)
    {
        var router = new OpenRouterOptions { Vision = new VisionTimeoutOptions { TransientRetries = configured } };

        OpenRouterRetryPolicy.CreateVisionOptions(router).MaxRetryAttempts.ShouldBe(expected);
    }

    // 3. Options validation --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validator_AcceptsAnEmptyVisionFallbackModel(string fallback)
    {
        var result = Validate(Configured(router => router.VisionFallbackModel = fallback));

        result.Failed.ShouldBeFalse(result.Message);
    }

    [Theory]
    [InlineData("gemma-4-31b-it")]
    [InlineData("not a slug")]
    [InlineData("/gemma")]
    [InlineData("openai/")]
    [InlineData("")]
    public void Validator_RejectsAMalformedVisionModel(string slug)
    {
        var result = Validate(Configured(router => router.VisionModel = slug));

        result.Failed.ShouldBeTrue();
        result.Message.ShouldContain("Ai:OpenRouter:VisionModel");
    }

    [Theory]
    [InlineData("not a slug")]
    [InlineData("openai/")]
    [InlineData("/flash")]
    public void Validator_RejectsAMalformedVisionFallbackModel(string slug)
    {
        var result = Validate(Configured(router => router.VisionFallbackModel = slug));

        result.Failed.ShouldBeTrue();
        result.Message.ShouldContain("Ai:OpenRouter:VisionFallbackModel");
    }

    [Fact]
    public void Validator_AcceptsTheDefaults()
    {
        Validate(Configured()).Failed.ShouldBeFalse();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(300)]
    public void Validator_RejectsAVisionAttemptTimeoutOutOfRange(int seconds)
    {
        var result = Validate(Configured(router => router.Vision = new VisionTimeoutOptions { AttemptTimeout = TimeSpan.FromSeconds(seconds) }));

        result.Failed.ShouldBeTrue();
        result.Message.ShouldContain("Vision");
    }

    [Fact]
    public void Validator_RejectsAVisionTotalBelowTheAttemptTimeout()
    {
        var result = Validate(Configured(router => router.Vision = new VisionTimeoutOptions
        {
            AttemptTimeout = TimeSpan.FromSeconds(20),
            TotalTimeout = TimeSpan.FromSeconds(10),
        }));

        result.Failed.ShouldBeTrue();
        result.Message.ShouldContain("Vision:TotalTimeout");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void Validator_RejectsTransientRetriesOutOfRange(int retries)
    {
        var result = Validate(Configured(router => router.Vision = new VisionTimeoutOptions { TransientRetries = retries }));

        result.Failed.ShouldBeTrue();
        result.Message.ShouldContain("Vision:TransientRetries");
    }

    [Fact]
    public void Validator_RejectsAMissingVisionBlock()
    {
        var result = Validate(Configured(router => router.Vision = null!));

        result.Failed.ShouldBeTrue();
        result.Message.ShouldContain("Vision");
    }

    [Fact]
    public void Validator_AcceptsTheBoundaryValues()
    {
        var result = Validate(Configured(router => router.Vision = new VisionTimeoutOptions
        {
            AttemptTimeout = TimeSpan.FromSeconds(2),
            TotalTimeout = TimeSpan.FromSeconds(2),
            TransientRetries = 5,
        }));

        result.Failed.ShouldBeFalse(result.Message);
    }

    [Fact]
    public void Binding_FromConfiguration_ReadsTheVisionSection()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ai:OpenRouter:VisionModel"] = "vendor/vision-x",
                ["Ai:OpenRouter:VisionFallbackModel"] = string.Empty,
                ["Ai:OpenRouter:VisionImageFirst"] = "true",
                ["Ai:OpenRouter:Vision:TotalTimeout"] = "00:00:40",
                ["Ai:OpenRouter:Vision:TransientRetries"] = "2",
            })
            .Build();
        var options = new AiOptions();
        configuration.GetSection(AiOptions.SectionName).Bind(options);

        options.OpenRouter.VisionModel.ShouldBe("vendor/vision-x");
        options.OpenRouter.VisionFallbackModel.ShouldBe(string.Empty);
        options.OpenRouter.VisionImageFirst.ShouldBeTrue();
        options.OpenRouter.Vision.TotalTimeout.ShouldBe(TimeSpan.FromSeconds(40));
        options.OpenRouter.Vision.TransientRetries.ShouldBe(2);
    }

    [Fact]
    public void Di_ResolvesTheVisionService_WithTheConfiguredFallbackEmpty()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Ai:OpenRouter:VisionFallbackModel"] = string.Empty })
            .Build();
        using var provider = new ServiceCollection().AddAi(configuration).BuildServiceProvider();

        provider.GetRequiredService<IOptions<AiOptions>>().Value.OpenRouter.VisionFallbackModel.ShouldBe(string.Empty);
        provider.GetRequiredService<FridgeFork.Application.Vision.IFridgeVisionService>().ShouldNotBeNull();
    }
}

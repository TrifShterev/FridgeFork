using FluentValidation;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Application.Translation.Allergens;
using FridgeFork.Application.Translation.ShopHints;
using FridgeFork.Application.Vision;
using FridgeFork.Domain.Ai;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FridgeFork.Application.Translation.Ai.Routing.Testing;

/// <summary>The outcome of one model test. <c>RunId</c> is the stored <c>AiModelTestRun</c> (null when no store is registered).</summary>
public sealed record AiModelTestResult(
    Guid? RunId,
    string FeatureKey,
    string ModelSlug,
    bool Passed,
    string? ErrorCode,
    string? ErrorDetail,
    int LatencyMs,
    int PromptTokens,
    int CompletionTokens,
    decimal CostUsd,
    double? IngredientAccuracy,
    DateTimeOffset CreatedAt);

/// <summary>Stable error codes of a failed test.</summary>
public static class AiModelTestCodes
{
    public const string FeatureUnknown = "feature-unknown";
    public const string FeatureNotTestable = "feature-not-testable";
    public const string ValidationFailed = "validation-failed";
    public const string Timeout = "timeout";
    public const string ProviderError = "provider-error";
    public const string BudgetExceeded = "budget-exceeded";
    public const string Unavailable = "ai-unavailable";
    public const string UnsupportedLanguage = "unsupported-language";
}

/// <summary>
/// Runs a feature's canary on exactly one model and records the result. Implemented in Application over the real client path.
/// </summary>
public interface IAiModelTester
{
    /// <summary>
    /// Runs the canary of <paramref name="featureKey"/> on <paramref name="model"/>: no fallback, usage recorded as tier Test, the
    /// feature's own prompts, schema and output validators decide pass or fail. A failure is a result, not an exception; only
    /// cancellation and an unknown feature throw. The result is also stored (<see cref="IAiModelTestStore"/>) when one is registered.
    /// </summary>
    Task<AiModelTestResult> RunAsync(AiModelConfig model, string featureKey, Guid? actorId, CancellationToken cancellationToken = default);
}

/// <summary>
/// <see cref="IAiModelTester"/> over <see cref="IStructuredAiClient"/>. For each feature it builds the real service (translation,
/// classification, structuring, photo pick, shop hints, vision) on a client that pins every request to the tested model, so
/// the real request builder, schema and validators run.
/// <list type="bullet">
/// <item><b>Batch features</b> (<c>bulk-translate</c>, <c>bulk-shop-hints</c>) are NOT tested through the provider batch API, which can take up to 24 hours.
/// The same planner, prompts, schema and validators run synchronously through <see cref="SyncBatchAdapter"/>, on the model's base slug (a trailing
/// <c>:batch</c> is removed). Whether the provider lists the <c>:batch</c> id is the compatibility checker's rule (discovery), not the test's.</item>
/// <item>The vision canary is a synthetic picture: it proves image input and a schema-valid answer, not recognition quality.</item>
/// <item>The translation canary also reports an advisory ingredient accuracy against the expected English and Finnish names.</item>
/// </list>
/// Scoped (the optional test store is usually scoped).
/// </summary>
public sealed class AiModelTester(
    IStructuredAiClient client,
    TranslationGlossary glossary,
    TimeProvider timeProvider,
    ILoggerFactory? loggerFactory = null,
    IAiModelTestStore? store = null) : IAiModelTester
{
    private const int MaxDetailLength = 500;

    private readonly ILoggerFactory _loggers = loggerFactory ?? NullLoggerFactory.Instance;

    public async Task<AiModelTestResult> RunAsync(AiModelConfig model, string featureKey, Guid? actorId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        var feature = AiFeatureCatalog.Find(featureKey) ?? throw new ArgumentOutOfRangeException(nameof(featureKey), featureKey, "Unknown AI feature key.");

        var started = timeProvider.GetTimestamp();
        var slug = feature.IsBatch && AiCompatibilityChecker.IsBatchSlug(model.Slug)
            ? model.Slug[..^AiCompatibilityChecker.BatchSuffix.Length]
            : model.Slug;
        var pinned = new ModelPinnedClient(
            client,
            new AiModelOverride(slug, model.SendsTemperature, model.DisableReasoning, featureKey),
            new AiRouteModel(model.Id, slug, model.SendsTemperature, model.DisableReasoning, model.PromptPricePerMillionUsd, model.CompletionPricePerMillionUsd, model.RequestPriceUsd));

        string? errorCode = null;
        string? errorDetail = null;
        double? accuracy = null;
        if (feature.Canary == AiCanaryKind.None)
        {
            errorCode = AiModelTestCodes.FeatureNotTestable;
            errorDetail = "This feature is not built, so it has no test.";
        }
        else
        {
            try
            {
                (errorCode, errorDetail, accuracy) = await RunCanaryAsync(feature, pinned, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is AiClientException or FridgeVisionUnavailableException or ValidationException)
            {
                (errorCode, errorDetail) = Describe(ex);
            }
        }

        var elapsed = timeProvider.GetElapsedTime(started);
        var usage = pinned.Usage;
        var run = new AiModelTestRun
        {
            Id = Guid.NewGuid(),
            ModelId = model.Id,
            FeatureKey = featureKey,
            Passed = errorCode is null,
            ErrorCode = errorCode,
            ErrorDetail = errorDetail,
            LatencyMs = (int)Math.Min(int.MaxValue, elapsed.TotalMilliseconds),
            PromptTokens = (int)Math.Min(int.MaxValue, usage.InputTokens),
            CompletionTokens = (int)Math.Min(int.MaxValue, usage.OutputTokens),
            CostUsd = usage.CostUsd ?? 0m,
            IngredientAccuracy = accuracy,
            ActorId = actorId,
            CreatedAt = timeProvider.GetUtcNow(),
        };

        Guid? runId = null;
        if (store is not null)
        {
            try
            {
                await store.AddAsync(run, cancellationToken);
                runId = run.Id;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _loggers.CreateLogger<AiModelTester>().LogWarning(ex, "Storing the AI model test run failed; the result is still returned.");
            }
        }

        return new AiModelTestResult(
            runId,
            featureKey,
            model.Slug,
            run.Passed,
            run.ErrorCode,
            run.ErrorDetail,
            run.LatencyMs,
            run.PromptTokens,
            run.CompletionTokens,
            run.CostUsd,
            run.IngredientAccuracy,
            run.CreatedAt);
    }

    private async Task<(string? Code, string? Detail, double? Accuracy)> RunCanaryAsync(AiFeatureInfo feature, ModelPinnedClient pinned, CancellationToken ct)
    {
        switch (feature.Canary)
        {
            case AiCanaryKind.RecipeTranslation:
                return await TranslateRecipeAsync(feature, pinned, ct);

            case AiCanaryKind.ProductTranslation:
            {
                var request = new ProductTranslationBatchRequest(AiCanaries.Products, [TranslationLanguage.En, TranslationLanguage.Fi]);
                var result = await new TranslationService(pinned, glossary).TranslateProductsAsync(request, ct);
                var failure = CheckComplete(result, request.Targets.Count * request.Products.Count);
                if (failure is not null)
                {
                    return (AiModelTestCodes.ValidationFailed, failure, null);
                }

                var accuracy = Average(
                    Score(AiCanaries.ExpectedIngredientsEn, ProductNames(result.Items, TranslationLanguage.En)),
                    Score(AiCanaries.ExpectedIngredientsFi, ProductNames(result.Items, TranslationLanguage.Fi)));
                return (null, null, accuracy);
            }

            case AiCanaryKind.UserRecipeTranslation:
            {
                var translator = new UserRecipeTranslator(pinned, glossary, _loggers.CreateLogger<UserRecipeTranslator>());
                var result = await translator.TranslateAsync(AiCanaries.UserRecipe, TranslationLanguage.Bg, ct);
                if (result is UserRecipeTranslationResult.Translated { Translations.Count: 2 })
                {
                    return (null, null, null);
                }

                return result switch
                {
                    UserRecipeTranslationResult.Translated => FailureOf("The answer did not hold both target languages."),
                    UserRecipeTranslationResult.UnsupportedLanguage unsupported => (AiModelTestCodes.UnsupportedLanguage, "The model called the Bulgarian canary '" + unsupported.DetectedCode + "'.", null),
                    UserRecipeTranslationResult.Failed failed => FailureOf(failed.Reason),
                    _ => FailureOf("Unknown translation result."),
                };
            }

            case AiCanaryKind.RecipeClassification:
            {
                var result = await new CatalogueClassifier(pinned, glossary).ClassifyRecipesAsync(AiCanaries.RecipesToClassify, ct);
                var failure = CheckComplete(result, AiCanaries.RecipesToClassify.Count);
                return (failure is null ? null : AiModelTestCodes.ValidationFailed, failure, null);
            }

            case AiCanaryKind.ProductClassification:
            {
                var result = await new CatalogueClassifier(pinned, glossary).ClassifyProductsAsync(AiCanaries.ProductsToClassify, ct);
                var failure = CheckComplete(result, AiCanaries.ProductsToClassify.Count);
                return (failure is null ? null : AiModelTestCodes.ValidationFailed, failure, null);
            }

            case AiCanaryKind.ProductDietClassification:
            {
                var result = await new CatalogueClassifier(pinned, glossary).ClassifyProductDietsAsync(AiCanaries.ProductsToClassify, ct);
                var failure = CheckComplete(result, AiCanaries.ProductsToClassify.Count);
                return (failure is null ? null : AiModelTestCodes.ValidationFailed, failure, null);
            }

            case AiCanaryKind.ProductAllergens:
            {
                var result = await new ProductAllergenDrafter(pinned, new SyncBatchAdapter(pinned), _loggers.CreateLogger<ProductAllergenDrafter>())
                    .DraftAsync(AiCanaries.ProductsForAllergens, ct);
                var failure = CheckComplete(result, AiCanaries.ProductsForAllergens.Count);
                return (failure is null ? null : AiModelTestCodes.ValidationFailed, failure, null);
            }

            case AiCanaryKind.RecipeDietClassification:
            {
                var result = await new CatalogueClassifier(pinned, glossary).ClassifyRecipeDietsAsync(AiCanaries.RecipesForDiets, ct);
                var failure = CheckComplete(result, AiCanaries.RecipesForDiets.Count);
                return (failure is null ? null : AiModelTestCodes.ValidationFailed, failure, null);
            }

            case AiCanaryKind.PhotoPick:
            {
                var picker = new RecipePhotoPicker(pinned, _loggers.CreateLogger<RecipePhotoPicker>());
                var picks = await picker.PickAsync([AiCanaries.PhotoPick], ct);
                return picks.Count == 1
                    ? (null, null, null)
                    : (AiModelTestCodes.ValidationFailed, "The model returned no usable pick.", null);
            }

            case AiCanaryKind.Structuring:
            {
                var structurer = new RecipeStructurer(pinned, _loggers.CreateLogger<RecipeStructurer>());
                var result = await structurer.StructureRecipesAsync(AiCanaries.RecipesToStructure, ct);
                var failure = CheckComplete(result, AiCanaries.RecipesToStructure.Count);
                return (failure is null ? null : AiModelTestCodes.ValidationFailed, failure, null);
            }

            case AiCanaryKind.ShopHints:
            {
                var drafter = new ShopHintDrafter(new SyncBatchAdapter(pinned), glossary);
                var ticket = await drafter.SubmitAsync(AiCanaries.ShopHints, ct);
                if (ticket.BatchId is null)
                {
                    return (AiModelTestCodes.ValidationFailed, "Nothing was sent: the canary was rejected as input.", null);
                }

                var poll = await drafter.PollAsync(ticket.BatchId, AiCanaries.ShopHints, ct);
                await drafter.DeleteBatchAsync(ticket.BatchId, ct);
                if (poll.Result is null)
                {
                    return (AiModelTestCodes.ValidationFailed, "The test batch did not complete.", null);
                }

                var failure = CheckComplete(poll.Result, AiCanaries.ShopHints.Products.Count * AiCanaries.ShopHints.Targets.Count);
                return (failure is null ? null : AiModelTestCodes.ValidationFailed, failure, null);
            }

            case AiCanaryKind.Vision:
            {
                var service = new FridgeVisionService(pinned, timeProvider, _loggers.CreateLogger<FridgeVisionService>());
                _ = await service.DetectAsync(new FridgeVisionImage(AiCanaryImage.Bytes, AiCanaryImage.ContentType), ct);
                return (null, null, null);
            }

            default:
                return (AiModelTestCodes.FeatureNotTestable, "This feature has no test.", null);
        }
    }

    private async Task<(string? Code, string? Detail, double? Accuracy)> TranslateRecipeAsync(AiFeatureInfo feature, ModelPinnedClient pinned, CancellationToken ct)
    {
        var request = new RecipeTranslationBatchRequest([AiCanaries.Recipe], [TranslationLanguage.En, TranslationLanguage.Fi]);
        AiBatchResult<TranslatedRecipe>? result;
        if (feature.IsBatch)
        {
            var service = new BatchTranslationService(new SyncBatchAdapter(pinned), glossary);
            var ticket = await service.SubmitRecipesAsync(request, ct);
            if (ticket.BatchId is null)
            {
                return (AiModelTestCodes.ValidationFailed, "Nothing was sent: the canary was rejected as input.", null);
            }

            result = (await service.PollRecipesAsync(ticket.BatchId, request, ct)).Result;
            await service.DeleteBatchAsync(ticket.BatchId, ct);
        }
        else
        {
            result = await new TranslationService(pinned, glossary).TranslateRecipesAsync(request, ct);
        }

        if (result is null)
        {
            return (AiModelTestCodes.ValidationFailed, "The test batch did not complete.", null);
        }

        var failure = CheckComplete(result, request.Targets.Count);
        if (failure is not null)
        {
            return (AiModelTestCodes.ValidationFailed, failure, null);
        }

        var accuracy = Average(
            Score(AiCanaries.ExpectedIngredientsEn, RecipeNames(result.Items, TranslationLanguage.En)),
            Score(AiCanaries.ExpectedIngredientsFi, RecipeNames(result.Items, TranslationLanguage.Fi)));
        return (null, null, accuracy);
    }

    /// <summary>Null when every requested item was accepted; otherwise a plain-text reason.</summary>
    private static string? CheckComplete<T>(AiBatchResult<T> result, int expectedItems)
    {
        if (result.Failures.Count > 0)
        {
            var first = result.Failures[0];
            return Truncate($"{first.Reason}: {first.Detail}");
        }

        return result.Items.Count == expectedItems ? null : $"Expected {expectedItems} items but got {result.Items.Count}.";
    }

    private static double? Score(IReadOnlyList<string> expected, IReadOnlyList<string> actual) =>
        actual.Count == 0 ? null : AiIngredientAccuracy.Score(expected, actual);

    private static double? Average(double? first, double? second) =>
        first is null || second is null ? first ?? second : Math.Round((first.Value + second.Value) / 2d, 3);

    private static IReadOnlyList<string> RecipeNames(IReadOnlyList<TranslatedRecipe> items, TranslationLanguage language) =>
        items.FirstOrDefault(item => item.Language == language)?.Text.IngredientNames ?? [];

    private static IReadOnlyList<string> ProductNames(IReadOnlyList<TranslatedProduct> items, TranslationLanguage language) =>
        AiCanaries.Products
            .Select(source => items.FirstOrDefault(item => item.Language == language && item.Key == source.Key)?.Name ?? string.Empty)
            .ToArray();

    private static (string? Code, string? Detail, double? Accuracy) FailureOf(string reason)
    {
        // The translator turns provider and budget failures into a Failed result with a fixed prefix: keep the code meaningful.
        var code = reason.StartsWith("The AI provider failed", StringComparison.Ordinal) ? AiModelTestCodes.ProviderError
            : reason.StartsWith("The AI budget", StringComparison.Ordinal) ? AiModelTestCodes.BudgetExceeded
            : AiModelTestCodes.ValidationFailed;
        return (code, Truncate(reason), null);
    }

    private static (string Code, string Detail) Describe(Exception ex)
    {
        switch (ex)
        {
            case AiFeatureUnavailableException unavailable:
                return (AiModelTestCodes.Unavailable, Truncate(unavailable.Message));
            case AiBudgetExceededException budget:
                return (AiModelTestCodes.BudgetExceeded, Truncate(budget.Message));
            case AiClientException client when client.StatusCode is { } status:
                return ("http-" + status, Truncate(client.Message));
            case AiClientException client when client.InnerException?.GetType().Name == "TimeoutRejectedException" || client.Message.Contains("time budget", StringComparison.OrdinalIgnoreCase):
                return (AiModelTestCodes.Timeout, Truncate(client.Message));
            case AiClientException client:
                return (AiModelTestCodes.ProviderError, Truncate(client.Message));
            case FridgeVisionUnavailableException vision when vision.InnerException is AiClientException inner:
                return Describe(inner);
            default:
                return (AiModelTestCodes.ValidationFailed, Truncate(ex.Message));
        }
    }

    private static string Truncate(string text)
    {
        var clean = new string(text.Where(ch => !char.IsControl(ch) || ch == ' ').ToArray());
        return clean.Length <= MaxDetailLength ? clean : clean[..MaxDetailLength];
    }
}

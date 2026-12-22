using FridgeFork.Application.Translation.Ai.Routing;

namespace FridgeFork.Application.Translation.Nutrition;

/// <summary>
/// The dish-type and yield-group classifiers with every call pinned to ONE model, to compare its labels with those of the routed model.
/// The calls follow the model-test path (<c>ModelPinnedClient</c>): no fallback, recorded in <c>AiCallLogs</c> as tier Test under
/// <c>classify-dish-types</c> / <c>classify-yield-groups</c>. No route or model setting is read for the model choice or changed.
/// The batch methods (Submit/Poll) run synchronously, in memory, on the same model; no provider batch is created.
/// A provider failure throws <c>AiClientException</c> from <c>ClassifyAsync</c>, because there is no fallback model.
/// </summary>
/// <param name="ModelSlug">The slug as the model catalogue has it.</param>
/// <param name="DishTypes">The pinned dish-type classifier.</param>
/// <param name="YieldGroups">The pinned yield-group classifier.</param>
/// <param name="PriceModel">The catalogue's request flags and stored prices of the model.</param>
public sealed record PinnedLabelClassifiers(
    string ModelSlug,
    IDishTypeClassifier DishTypes,
    IYieldGroupClassifier YieldGroups,
    AiRouteModel PriceModel)
{
    /// <summary>
    /// The estimated USD cost of <paramref name="calls"/> calls with these token totals, or null when the catalogue stores no price
    /// for the model. Reasoning tokens are billed as completion tokens, so include them in <paramref name="completionTokens"/>.
    /// </summary>
    public decimal? EstimateCostUsd(long promptTokens, long completionTokens, int calls = 1) =>
        AiCostEstimator.Estimate(
            promptTokens,
            completionTokens,
            PriceModel.PromptPricePerMillionUsd,
            PriceModel.CompletionPricePerMillionUsd,
            PriceModel.RequestPriceUsd,
            calls);
}

/// <summary>Builds label classifiers pinned to a model of the AI model catalogue.</summary>
public interface ILabelClassifierPinning
{
    /// <summary>
    /// The classifiers pinned to <paramref name="modelSlug"/>. Sends nothing.
    /// </summary>
    /// <exception cref="ArgumentException">The slug is blank, is a <c>:batch</c> id, or is not in the model catalogue.</exception>
    Task<PinnedLabelClassifiers> CreateAsync(string modelSlug, CancellationToken cancellationToken = default);
}

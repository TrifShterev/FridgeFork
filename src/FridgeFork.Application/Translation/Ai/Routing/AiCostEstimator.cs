namespace FridgeFork.Application.Translation.Ai.Routing;

/// <summary>
/// Estimates the cost of a call from a model's stored prices, for when the provider's response has no <c>usage.cost</c>.
/// The result is flagged <c>CostEstimated</c> in the usage log. Prices are USD per million tokens.
/// </summary>
public static class AiCostEstimator
{
    /// <summary>The estimate, or null when the model has no stored price at all.</summary>
    public static decimal? Estimate(
        long promptTokens,
        long completionTokens,
        decimal? promptPricePerMillionUsd,
        decimal? completionPricePerMillionUsd,
        decimal? requestPriceUsd,
        int requests = 1)
    {
        if (promptPricePerMillionUsd is null && completionPricePerMillionUsd is null && requestPriceUsd is null)
        {
            return null;
        }

        var cost = ((promptTokens * (promptPricePerMillionUsd ?? 0m)) + (completionTokens * (completionPricePerMillionUsd ?? 0m))) / 1_000_000m;
        cost += (requestPriceUsd ?? 0m) * requests;
        return Math.Round(cost, 8);
    }

    public static decimal? Estimate(AiRouteModel model, AiUsage usage) =>
        Estimate(
            usage.InputTokens,
            usage.OutputTokens,
            model.PromptPricePerMillionUsd,
            model.CompletionPricePerMillionUsd,
            model.RequestPriceUsd,
            Math.Max(1, usage.Calls));
}

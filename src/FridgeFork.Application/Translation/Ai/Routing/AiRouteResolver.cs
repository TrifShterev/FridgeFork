using FridgeFork.Domain.Ai;

namespace FridgeFork.Application.Translation.Ai.Routing;

/// <summary>
/// Turns a configuration snapshot into <see cref="AiRoute"/>s. Pure: the same snapshot always gives the same routes, so the
/// seed-parity guarantee ("every task resolves exactly as before the router existed") can be tested without a database.
/// </summary>
public static class AiRouteResolver
{
    /// <summary>Resolves one feature, or null when the snapshot has no route row for it.</summary>
    public static AiRoute? Resolve(AiConfigSnapshot snapshot, string featureKey)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var route = snapshot.Routes.FirstOrDefault(r => string.Equals(r.FeatureKey, featureKey, StringComparison.Ordinal));
        if (route is null)
        {
            return null;
        }

        var models = snapshot.Models.ToDictionary(model => model.Id);
        return Resolve(snapshot.Settings, route, models, AiFeatureCatalog.Find(featureKey));
    }

    /// <summary>Resolves every route in the snapshot, keyed by feature key. Routes whose primary model is missing are skipped.</summary>
    public static IReadOnlyDictionary<string, AiRoute> ResolveAll(AiConfigSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var models = snapshot.Models.ToDictionary(model => model.Id);
        var result = new Dictionary<string, AiRoute>(StringComparer.Ordinal);
        foreach (var route in snapshot.Routes)
        {
            if (Resolve(snapshot.Settings, route, models, AiFeatureCatalog.Find(route.FeatureKey)) is { } resolved)
            {
                result[route.FeatureKey] = resolved;
            }
        }

        return result;
    }

    private static AiRoute? Resolve(
        AiGlobalSettings settings,
        AiFeatureRouteConfig route,
        IReadOnlyDictionary<Guid, AiModelConfig> models,
        AiFeatureInfo? feature)
    {
        if (!models.TryGetValue(route.PrimaryModelId, out var primaryModel))
        {
            return null;
        }

        var primary = ToRouteModel(primaryModel);
        AiRouteModel? fallback = null;
        if (route.FallbackModelId is { } fallbackId
            && models.TryGetValue(fallbackId, out var fallbackModel)
            && fallbackModel.Enabled
            && !string.Equals(fallbackModel.Slug, primary.Slug, StringComparison.OrdinalIgnoreCase))
        {
            fallback = ToRouteModel(fallbackModel);
        }

        var userFacing = feature?.UserFacing ?? false;
        var attempt = route.AttemptTimeout ?? settings.AttemptTimeout;
        var total = route.TotalTimeout ?? settings.TotalTimeout;

        // User-facing features: the total is ONE budget for primary plus fallback, and a single model call (retries included)
        // may use at most half of it, so a hung primary still leaves the fallback time. Others: the total bounds one call.
        var callTimeout = userFacing
            ? TimeSpan.FromTicks(Math.Min(total.Ticks, Math.Max(total.Ticks / 2, attempt.Ticks)))
            : total;

        var maxRetries = route.MaxRetries ?? settings.MaxRetryAttempts;
        var transientRetries = route.TransientRetries ?? maxRetries;
        var batch = route.Mode == AiExecutionMode.Batch;

        return new AiRoute(
            route.FeatureKey,
            route.Mode,
            route.Enabled,
            settings.AiEnabled,
            primary,
            fallback,
            attempt,
            callTimeout,
            userFacing ? total : null,
            maxRetries,
            transientRetries,
            route.Temperature ?? settings.Temperature,
            route.MaxOutputTokens ?? (batch ? settings.BulkMaxOutputTokens : settings.MaxOutputTokens),
            settings.StructuredOutputs && route.StructuredOutputs,
            route.ImageFirst,
            route.DataCollectionDeny,
            route.Existing,
            userFacing,
            feature?.NeedsImage ?? false);
    }

    private static AiRouteModel ToRouteModel(AiModelConfig model) => new(
        model.Id,
        model.Slug,
        model.SendsTemperature,
        model.DisableReasoning,
        model.PromptPricePerMillionUsd,
        model.CompletionPricePerMillionUsd,
        model.RequestPriceUsd);
}

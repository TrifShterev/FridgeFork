using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Ai;

namespace FridgeFork.Infrastructure.Ai.Routing;

/// <summary>
/// Builds the AI configuration from the EFFECTIVE <see cref="OpenRouterOptions"/> (defaults plus whatever user-secrets or
/// environment overrides the host has), so that after seeding every task resolves exactly as it did before the router existed.
/// <para>
/// <see cref="OpenRouterOptions.ModelFor"/>, <see cref="OpenRouterOptions.FallbackFor"/> and <see cref="OpenRouterOptions.EffectiveBulkModel"/>
/// are used here and nowhere else: they are the seed source. Per-model flags (<c>SendsTemperature</c>, <c>DisableReasoning</c>) come from
/// today's prefix lists. Every route is <c>Existing</c> and every model <c>Seeded</c>./// </para>
/// Pure: the same options give the same snapshot (apart from the new ids and the timestamp).
/// </summary>
public static class AiConfigSeeder
{
    public const string ProviderName = "OpenRouter";

    /// <summary>The seed snapshot (ConfigVersion 1).</summary>
    public static AiConfigSnapshot Build(OpenRouterOptions options, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(options);

        var visionSlugs = new[] { options.VisionModel, options.VisionFallbackModel };
        var models = new Dictionary<string, AiModelConfig>(StringComparer.Ordinal);

        Guid? ModelId(string? slug)
        {
            if (string.IsNullOrWhiteSpace(slug))
            {
                return null;
            }

            if (!models.TryGetValue(slug, out var model))
            {
                var flags = ModelFlags(options, slug);
                var isVision = visionSlugs.Contains(slug, StringComparer.Ordinal);
                model = new AiModelConfig(
                    Guid.NewGuid(),
                    ProviderName,
                    slug,
                    DisplayNameOf(slug),
                    true,
                    AiModelSource.Seeded,
                    null,
                    isVision ? ["text", "image"] : [],
                    [],
                    null,
                    null,
                    null,
                    null,
                    AiCompatibilityChecker.IsBatchSlug(slug),
                    flags.SendsTemperature,
                    flags.DisableReasoning,
                    now,
                    null,
                    []);
                models[slug] = model;
            }

            return model.Id;
        }

        var routes = new List<AiFeatureRouteConfig>();
        foreach (var feature in AiFeatureCatalog.All)
        {
            var (primary, fallback) = SlugsOf(options, feature);
            var primaryId = ModelId(primary)!.Value;
            var fallbackId = AiModelFallback.HasFallback(primary, fallback) ? ModelId(fallback) : null;
            routes.Add(RouteOf(options, feature, primaryId, fallbackId, now));
        }

        return new AiConfigSnapshot(SettingsOf(options), [.. models.Values], routes, 1, now, now);
    }

    /// <summary>The global settings that equal the options.</summary>
    public static AiGlobalSettings SettingsOf(OpenRouterOptions options) => new(
        AiEnabled: true,
        options.RequestsPerMinute,
        options.MaxRequestsPerDay,
        options.MaxRetryAttempts,
        options.RetryBaseDelay,
        options.MaxRetryDelay,
        options.AttemptTimeout,
        options.TotalTimeout,
        options.Temperature,
        options.MaxOutputTokens,
        options.BulkMaxOutputTokens,
        options.StructuredOutputs);

    /// <summary>
    /// The request flags of a model slug as the prefix lists decide them today: temperature is left out for
    /// <c>OmitTemperatureForModelPrefixes</c>, reasoning is switched off for <c>VisionDisableReasoningForModelPrefixes</c>.
    /// </summary>
    public static AiRouteModel ModelFlags(OpenRouterOptions options, string slug)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(slug);
        return new AiRouteModel(
            null,
            slug,
            !options.OmitTemperatureForModelPrefixes.Any(prefix => slug.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)),
            options.VisionDisableReasoningForModelPrefixes.Any(prefix => slug.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// Routes for catalog features that a managed snapshot has no row for (a feature added after the database was seeded), built from
    /// the options exactly like the seed. Only models that already exist in the snapshot are used (matched by slug); a feature whose
    /// primary model is not stored is skipped, never invented. Pure: no DB or AI call.
    /// </summary>
    public static IReadOnlyList<AiFeatureRouteConfig> MissingRoutes(OpenRouterOptions options, AiConfigSnapshot managed, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(managed);
        var bySlug = managed.Models.GroupBy(m => m.Slug, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        var missing = new List<AiFeatureRouteConfig>();
        foreach (var feature in AiFeatureCatalog.All)
        {
            if (!feature.CanBeEnabled || managed.Routes.Any(r => r.FeatureKey == feature.Key))
            {
                continue;
            }

            var (primary, fallback) = SlugsOf(options, feature);
            if (!bySlug.TryGetValue(primary, out var primaryId))
            {
                continue;
            }

            Guid? fallbackId = AiModelFallback.HasFallback(primary, fallback) && fallback is not null && bySlug.TryGetValue(fallback, out var fid) ? fid : null;
            missing.Add(RouteOf(options, feature, primaryId, fallbackId, now));
        }

        return missing;
    }

    /// <summary>The route the options give a feature, resolved like the router does (used by the static provider and the legacy builder overloads).</summary>
    public static AiRoute RouteFor(OpenRouterOptions options, AiFeatureInfo feature)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(feature);
        var snapshot = Build(options, DateTimeOffset.UnixEpoch);
        return AiRouteResolver.Resolve(snapshot, feature.Key)
            ?? throw new InvalidOperationException($"The seed has no route for '{feature.Key}'.");
    }

    /// <summary>Plain-text differences between the options and a managed snapshot (primary and fallback slugs per feature); empty when equal.</summary>
    public static IReadOnlyList<string> DescribeDrift(OpenRouterOptions options, AiConfigSnapshot managed)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(managed);
        var models = managed.Models.ToDictionary(model => model.Id);
        var drift = new List<string>();
        foreach (var feature in AiFeatureCatalog.All)
        {
            var route = managed.Routes.FirstOrDefault(r => r.FeatureKey == feature.Key);
            if (route is null)
            {
                continue;
            }

            var (primary, fallback) = SlugsOf(options, feature);
            var managedPrimary = models.GetValueOrDefault(route.PrimaryModelId)?.Slug;
            var managedFallback = route.FallbackModelId is { } id ? models.GetValueOrDefault(id)?.Slug : null;
            var configFallback = AiModelFallback.HasFallback(primary, fallback) ? fallback : null;
            if (!string.Equals(primary, managedPrimary, StringComparison.Ordinal)
                || !string.Equals(configFallback, managedFallback, StringComparison.Ordinal))
            {
                drift.Add($"{feature.Key}: configuration {primary} -> {configFallback ?? "(none)"}, managed {managedPrimary} -> {managedFallback ?? "(none)"}");
            }
        }

        return drift;
    }

    private static (string Primary, string? Fallback) SlugsOf(OpenRouterOptions options, AiFeatureInfo feature)
    {
        if (feature.Key == NutritionAiFeatureKeys.BulkVerifyServings)
        {
            return (options.ServingsVerifierBulkModel, null);
        }

        if (feature.IsBatch)
        {
            return (options.EffectiveBulkModel, options.BulkFallbackModel);
        }

        return (options.ModelFor(feature.Task!.Value), options.FallbackFor(feature.Task.Value));
    }

    private static AiFeatureRouteConfig RouteOf(OpenRouterOptions options, AiFeatureInfo feature, Guid primaryId, Guid? fallbackId, DateTimeOffset now)
    {
        TimeSpan? attempt = null;
        TimeSpan? total = null;
        int? transientRetries = null;
        double? temperature = null;
        var imageFirst = false;
        var dataCollectionDeny = false;

        switch (feature.Key)
        {
            case AiFeatureKeys.TranslateUserRecipe:
                attempt = options.UserRecipe.AttemptTimeout;
                total = options.UserRecipe.TotalTimeout;
                break;
            case AiFeatureKeys.DetectFridgeProducts:
                attempt = options.Vision.AttemptTimeout;
                total = options.Vision.TotalTimeout;
                transientRetries = Math.Max(1, options.Vision.TransientRetries);
                temperature = 0d; // detection should be repeatable
                imageFirst = options.VisionImageFirst;
                dataCollectionDeny = true; // fridge photos are personal data
                break;
        }

        return new AiFeatureRouteConfig(
            Guid.NewGuid(),
            feature.Key,
            feature.Mode,
            feature.CanBeEnabled,
            primaryId,
            fallbackId,
            attempt,
            total,
            null,
            transientRetries,
            temperature,
            null,
            options.StructuredOutputs,
            imageFirst,
            dataCollectionDeny,
            true,
            now,
            null,
            []);
    }

    private static string DisplayNameOf(string slug)
    {
        var slash = slug.LastIndexOf('/');
        return slash >= 0 && slash < slug.Length - 1 ? slug[(slash + 1)..] : slug;
    }
}

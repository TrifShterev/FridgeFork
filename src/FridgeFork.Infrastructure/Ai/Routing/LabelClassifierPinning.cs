using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Application.Translation.Ai.Routing.Testing;
using FridgeFork.Application.Translation.Nutrition;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Ai.Routing;

/// <summary>
/// <see cref="ILabelClassifierPinning"/> over <see cref="ModelPinnedClient"/>, taking the model's flags and prices from the catalogue
/// exactly as <see cref="AiModelTester"/> does. The catalogue is the managed one (<see cref="IAiConfigStore"/>); without a store, or with
/// empty tables, it is the in-memory seed of the options, as for the router. It only reads.
/// </summary>
public sealed class LabelClassifierPinning(
    IStructuredAiClient client,
    IOptions<AiOptions> options,
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider) : ILabelClassifierPinning
{
    public async Task<PinnedLabelClassifiers> CreateAsync(string modelSlug, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelSlug);
        var requested = modelSlug.Trim();
        if (AiCompatibilityChecker.IsBatchSlug(requested))
        {
            throw new ArgumentException($"'{requested}' is a batch model id; the pinned classifiers call the model synchronously. Use the base slug.", nameof(modelSlug));
        }

        var models = await CatalogueAsync(cancellationToken);
        var model = models.FirstOrDefault(m => string.Equals(m.Slug, requested, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException(
                $"'{requested}' is not in the AI model catalogue. Known models: {string.Join(", ", models.Select(m => m.Slug).Order(StringComparer.Ordinal))}.",
                nameof(modelSlug));

        var priceModel = new AiRouteModel(
            model.Id,
            model.Slug,
            model.SendsTemperature,
            model.DisableReasoning,
            model.PromptPricePerMillionUsd,
            model.CompletionPricePerMillionUsd,
            model.RequestPriceUsd);
        var dishTypes = Pin(model, priceModel, NutritionAiFeatureKeys.ClassifyDishTypes);
        var yieldGroups = Pin(model, priceModel, NutritionAiFeatureKeys.ClassifyYieldGroups);
        return new PinnedLabelClassifiers(
            model.Slug,
            new DishTypeClassifier(dishTypes, new SyncBatchAdapter(dishTypes)),
            new YieldGroupClassifier(yieldGroups, new SyncBatchAdapter(yieldGroups)),
            priceModel);
    }

    private ModelPinnedClient Pin(AiModelConfig model, AiRouteModel priceModel, string featureKey) =>
        new(client, new AiModelOverride(model.Slug, model.SendsTemperature, model.DisableReasoning, featureKey), priceModel);

    private async Task<IReadOnlyList<AiModelConfig>> CatalogueAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var snapshot = scope.ServiceProvider.GetService<IAiConfigStore>() is { } store
            ? await store.LoadAsync(cancellationToken)
            : null;
        return (snapshot ?? AiConfigSeeder.Build(options.Value.OpenRouter, timeProvider.GetUtcNow())).Models;
    }
}

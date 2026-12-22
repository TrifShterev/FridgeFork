using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Nutrition;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Nutrition;

/// <summary>
/// Use case: recalculate recipes' nutrition in the API (plan section 5.5) through <see cref="NutritionRecalculationService"/>,
/// then patch the in-memory <see cref="CatalogueIndex"/> from what was stored (no reload, no query per search). Scoped
/// (the ports are scoped). Used by <c>NutritionRecalcWorker</c> and, one recipe at a time, by the recipe write handlers
/// (admin recipe editor, user-recipe submit and edit). No AI, no external call. <see cref="CookingYieldTable"/> is the
/// singleton of <c>AddPersistence()</c> (loaded on first use).
/// </summary>
public sealed partial class NutritionRecalculator(
    INutritionInputReader reader,
    IRecipeNutritionStore store,
    CookingYieldTable yields,
    CatalogueIndex index,
    TimeProvider timeProvider,
    ILogger<NutritionRecalculator> logger)
{
    /// <summary>
    /// Recalculates and stores <paramref name="recipeIds"/>, patching the index after each stored batch. A recipe whose
    /// calculation throws is logged and returned in <see cref="NutritionRecalculationRun.FailedIds"/>; a read or store
    /// failure throws.
    /// </summary>
    public Task<NutritionRecalculationRun> RecalculateAsync(
        IReadOnlyList<Guid> recipeIds, NutritionTrigger trigger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recipeIds);
        if (recipeIds.Count == 0)
        {
            return Task.FromResult(NutritionRecalculationRun.Empty);
        }

        var hooks = new NutritionRecalculationHooks
        {
            Time = timeProvider,
            OnFailed = (id, ex) => LogRecipeFailed(logger, ex, id),
            OnStored = writes => index.ApplyNutrition([.. writes.Select(RecipeNutritionPatch.From)]),
        };
        return NutritionRecalculationService.RunAsync(reader, store, yields, recipeIds, trigger, dryRun: false, sink: null, cancellationToken, hooks);
    }

    /// <summary>
    /// Best effort for a recipe write that already committed: recalculates one recipe in the same request (milliseconds)
    /// and patches the index. Never fails the write: an error is logged and false returned (the row keeps its previous
    /// values until the next edit, a product change or a version bump queues it again). Cancellation still throws.
    /// </summary>
    public async Task<bool> TryRecalculateAsync(Guid recipeId, NutritionTrigger trigger, CancellationToken cancellationToken)
    {
        try
        {
            var run = await RecalculateAsync([recipeId], trigger, cancellationToken);
            return run.Failed == 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // The write already committed; a failed recalculation must not fail the response.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogWriteRecalcFailed(logger, ex, recipeId);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Nutrition calculation failed for recipe {RecipeId}; skipped")]
    private static partial void LogRecipeFailed(ILogger logger, Exception exception, Guid recipeId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Nutrition recalculation after a write failed for recipe {RecipeId}; the stored values stay as they were")]
    private static partial void LogWriteRecalcFailed(ILogger logger, Exception exception, Guid recipeId);
}

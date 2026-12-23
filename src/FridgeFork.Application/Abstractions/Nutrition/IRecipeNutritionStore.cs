using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Abstractions.Nutrition;

/// <summary>
/// Stores calculated recipe nutrition (<c>RecipeNutrition</c> + <c>RecipeNutritionHistory</c>) and keeps the
/// recalculation queue (nutrition plan section 5.5). Implemented by domain-data (<c>Infrastructure/Persistence/Stores</c>),
/// registered <b>scoped</b> by <c>AddPersistence()</c>; also used by the importer's <c>calc-nutrition</c>.
/// </summary>
public interface IRecipeNutritionStore
{
    /// <summary>
    /// Writes each result, in one transaction per call.
    /// <list type="bullet">
    /// <item><b>No row yet:</b> insert it, plus one history row.</item>
    /// <item><b>Same <c>CalcVersion</c> and <c>InputHash</c> as stored:</b> only the stale flag is cleared (see below);
    /// nothing else changes and no history row is added.</item>
    /// <item><b>Otherwise:</b> overwrite every column from the write (stale flag as below), and add a history row
    /// when <c>Status</c> or <c>EnergyKcal</c> changed.</item>
    /// <item><b>Stale race:</b> <c>IsStale</c> is cleared only when the row's <c>StaleSince</c> is not after
    /// <see cref="RecipeNutritionWrite.CalculatedAt"/>. So <c>CalculatedAt</c> must be taken <b>before the inputs are
    /// read</b>: a <see cref="MarkStaleByProductsAsync"/> that lands during the calculation then survives it. The columns
    /// <c>HiddenByAdmin</c>, <c>HiddenAt</c> and <c>HiddenBy</c> are never written here.</item>
    /// <item>History rows: <c>CalcVersion</c>, <c>Status</c>, <c>EnergyKcal</c>, <c>Trigger</c> and <c>CalculatedAt</c>
    /// from the write. After adding one, keep only the 10 newest rows (by <c>CalculatedAt</c>, then id) of that recipe.</item>
    /// <item>A write for a recipe that no longer exists is skipped (no exception), so a batch is never blocked by one
    /// deleted recipe.</item>
    /// </list>
    /// </summary>
    /// <param name="writes">The results (at most 500 per call; at most one per recipe).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task UpsertAsync(IReadOnlyList<RecipeNutritionWrite> writes, CancellationToken cancellationToken);

    /// <summary>
    /// Sets <c>IsStale = 1</c> on the <c>RecipeNutrition</c> row of every recipe with an ingredient line whose
    /// <c>ProductId</c> is in <paramref name="productIds"/> (optional lines included), in one set-based
    /// <c>ExecuteUpdate</c> through <c>RecipeIngredients.ProductId</c>; <c>StaleSince</c> is set to now, also on rows that
    /// were already stale (those are not counted). Recipes without a row are left alone (the queue
    /// finds them anyway). Returns the number of rows marked. An empty list marks nothing.
    /// </summary>
    /// <param name="productIds">Products whose profile, food, density, unit weights or pack changed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<int> MarkStaleByProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken);

    /// <summary>
    /// Like <see cref="MarkStaleByProductsAsync"/>, but only for recipes that have an <b>effective dish type</b>: the
    /// recipe's <c>DishType</c> is not null and the label is not an AI label with low confidence (<c>DishTypeSource = Ai</c>
    /// and <c>DishTypeConfidence = Low</c> are excluded; the same rule as <see cref="NutritionLabel.Effective{T}"/>). Used
    /// after a product's yield group changes: only those recipes' input hash covers the yield groups
    /// (<see cref="NutritionInputHash"/>), so marking the others would only make the worker recalculate the same values.
    /// Same semantics otherwise: set-based <c>ExecuteUpdate</c> through <c>RecipeIngredients.ProductId</c> (optional lines
    /// included), <c>IsStale = 1</c> and <c>StaleSince</c> = now also on rows already stale (not counted), recipes without
    /// a row left alone, returns the number of rows marked, an empty list marks nothing.
    /// </summary>
    /// <param name="productIds">Products whose yield group changed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<int> MarkStaleByProductsWithDishTypeAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken);

    /// <summary>
    /// Up to <paramref name="take"/> recipe ids that need a (re)calculation, in this order:
    /// <list type="number">
    /// <item>rows with <c>IsStale = 1</c> (the filtered index);</item>
    /// <item>rows with <c>CalcVersion &lt; <paramref name="currentVersion"/></c>;</item>
    /// <item>recipes that are not soft-deleted and have no row yet.</item>
    /// </list>
    /// Within a group, by recipe id. Read-only.
    /// </summary>
    /// <param name="currentVersion"><see cref="NutritionCalculator.Version"/>.</param>
    /// <param name="take">Batch size (1..500).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyList<Guid>> ReadRecalculationQueueAsync(int currentVersion, int take, CancellationToken cancellationToken);
}

/// <summary>One calculated result to store: the columns of <c>RecipeNutrition</c> plus the history trigger.</summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="CalcVersion"><see cref="NutritionCalculator.Version"/> used.</param>
/// <param name="InputHash">32 bytes.</param>
/// <param name="Status">Status.</param>
/// <param name="Total">Whole-recipe values at <paramref name="BaseServings"/> (3 decimals); null when Unavailable (store every column null).</param>
/// <param name="BaseServings">Snapshot of the recipe's base servings.</param>
/// <param name="ExcludedJson"><c>[{position, productId, reason}]</c>, at most 2,048 chars, or null when nothing is excluded.</param>
/// <param name="LinesTotal">Required lines.</param>
/// <param name="LinesCalculated">Required lines calculated or negligible.</param>
/// <param name="NeedsReview">A plausibility rule fired.</param>
/// <param name="Trigger">What caused the calculation (history only).</param>
/// <param name="CalculatedAt">UTC time of the calculation.</param>
public sealed record RecipeNutritionWrite(
    Guid RecipeId,
    int CalcVersion,
    byte[] InputHash,
    NutritionStatus Status,
    NutrientValues? Total,
    int BaseServings,
    string? ExcludedJson,
    int LinesTotal,
    int LinesCalculated,
    bool NeedsReview,
    NutritionTrigger Trigger,
    DateTime CalculatedAt)
{
    /// <summary>
    /// <see cref="NutritionResult.EstimatedFinalWeightGrams"/>: the estimated weight of the finished dish in grams (3
    /// decimals, at most 999,999), or null when the calculator made none (always null when the recipe has an entered
    /// final weight). Stored in <c>RecipeNutrition.EstimatedFinalWeightGrams</c> like every other column of the write
    /// (overwritten on every full write; see <see cref="IRecipeNutritionStore.UpsertAsync"/>). The per-100 g source is
    /// not stored: the entered weight lives on the recipe and wins (<see cref="NutritionDisplay"/>).
    /// </summary>
    public decimal? EstimatedFinalWeightGrams { get; init; }

    /// <summary>The write for <paramref name="result"/>.</summary>
    public static RecipeNutritionWrite From(NutritionResult result, NutritionTrigger trigger, DateTime calculatedAt)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new RecipeNutritionWrite(
            result.RecipeId,
            result.CalcVersion,
            result.InputHash,
            result.Status,
            result.Total,
            result.BaseServings,
            NutritionExcludedJson.Serialize(result),
            result.LinesTotal,
            result.LinesCalculated,
            result.NeedsReview,
            trigger,
            calculatedAt)
        {
            // decimal(9,3) like the totals: an estimate that would not fit (only a data error gets near 1,000 kg) is not stored.
            EstimatedFinalWeightGrams = result.EstimatedFinalWeightGrams is <= NutritionCalculator.MaxStoredValue and var grams ? grams : null,
        };
    }
}

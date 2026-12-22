using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Abstractions.Nutrition;

/// <summary>
/// Admin reads and the "hide" switch of a recipe's stored nutrition (nutrition plan M7). Implemented by domain-data
/// (<c>Infrastructure/Persistence/Stores</c>), registered <b>scoped</b> by <c>AddPersistence()</c>. Optional until then:
/// the admin endpoints answer 503 <c>nutrition-review-unavailable</c>.
/// </summary>
public interface IRecipeNutritionAdminStore
{
    /// <summary>
    /// The recipe (soft-deleted ones included) with its <c>RecipeNutrition</c> row, or null when no recipe has that id.
    /// Read-only (<c>AsNoTracking</c>), one round trip where practical. <see cref="RecipeNutritionLookup.Nutrition"/> is null
    /// when the recipe has no row yet; when it has one, every field of <see cref="RecipeNutritionRecord"/> is filled
    /// (<see cref="RecipeNutritionRecord.SourceCodes"/> as described there).
    /// </summary>
    /// <param name="recipeId">The recipe.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<RecipeNutritionLookup?> GetAsync(Guid recipeId, CancellationToken cancellationToken);

    /// <summary>
    /// Sets or clears the Admin hide on the recipe's <c>RecipeNutrition</c> row, and writes <see cref="RecipeNutritionHiddenChange.Audit"/>
    /// as an <c>AuditLog</c> row <b>in the same commit</b> whenever the row exists (also when nothing changed).
    /// <list type="bullet">
    /// <item><c>Hidden = true</c> on a visible row: <c>HiddenByAdmin = 1</c>, <c>HiddenAt = At</c>, <c>HiddenBy = ActorId</c>
    /// → <see cref="RecipeNutritionHiddenOutcome.Changed"/>. On a row that is already hidden nothing changes (the first
    /// <c>HiddenAt</c>/<c>HiddenBy</c> stay) → <see cref="RecipeNutritionHiddenOutcome.Unchanged"/>.</item>
    /// <item><c>Hidden = false</c> on a hidden row: <c>HiddenByAdmin = 0</c>, <c>HiddenAt</c> and <c>HiddenBy</c> null →
    /// Changed; on a visible row → Unchanged.</item>
    /// <item>No other column is touched (values, status, <c>NeedsReview</c>, <c>IsStale</c>, <c>StaleSince</c>), and no
    /// history row is added.</item>
    /// <item>No recipe with that id → <see cref="RecipeNutritionHiddenOutcome.RecipeNotFound"/>; a recipe without a row →
    /// <see cref="RecipeNutritionHiddenOutcome.NotCalculated"/> (no audit row in either case).</item>
    /// </list>
    /// </summary>
    /// <param name="change">The change.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<RecipeNutritionHiddenOutcome> SetHiddenAsync(RecipeNutritionHiddenChange change, CancellationToken cancellationToken);
}

/// <summary>A recipe and its stored nutrition, for the admin view.</summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="Slug"><c>Recipe.Slug</c>.</param>
/// <param name="BaseServings"><c>Recipe.BaseServings</c> now (the row keeps its own snapshot).</param>
/// <param name="IsDeleted">The recipe is soft-deleted.</param>
/// <param name="Nutrition">The stored row, or null when the recipe has none yet.</param>
public sealed record RecipeNutritionLookup(
    Guid RecipeId,
    string Slug,
    int BaseServings,
    bool IsDeleted,
    RecipeNutritionRecord? Nutrition);

/// <summary>The Admin hide/show of one recipe's nutrition.</summary>
/// <param name="RecipeId">The recipe (from the URL).</param>
/// <param name="Hidden">True hides the values from the public; false shows them again (status rules still apply).</param>
/// <param name="ActorId">The Admin (from the access token).</param>
/// <param name="At">UTC time of the change.</param>
/// <param name="Audit">The <c>nutrition.recipe-hidden</c> row to write in the same commit.</param>
public sealed record RecipeNutritionHiddenChange(Guid RecipeId, bool Hidden, Guid ActorId, DateTime At, AuditEntry Audit);

/// <summary>What <see cref="IRecipeNutritionAdminStore.SetHiddenAsync"/> did.</summary>
public enum RecipeNutritionHiddenOutcome
{
    /// <summary>No recipe has that id.</summary>
    RecipeNotFound = 0,

    /// <summary>The recipe has no <c>RecipeNutrition</c> row yet.</summary>
    NotCalculated = 1,

    /// <summary>The flag was changed (and audited).</summary>
    Changed = 2,

    /// <summary>The flag already had that value (still audited).</summary>
    Unchanged = 3,
}

/// <summary>
/// One stored <c>RecipeNutrition</c> row as the recipe page and the admin view read it. Projected by
/// <c>IRecipeDetailReader</c> (as <c>RecipeDetailRecord.Nutrition</c>, in the same query as the recipe) and by
/// <see cref="IRecipeNutritionAdminStore.GetAsync"/>.
/// </summary>
/// <param name="CalcVersion"><c>CalcVersion</c>.</param>
/// <param name="Status"><c>Status</c>.</param>
/// <param name="Total">
/// Whole-recipe values at <paramref name="BaseServings"/> (<c>EnergyKcal</c>, <c>ProteinG</c>, <c>CarbohydrateG</c>,
/// <c>FatG</c>, <c>FibreG</c>, <c>SugarsG</c>, <c>SaltG</c>); null when every one of them is null (Unavailable).
/// </param>
/// <param name="BaseServings"><c>RecipeNutrition.BaseServings</c> (the snapshot the totals are for).</param>
/// <param name="ExcludedJson"><c>ExcludedJson</c> as stored (read with <see cref="NutritionExcludedJson.Deserialize"/>).</param>
/// <param name="LinesTotal"><c>LinesTotal</c>.</param>
/// <param name="LinesCalculated"><c>LinesCalculated</c>.</param>
/// <param name="IsStale"><c>IsStale</c>.</param>
/// <param name="NeedsReview"><c>NeedsReview</c> (a plausibility rule fired).</param>
/// <param name="HiddenByAdmin"><c>HiddenByAdmin</c>.</param>
/// <param name="CalculatedAt"><c>CalculatedAt</c> (UTC).</param>
/// <param name="SourceCodes">
/// Distinct <c>NutritionSource.Code</c>s of the reference foods mapped to the recipe's products: the
/// <c>ProductNutritionProfile.FoodNutritionId</c> (MatchStatus Suggested or Confirmed) of every product on a
/// <b>non-optional</b> line, joined to <c>FoodNutrition.SourceId</c> → <c>NutritionSources.Code</c>; ordinal order; empty when
/// none. For the credit line ("Fineli", "USDA", "НЦОЗА").
/// </param>
public sealed record RecipeNutritionRecord(
    int CalcVersion,
    NutritionStatus Status,
    NutrientValues? Total,
    int BaseServings,
    string? ExcludedJson,
    int LinesTotal,
    int LinesCalculated,
    bool IsStale,
    bool NeedsReview,
    bool HiddenByAdmin,
    DateTime CalculatedAt,
    IReadOnlyList<string> SourceCodes)
{
    /// <summary><c>Recipe.FinalWeightGrams</c> now (per 100 g needs it), or null.</summary>
    public int? FinalWeightGrams { get; init; }

    /// <summary><c>StaleSince</c>, or null.</summary>
    public DateTime? StaleSince { get; init; }

    /// <summary><c>HiddenAt</c>, or null.</summary>
    public DateTime? HiddenAt { get; init; }

    /// <summary><c>HiddenBy</c>, or null.</summary>
    public Guid? HiddenBy { get; init; }
}

using FridgeFork.Application.Nutrition;

namespace FridgeFork.Application.Abstractions.Nutrition;

/// <summary>
/// Loads what <see cref="NutritionCalculator"/> needs for a batch of recipes, in one read-only snapshot (nutrition plan
/// section 7.1, "bulk profile snapshot"). Implemented by domain-data (<c>Infrastructure/Persistence/Stores</c>),
/// registered <b>scoped</b> by <c>AddPersistence()</c>; also used by the importer's <c>calc-nutrition</c>.
/// </summary>
public interface INutritionInputReader
{
    /// <summary>
    /// The recipes in <paramref name="recipeIds"/> and the products of their lines.
    /// <list type="bullet">
    /// <item><b>Recipes:</b> one <see cref="NutritionRecipeInput"/> per existing id, soft-deleted recipes included (their
    /// row stays valid for a restore). Unknown ids are simply absent. Lines: every <c>RecipeIngredient</c>, optional
    /// ones included, with the stored (unscaled) <c>Quantity</c>, any order (the calculator sorts by position).</item>
    /// <item><b>Products:</b> one <see cref="NutritionProductInput"/> for every distinct <c>ProductId</c> of those lines,
    /// keyed by product id; <see cref="NutritionProductInput.DefaultAmountGrams"/> =
    /// <c>ProductNutritionProfile.DefaultAmountGrams</c>. Without a profile row: <see cref="NutritionProductInput.Unprofiled"/> plus the pack.
    /// <c>ReviewedTypicalPack</c> = <c>Product.TypicalPack</c> only when <c>TypicalPackStatus == Reviewed</c>, else null.
    /// <c>UnitWeights</c>: every <c>ProductUnitWeight</c> row of the product, any status. <c>Food</c>: the profile's
    /// <c>FoodNutrition</c> with its <c>NutritionSource.Code</c> and every <c>FoodPortion</c>, whatever its flags (the
    /// calculator applies the dish, flag and retired rules); null when the profile has no food.</item>
    /// <item>Read-only (<c>AsNoTracking</c>), parameterized (<c>Contains</c> on the id lists, chunked so a batch of
    /// 500 recipes stays within SQL Server's parameter limit), a fixed small number of round trips per call, never one
    /// per recipe.</item>
    /// <item>An empty <paramref name="recipeIds"/> returns an empty batch without touching the database.</item>
    /// </list>
    /// </summary>
    /// <param name="recipeIds">The recipes (at most 500 per call).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<NutritionInputBatch> ReadAsync(IReadOnlyCollection<Guid> recipeIds, CancellationToken cancellationToken);
}

/// <summary>A snapshot of calculator inputs.</summary>
/// <param name="Recipes">The recipes found.</param>
/// <param name="Products">Every product of their lines, by id.</param>
public sealed record NutritionInputBatch(
    IReadOnlyList<NutritionRecipeInput> Recipes,
    IReadOnlyDictionary<Guid, NutritionProductInput> Products)
{
    /// <summary>No recipes, no products.</summary>
    public static NutritionInputBatch Empty { get; } = new([], new Dictionary<Guid, NutritionProductInput>());
}

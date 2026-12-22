using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Nutrition;

/// <summary>
/// One recipe as the nutrition calculator sees it: its own unscaled lines, base servings and optional final weight
/// (nutrition plan section 5.3). Loaded by <c>INutritionInputReader</c>.
/// </summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="BaseServings"><c>Recipe.BaseServings</c>: the servings the amounts are written for.</param>
/// <param name="FinalWeightGrams"><c>Recipe.FinalWeightGrams</c>: measured weight of the finished dish, or null.</param>
/// <param name="Lines">Every ingredient line, optional ones included.</param>
/// <param name="DishType">
/// <c>Recipe.DishType</c>: how the estimated final weight is computed (final-weight plan section 2.4), or null when it is
/// unresolved. Null means no estimate: the result is exactly as without the estimate rules.
/// </param>
public sealed record NutritionRecipeInput(
    Guid RecipeId,
    int BaseServings,
    int? FinalWeightGrams,
    IReadOnlyList<NutritionLineInput> Lines,
    DishType? DishType = null);

/// <summary>One ingredient line (<c>RecipeIngredient</c>), unscaled.</summary>
/// <param name="Position">Display order, from 1.</param>
/// <param name="ProductId">The catalogue product.</param>
/// <param name="Quantity">The stored amount and unit (the recipe's base servings).</param>
/// <param name="IsOptional">Optional lines are never counted (plan section 5.2, rule 4).</param>
/// <param name="Note">
/// The line's notes (<c>RecipeIngredientTranslation.Note</c>), the Bulgarian and English ones joined, or null. The
/// calculator reads only whether it mentions frying (<see cref="FryingNote.Mentions"/>); only that decision is part of
/// the input hash, so a reworded note does not make the result stale.
/// </param>
public sealed record NutritionLineInput(int Position, Guid ProductId, Quantity Quantity, bool IsOptional, string? Note = null);

/// <summary>
/// Everything the calculator needs about one product: its nutrition profile (when there is one), the matched
/// reference food, its unit weights and its reviewed retail pack. A product without a profile still gets an entry
/// (with <see cref="NutritionMatchStatus.Unmatched"/>), so its typical pack is known; a product with no entry at all
/// is treated the same way.
/// </summary>
/// <param name="ProductId">The product.</param>
/// <param name="MatchStatus"><c>ProductNutritionProfile.MatchStatus</c>; <see cref="NutritionMatchStatus.Unmatched"/> when there is no profile.</param>
/// <param name="IsNegligible"><c>ProductNutritionProfile.IsNegligible</c>; false when there is no profile.</param>
/// <param name="DensityGPerMl"><c>ProductNutritionProfile.DensityGPerMl</c>, or null.</param>
/// <param name="DensitySource"><c>ProductNutritionProfile.DensitySource</c>, or null.</param>
/// <param name="Food">The matched reference food (<c>ProductNutritionProfile.FoodNutritionId</c>), or null.</param>
/// <param name="UnitWeights">Every <c>ProductUnitWeight</c> row of the product (any status).</param>
/// <param name="ReviewedTypicalPack"><c>Product.TypicalPack</c> only when <c>TypicalPackStatus</c> is Reviewed; otherwise null.</param>
/// <param name="ProfileUpdatedAt"><c>ProductNutritionProfile.UpdatedAt</c>, or null when there is no profile (part of the input hash).</param>
/// <param name="DefaultAmountGrams">
/// <c>ProductNutritionProfile.DefaultAmountGrams</c>, or null (always null when there is no profile): the grams of this
/// product assumed for <b>one recipe line</b> that has no amount ("to taste", unspecified, or a null amount), for the whole
/// recipe at its base servings (not per serving). A line with a real amount never uses it. See
/// <see cref="UnitToGrams.Convert"/> (<see cref="ConversionQuality.Assumed"/>).
/// </param>
/// <param name="PortionGramsPerServing">
/// <c>ProductNutritionProfile.PortionGramsPerServing</c>, or null (always null when there is no profile): the edible
/// grams of this product <b>per serving</b> for a product bought whole (a whole fish: 150–200 g a portion), set by an
/// admin. A line of the product counted in pieces, or without an amount, then weighs base servings × this
/// (<see cref="ConversionPath.PortionPerServing"/>, <see cref="ConversionQuality.Assumed"/>), instead of its unit weight
/// or <see cref="DefaultAmountGrams"/>. Lines with a weight or a volume never use it.
/// </param>
/// <param name="YieldGroup">
/// <c>ProductNutritionProfile.YieldGroup</c>, or null (always null when there is no profile): the food group of the
/// product's weight yield factor (final-weight plan section 2.6). <see cref="Domain.Nutrition.YieldGroup.CookingLiquid"/>
/// marks water, stock, broth, wine and beer, also on negligible products (water): the ingredient method leaves those lines
/// out, the dish method counts them. A counted line without a group keeps the recipe from getting an estimated final
/// weight.
/// </param>
public sealed record NutritionProductInput(
    Guid ProductId,
    NutritionMatchStatus MatchStatus,
    bool IsNegligible,
    decimal? DensityGPerMl,
    DensitySource? DensitySource,
    NutritionFoodInput? Food,
    IReadOnlyList<NutritionUnitWeightInput> UnitWeights,
    Quantity? ReviewedTypicalPack,
    DateTime? ProfileUpdatedAt,
    decimal? DefaultAmountGrams = null,
    decimal? PortionGramsPerServing = null,
    YieldGroup? YieldGroup = null)
{
    /// <summary>A product with no profile, no food, no weights and no pack.</summary>
    public static NutritionProductInput Unprofiled(Guid productId) =>
        new(productId, NutritionMatchStatus.Unmatched, false, null, null, null, [], null, null);
}

/// <summary>A reference food (<c>FoodNutrition</c>) with its values per 100 g edible portion and its portions.</summary>
/// <param name="FoodId"><c>FoodNutrition.Id</c>.</param>
/// <param name="SourceCode"><c>NutritionSource.Code</c> (<c>fineli</c>, <c>ncpha</c>, <c>usda-sr</c>, <c>admin</c>, ...), for attribution.</param>
/// <param name="IsDish"><c>FoodNutrition.IsDish</c>: usable only through a Confirmed mapping.</param>
/// <param name="IsEnergyFlagged"><c>FoodNutrition.IsEnergyFlagged</c>: never used.</param>
/// <param name="IsRetired"><c>FoodNutrition.IsRetired</c>: never used.</param>
/// <param name="Per100G">Values per 100 g edible portion. Null means "not analysed", never 0.</param>
/// <param name="Portions">The food's household measures (<c>FoodPortion</c>).</param>
/// <param name="UpdatedAt"><c>FoodNutrition.UpdatedAt</c> (part of the input hash).</param>
public sealed record NutritionFoodInput(
    Guid FoodId,
    string SourceCode,
    bool IsDish,
    bool IsEnergyFlagged,
    bool IsRetired,
    NutrientValues Per100G,
    IReadOnlyList<NutritionPortionInput> Portions,
    DateTime UpdatedAt);

/// <summary>
/// The seven values the calculator handles. Per 100 g for a food; absolute grams/kcal for a line or a recipe.
/// Null means unknown (never 0).
/// </summary>
/// <param name="EnergyKcal">Energy computed with the EU factors (<see cref="EnergyFactors"/>), kcal.</param>
/// <param name="ProteinG">Protein, g.</param>
/// <param name="CarbohydrateG">Available carbohydrate (EU definition), g.</param>
/// <param name="FatG">Fat, g.</param>
/// <param name="FibreG">Fibre, g.</param>
/// <param name="SugarsG">Total sugars, g.</param>
/// <param name="SaltG">Salt, g.</param>
public sealed record NutrientValues(
    decimal? EnergyKcal,
    decimal? ProteinG,
    decimal? CarbohydrateG,
    decimal? FatG,
    decimal? FibreG,
    decimal? SugarsG,
    decimal? SaltG)
{
    /// <summary>Every value unknown.</summary>
    public static NutrientValues Unknown { get; } = new(null, null, null, null, null, null, null);
}

/// <summary>A household measure of a reference food (<c>FoodPortion</c>): "<see cref="Amount"/> of <see cref="Unit"/> weighs <see cref="GramWeight"/> g".</summary>
/// <param name="Description">Source code or text (<c>DL</c>, <c>RKL</c>, <c>TL</c>, <c>KPL_M</c>, ...).</param>
/// <param name="Unit">The unit when recognisable; null for portions such as <c>PORTS/M/L</c>.</param>
/// <param name="Amount">How many of the unit the weight is for.</param>
/// <param name="GramWeight">Grams for <see cref="Amount"/> of the unit.</param>
/// <param name="MillilitreVolume">The measure's volume in ml when it is a volume; density = GramWeight ÷ MillilitreVolume.</param>
public sealed record NutritionPortionInput(string Description, Unit? Unit, decimal Amount, decimal GramWeight, decimal? MillilitreVolume);

/// <summary>A product's weight for one unit (<c>ProductUnitWeight</c>).</summary>
/// <param name="Unit">The unit.</param>
/// <param name="GramsPerUnit">Grams per one unit.</param>
/// <param name="Source">Where the weight came from.</param>
/// <param name="Status">Only Confirmed weights count as source- or admin-grade.</param>
public sealed record NutritionUnitWeightInput(Unit Unit, decimal GramsPerUnit, UnitWeightSource Source, UnitWeightStatus Status);

using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Nutrition;

/// <summary>
/// The outcome of <see cref="NutritionCalculator.Calculate"/> for one recipe.
/// <para>
/// <see cref="Total"/> is the whole recipe at <see cref="BaseServings"/>, rounded to 3 decimals (the stored precision);
/// <see cref="PerServing"/> = total ÷ base servings; <see cref="Per100G"/> = total ÷ final weight × 100, only when the
/// recipe has an entered final weight (<see cref="Nutrition.Per100GSource.Entered"/>) or an estimated one
/// (<see cref="Nutrition.Per100GSource.Estimated"/>). All three are null when the status is
/// <see cref="NutritionStatus.Unavailable"/>. Values are unrounded for display: use <see cref="NutritionRounding"/> for
/// that.
/// </para>
/// </summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="CalcVersion"><see cref="NutritionCalculator.Version"/>.</param>
/// <param name="InputHash">SHA-256 of every input (32 bytes, see <see cref="NutritionInputHash"/>).</param>
/// <param name="Status">High / Medium / Low / Unavailable (plan section 5.4).</param>
/// <param name="Total">Whole recipe at base servings.</param>
/// <param name="PerServing">Per serving.</param>
/// <param name="Per100G">Per 100 g of the finished dish, or null.</param>
/// <param name="BaseServings">The servings the totals are for (snapshot).</param>
/// <param name="TotalGrams">Summed mass of the calculated lines (raw ingredients), g; 0 when none.</param>
/// <param name="LinesTotal">Required (non-optional) lines.</param>
/// <param name="LinesCalculated">Required lines that are calculated or negligible (not excluded).</param>
/// <param name="NeedsReview">
/// True when a plausibility rule fired: the values go to the admin queue instead of being shown. <b>Before</b> any Admin
/// acceptance, which the calculator does not know: the stored <c>RecipeNutrition.NeedsReview</c> is
/// <see cref="RecipeReviewPolicy.NeedsReview"/>.
/// </param>
/// <param name="Plausibility">The rules that fired (empty when none).</param>
/// <param name="Lines">Every line in position order, with its outcome: the admin explain view.</param>
/// <param name="Excluded">Required lines that are excluded, with the reason (the "doesn't include" list).</param>
/// <param name="OptionalExcluded">Optional lines (never counted).</param>
/// <param name="SourceCodes">Distinct <c>NutritionSource.Code</c>s of the foods used, sorted (for attribution).</param>
/// <param name="EstimatedFinalWeightGrams">
/// The estimated weight of the finished dish, g, rounded to 3 decimals (final-weight plan section 2), or null when the
/// rules give none (see <see cref="NutritionCalculator"/>, "Estimated final weight"). Always null when an entered final
/// weight exists: the entered weight wins and no estimate is made.
/// </param>
/// <param name="Per100GSource">
/// Which weight <see cref="Per100G"/> is based on; null exactly when <see cref="Per100G"/> is null.
/// </param>
/// <param name="EstimateSkipReason">
/// Why no estimated final weight was made (the admin explain view), or null exactly when
/// <see cref="EstimatedFinalWeightGrams"/> has a value. Never stored: the admin endpoints recalculate live.
/// </param>
public sealed record NutritionResult(
    Guid RecipeId,
    int CalcVersion,
    byte[] InputHash,
    NutritionStatus Status,
    NutrientValues? Total,
    NutrientValues? PerServing,
    NutrientValues? Per100G,
    int BaseServings,
    decimal TotalGrams,
    int LinesTotal,
    int LinesCalculated,
    bool NeedsReview,
    IReadOnlyList<PlausibilityIssue> Plausibility,
    IReadOnlyList<NutritionLineResult> Lines,
    IReadOnlyList<NutritionExcludedLine> Excluded,
    IReadOnlyList<NutritionExcludedLine> OptionalExcluded,
    IReadOnlyList<string> SourceCodes,
    decimal? EstimatedFinalWeightGrams = null,
    Per100GSource? Per100GSource = null,
    EstimateSkipReason? EstimateSkipReason = null)
{
    /// <summary>The rules in <see cref="Plausibility"/> as the stored flags (<c>RecipeNutrition.ReviewRules</c>).</summary>
    public RecipeReviewRules ReviewRules => RecipeReviewPolicy.FlagsOf(Plausibility);
}

/// <summary>
/// Why the calculator made no estimated final weight (final-weight plan section 2.5). Shown to Admins only. Reported by
/// <see cref="NutritionCalculator.Calculate"/> as the first check that applies, in this order: <see cref="EnteredWeight"/>,
/// <see cref="NoTable"/>, <see cref="NoDishType"/>, <see cref="LiquidDish"/>, <see cref="StatusTooLow"/>,
/// <see cref="MissingYieldGroup"/>, <see cref="NoCookDryStarch"/> (dish method) or <see cref="MealCookedInLiquid"/>
/// (ingredient method), then the method's own checks (<see cref="MissingFactor"/>, <see cref="LiquidWithoutAmount"/>,
/// <see cref="NotConvertible"/>, line by line), then <see cref="NonPositive"/>, <see cref="RatioOutOfRange"/> and
/// <see cref="KcalTooHigh"/>. New values are appended; the numbers never change.
/// </summary>
public enum EstimateSkipReason
{
    /// <summary>The calculation ran without a yield table (<see cref="CookingYieldTable"/>).</summary>
    NoTable = 0,

    /// <summary>The recipe has no dish type (unresolved).</summary>
    NoDishType = 1,

    /// <summary>
    /// The recipe's dish type is an AI label with low confidence, so it counts as none
    /// (<see cref="NutritionLabel.Effective{T}"/>). The calculator only sees effective labels and reports
    /// <see cref="NoDishType"/>; the admin view refines it to this from the stored label.
    /// </summary>
    LowConfidenceDishType = 2,

    /// <summary>A soup, stew or sauce: the cooking liquid stays in the dish (plan section 2.3a).</summary>
    LiquidDish = 3,

    /// <summary>The status is Low or Unavailable: not every line is counted, so the raw weight is incomplete.</summary>
    StatusTooLow = 4,

    /// <summary>A counted line's product has no (effective) yield group.</summary>
    MissingYieldGroup = 5,

    /// <summary>The yield table has no factor for a line's group and the dish's cooking method, or no dish factor.</summary>
    MissingFactor = 6,

    /// <summary>A no-cook dish with a dry grain, pasta or pulse line (it is boiled or soaked first).</summary>
    NoCookDryStarch = 7,

    /// <summary>A dough or no-cook dish with a water or liquid line that has no amount of its own ("water as needed").</summary>
    LiquidWithoutAmount = 8,

    /// <summary>A dough or no-cook dish with a negligible liquid line whose amount did not convert to grams.</summary>
    NotConvertible = 9,

    /// <summary>The estimate or the raw weight came to 0 g or less.</summary>
    NonPositive = 10,

    /// <summary>Estimate ÷ raw weight is outside <see cref="NutritionCalculator.MinEstimatedYieldRatio"/> to <see cref="NutritionCalculator.MaxEstimatedYieldRatio"/>.</summary>
    RatioOutOfRange = 11,

    /// <summary>The estimate gives <see cref="NutritionCalculator.MaxKcalPer100GEstimated"/> kcal per 100 g or more (essentially pure fat).</summary>
    KcalTooHigh = 12,

    /// <summary>The recipe has an entered final weight; it always wins, so no estimate is made.</summary>
    EnteredWeight = 13,

    /// <summary>
    /// An ingredient-method dish (boil ... deep-fry) with a counted <see cref="YieldGroup.Meal"/> line (cornmeal, polenta,
    /// semolina, grits) and any <see cref="YieldGroup.CookingLiquid"/> line, with or without an amount: a porridge such
    /// as kachamak. The meal absorbs the cooking water, which the ingredient method leaves out, so the estimate would be
    /// far too light.
    /// </summary>
    MealCookedInLiquid = 14,
}

/// <summary>Which final weight a recipe's per-100 g values are based on.</summary>
public enum Per100GSource
{
    /// <summary>The final weight entered by an admin or the recipe's author (<c>Recipe.FinalWeightGrams</c>). Always wins.</summary>
    Entered = 0,

    /// <summary>The estimated final weight (<see cref="NutritionResult.EstimatedFinalWeightGrams"/>), shown with ≈.</summary>
    Estimated = 1,
}

/// <summary>One line of the explain view.</summary>
/// <param name="Position">Line position.</param>
/// <param name="ProductId">The product.</param>
/// <param name="Outcome">Calculated, negligible, excluded or optional.</param>
/// <param name="Reason">Why the line is excluded (or <see cref="NutritionExclusionReason.Optional"/>); null otherwise.</param>
/// <param name="Conversion">The unit-to-grams result (null for optional lines).</param>
/// <param name="MatchStatus">The product's match status.</param>
/// <param name="FoodId">The matched food when it was used, else null.</param>
/// <param name="Nutrients">The line's contribution (absolute), only for calculated lines.</param>
/// <param name="EnergyShare">The line's share of the recipe's energy (0..1), only for calculated lines.</param>
public sealed record NutritionLineResult(
    int Position,
    Guid ProductId,
    NutritionLineOutcome Outcome,
    NutritionExclusionReason? Reason,
    GramsConversion? Conversion,
    NutritionMatchStatus MatchStatus,
    Guid? FoodId,
    NutrientValues? Nutrients,
    decimal? EnergyShare);

/// <summary>An excluded line: what is stored in <c>RecipeNutrition.ExcludedJson</c>.</summary>
/// <param name="Position">Line position.</param>
/// <param name="ProductId">The product (its name is shown in the request language).</param>
/// <param name="Reason">Why.</param>
public sealed record NutritionExcludedLine(int Position, Guid ProductId, NutritionExclusionReason Reason);

/// <summary>What happened to a line.</summary>
public enum NutritionLineOutcome
{
    /// <summary>Converted, mapped and summed.</summary>
    Calculated = 0,

    /// <summary>A negligible product that could not be calculated: it counts as 0 and costs nothing.</summary>
    Negligible = 1,

    /// <summary>A required line left out of the totals.</summary>
    Excluded = 2,

    /// <summary>An optional line: never counted.</summary>
    Optional = 3,
}

/// <summary>Why a line is not in the totals. Serialised by name (camelCase) in <c>ExcludedJson</c>.</summary>
public enum NutritionExclusionReason
{
    /// <summary>An optional ingredient.</summary>
    Optional = 0,

    /// <summary>No amount ("to taste", "for frying") on a product that is not negligible and has no default amount per line.</summary>
    NoAmount = 1,

    /// <summary>The product has no profile, or it is Unmatched.</summary>
    NotMapped = 2,

    /// <summary>The product was reviewed as having no matching reference food.</summary>
    NoMatch = 3,

    /// <summary>The matched food is retired.</summary>
    FoodRetired = 4,

    /// <summary>The matched food's computed and source energy disagree by more than 10 %; it must not be used.</summary>
    FoodEnergyFlagged = 5,

    /// <summary>The matched food is a dish, and the mapping is not Confirmed (dishes never act as raw ingredients by default).</summary>
    DishNotConfirmed = 6,

    /// <summary>The matched food has no energy value.</summary>
    FoodWithoutEnergy = 7,

    /// <summary>A volume unit, and no density.</summary>
    NoDensity = 8,

    /// <summary>A countable unit, and no weight for it.</summary>
    NoUnitWeight = 9,
}

/// <summary>A plausibility rule that fired (plan section 5.4, "Plausibility guard").</summary>
/// <param name="Rule">The rule.</param>
/// <param name="Position">The line concerned (<see cref="PlausibilityRule.DominantLine"/> only), else null.</param>
/// <param name="Value">The offending value (kcal per serving, kcal per 100 g, or the energy share 0..1).</param>
public sealed record PlausibilityIssue(PlausibilityRule Rule, int? Position, decimal Value);

// Stored as flags (RecipeReviewRules, RecipeReviewPolicy.FlagOf), so the numbers never change.
/// <summary>The plausibility rules.</summary>
public enum PlausibilityRule
{
    /// <summary>Energy per serving below <see cref="NutritionCalculator.MinKcalPerServing"/> or above <see cref="NutritionCalculator.MaxKcalPerServing"/>.</summary>
    EnergyPerServing = 0,

    /// <summary>Whole-recipe energy above <see cref="NutritionCalculator.MaxKcalPer100GIngredients"/> per 100 g of summed ingredient mass.</summary>
    EnergyDensity = 1,

    /// <summary>
    /// One line gives more than <see cref="NutritionCalculator.MaxDominantShare"/> of the energy and is not the main
    /// (heaviest) line, or is a fat, in a recipe above <see cref="NutritionCalculator.DominantLineExemptKcalPerServing"/>
    /// kcal per serving.
    /// </summary>
    DominantLine = 2,

    /// <summary>A total does not fit the stored precision (decimal(9,3)); the status is forced to Unavailable.</summary>
    OutOfRange = 3,
}

using System.Globalization;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Nutrition;

/// <summary>
/// A recipe's nutrition on the recipe page (nutrition plan sections 5.4, 7.1 and 9). Every value is rounded for display
/// (<see cref="NutritionRounding"/>): energy to 10 kcal (5 below 100), grams whole from 10 g, 0.5 g steps below, and
/// "&lt; 0.5 g" as <c>isBelowHalf</c>. A null value means "not known" (show "—"), never 0.
/// <para>
/// <b>Status:</b> <c>high</c> (show the value), <c>medium</c> (show "≈ value" and an "Estimated" tag) or <c>low</c>
/// (recipe page only: "≈ value · doesn't include: …" from <paramref name="Excluded"/>). Unavailable recipes have no object
/// (show "Nutrition not available yet").
/// </para>
/// </summary>
/// <param name="Status"><c>high</c>, <c>medium</c> or <c>low</c> (<c>unavailable</c> only in the Admin view).</param>
/// <param name="PerServing">One serving of the recipe as written. It never changes with the displayed servings.</param>
/// <param name="WholeRecipe">
/// The whole dish for <paramref name="WholeRecipeServings"/> servings (the response's <c>servings</c>): exact per serving ×
/// servings, then rounded. While the servings stepper waits for its request, the app may show
/// <c>perServing × servings</c> instead.
/// </param>
/// <param name="WholeRecipeServings">The servings <paramref name="WholeRecipe"/> is for.</param>
/// <param name="Per100G">
/// Per 100 g of the finished dish, or null when the recipe has neither an entered final weight nor an estimated one
/// (disable the "Per 100 g" scope with a hint).
/// </param>
/// <param name="Per100GSource">
/// Which weight <paramref name="Per100G"/> is based on: <c>entered</c> (weighed by an admin or the recipe's author; show
/// the values as they are) or <c>estimated</c> (the estimated weight of the cooked dish; show "≈" and the "estimated"
/// hint). Null exactly when <paramref name="Per100G"/> is null. An entered weight always wins.
/// </param>
/// <param name="BaseServings">The servings the calculation is for (the recipe's own when it was calculated).</param>
/// <param name="ExcludedCount">Required lines left out of the totals (can exceed the <paramref name="Excluded"/> list, which is capped).</param>
/// <param name="Excluded">Required lines left out, with the product name in the response language and the reason: "Doesn't include: …".</param>
/// <param name="OptionalExcluded">Optional lines (never counted): "Optional ingredients not included".</param>
/// <param name="Sources">
/// The reference databases used, for the credit line: <c>fineli</c> ("Finnish Institute for Health and Welfare, Fineli
/// (CC BY 4.0)"), <c>usda-foundation</c> / <c>usda-sr</c> / <c>usda-fndds</c> ("USDA FoodData Central"), <c>ncpha</c>
/// ("НЦОЗА, Българска база данни за състав на храните (09.2021)"), <c>admin</c> (an Admin-entered food with its citation).
/// </param>
/// <param name="CalcVersion">The calculation rules version.</param>
/// <param name="UpdatedAt">When the values were calculated (UTC).</param>
/// <param name="NeedsReview">
/// Admin view only (Admin and above): a plausibility rule fired, so the public does not see these values. Always false for
/// everyone else (the object is then absent).
/// </param>
/// <param name="HiddenByAdmin">Admin view only: an Admin hid these values from the public. Always false for everyone else.</param>
/// <param name="JsonLd">
/// The schema.org <c>NutritionInformation</c> for the page's Recipe JSON-LD (<c>nutrition</c>), or null. Present only when
/// the status is <c>high</c>, the recipe is indexable (<c>isIndexable</c>) and the values are public (plan D9): render it
/// as given.
/// </param>
public sealed record RecipeNutritionDto(
    NutritionStatus Status,
    NutritionDisplayValuesDto PerServing,
    NutritionDisplayValuesDto WholeRecipe,
    int WholeRecipeServings,
    NutritionDisplayValuesDto? Per100G,
    Per100GSource? Per100GSource,
    int BaseServings,
    int ExcludedCount,
    IReadOnlyList<NutritionExcludedLineDto> Excluded,
    IReadOnlyList<NutritionExcludedLineDto> OptionalExcluded,
    IReadOnlyList<string> Sources,
    int CalcVersion,
    DateTimeOffset UpdatedAt,
    bool NeedsReview,
    bool HiddenByAdmin,
    NutritionJsonLdDto? JsonLd);

/// <summary>Six values rounded for display; each is null when not known ("—").</summary>
/// <param name="EnergyKcal">Energy, kcal (nearest 10; nearest 5 below 100).</param>
/// <param name="ProteinG">Protein.</param>
/// <param name="CarbohydrateG">Available carbohydrate (EU definition, fibre excluded).</param>
/// <param name="FatG">Fat.</param>
/// <param name="FibreG">Fibre.</param>
/// <param name="SugarsG">Total sugars.</param>
public sealed record NutritionDisplayValuesDto(
    int? EnergyKcal,
    NutritionGramsDto? ProteinG,
    NutritionGramsDto? CarbohydrateG,
    NutritionGramsDto? FatG,
    NutritionGramsDto? FibreG,
    NutritionGramsDto? SugarsG);

/// <summary>A gram value rounded for display.</summary>
/// <param name="Value">Grams: whole from 10 g, 0.5 g steps below; 0.5 when <paramref name="IsBelowHalf"/>.</param>
/// <param name="IsBelowHalf">True for a trace above 0 and below 0.5 g: show "&lt; 0.5 g", not the value.</param>
public sealed record NutritionGramsDto(decimal Value, bool IsBelowHalf);

/// <summary>An ingredient line left out of the totals.</summary>
/// <param name="Position">The line's position in the recipe (from 1).</param>
/// <param name="ProductId">The product.</param>
/// <param name="Name">The product name in the response language (plain text).</param>
/// <param name="Reason">
/// Why: <c>noAmount</c> ("to taste", "for frying"), <c>notMapped</c>, <c>noMatch</c>, <c>foodRetired</c>,
/// <c>foodEnergyFlagged</c>, <c>dishNotConfirmed</c>, <c>foodWithoutEnergy</c>, <c>noDensity</c>, <c>noUnitWeight</c>, or
/// <c>optional</c> (optional lines).
/// </param>
public sealed record NutritionExcludedLineDto(int Position, Guid ProductId, string Name, NutritionExclusionReason Reason);

/// <summary>
/// schema.org <c>NutritionInformation</c> values as strings ("240 calories", "12 g"), per serving. A nutrient that is not
/// known, or is below 0.5 g, is null (leave it out).
/// </summary>
/// <param name="Calories">Energy per serving, e.g. "240 calories".</param>
/// <param name="ProteinContent">e.g. "12 g".</param>
/// <param name="CarbohydrateContent">e.g. "30 g".</param>
/// <param name="FatContent">e.g. "8.5 g".</param>
/// <param name="FiberContent">e.g. "4 g".</param>
/// <param name="SugarContent">e.g. "6 g".</param>
/// <param name="ServingSize">Always "1 serving".</param>
public sealed record NutritionJsonLdDto(
    string Calories,
    string? ProteinContent,
    string? CarbohydrateContent,
    string? FatContent,
    string? FiberContent,
    string? SugarContent,
    string ServingSize);

/// <summary>Builds <see cref="RecipeNutritionDto"/> from a stored row with the display rules of plan section 5.4.</summary>
public static class NutritionDisplay
{
    /// <summary>
    /// The recipe page's nutrition, or null when there is nothing to show:
    /// <list type="bullet">
    /// <item>no row, status Unavailable, or no values → null;</item>
    /// <item><c>NeedsReview</c> or <c>HiddenByAdmin</c> → null, unless <paramref name="seesHidden"/> (Admin and above), who
    /// get the values with the flags set;</item>
    /// <item>High, Medium and Low are shown (Low on the recipe page only: cards never show it);</item>
    /// <item><c>jsonLd</c> only for High, public values and an indexable recipe.</item>
    /// </list>
    /// The caller checks the <c>nutrition</c> feature switch first.
    /// </summary>
    /// <param name="record">The stored row, or null.</param>
    /// <param name="servings">The servings the response is for (whole-recipe values).</param>
    /// <param name="nameOf">The product name of an excluded line in the response language: (position, product id) → name.</param>
    /// <param name="isIndexable">The recipe page's <c>isIndexable</c>.</param>
    /// <param name="seesHidden">The caller is Admin or above.</param>
    public static RecipeNutritionDto? ForRecipePage(
        RecipeNutritionRecord? record, int servings, Func<int, Guid, string> nameOf, bool isIndexable, bool seesHidden)
    {
        if (record is null || record.Status == NutritionStatus.Unavailable || record.Total?.EnergyKcal is null)
        {
            return null;
        }

        var hidden = record.NeedsReview || record.HiddenByAdmin;
        if (hidden && !seesHidden)
        {
            return null;
        }

        return Build(record, servings, nameOf, includeJsonLd: !hidden && isIndexable && record.Status == NutritionStatus.High);
    }

    /// <summary>
    /// Every value of the row whatever its status and flags (the Admin view): Unavailable rows have null values. No JSON-LD
    /// unless <paramref name="includeJsonLd"/>.
    /// </summary>
    public static RecipeNutritionDto Build(
        RecipeNutritionRecord record, int servings, Func<int, Guid, string> nameOf, bool includeJsonLd = false)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(nameOf);
        var baseServings = record.BaseServings > 0 ? record.BaseServings : 1;
        var shownServings = servings > 0 ? servings : baseServings;
        var total = record.Total ?? NutrientValues.Unknown;
        var perServing = Scale(total, 1m / baseServings);
        var whole = Scale(total, (decimal)shownServings / baseServings);
        var (finalWeight, per100GSource) = FinalWeightOf(record);
        var per100G = finalWeight is { } grams && record.Total is not null
            ? Scale(total, 100m / grams)
            : null;
        if (per100G is null)
        {
            per100GSource = null;
        }

        var stored = NutritionExcludedJson.Deserialize(record.ExcludedJson);
        var excluded = stored.Where(e => e.Reason != NutritionExclusionReason.Optional)
            .OrderBy(e => e.Position)
            .Select(e => Line(e, nameOf))
            .ToList();
        var optional = stored.Where(e => e.Reason == NutritionExclusionReason.Optional)
            .OrderBy(e => e.Position)
            .Select(e => Line(e, nameOf))
            .ToList();
        var perServingValues = Values(perServing);

        return new RecipeNutritionDto(
            record.Status,
            perServingValues,
            Values(whole),
            shownServings,
            per100G is null ? null : Values(per100G),
            per100GSource,
            baseServings,
            Math.Max(excluded.Count, record.LinesTotal - record.LinesCalculated),
            excluded,
            optional,
            [.. record.SourceCodes.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            record.CalcVersion,
            Common.Utc.From(record.CalculatedAt),
            record.NeedsReview,
            record.HiddenByAdmin,
            includeJsonLd ? JsonLd(perServingValues) : null);
    }

    /// <summary>
    /// The weight per 100 g is based on (final-weight plan F5): the entered <c>Recipe.FinalWeightGrams</c> when above 0
    /// (<see cref="Per100GSource.Entered"/>, it always wins), else the stored estimate when above 0
    /// (<see cref="Per100GSource.Estimated"/>), else none.
    /// </summary>
    public static (decimal? Grams, Per100GSource? Source) FinalWeightOf(RecipeNutritionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.FinalWeightGrams is > 0 and var entered)
        {
            return (entered, Per100GSource.Entered);
        }

        return record.EstimatedFinalWeightGrams is > 0m and var estimated
            ? (estimated, Per100GSource.Estimated)
            : (null, null);
    }

    /// <summary>The JSON-LD values of rounded per-serving values; null without energy.</summary>
    public static NutritionJsonLdDto? JsonLd(NutritionDisplayValuesDto perServing)
    {
        ArgumentNullException.ThrowIfNull(perServing);
        if (perServing.EnergyKcal is not { } kcal)
        {
            return null;
        }

        return new NutritionJsonLdDto(
            kcal.ToString(CultureInfo.InvariantCulture) + " calories",
            Grams(perServing.ProteinG),
            Grams(perServing.CarbohydrateG),
            Grams(perServing.FatG),
            Grams(perServing.FibreG),
            Grams(perServing.SugarsG),
            "1 serving");
    }

    private static string? Grams(NutritionGramsDto? grams) =>
        grams is null || grams.IsBelowHalf ? null : grams.Value.ToString("0.#", CultureInfo.InvariantCulture) + " g";

    private static NutritionExcludedLineDto Line(NutritionExcludedLine line, Func<int, Guid, string> nameOf) =>
        new(line.Position, line.ProductId, nameOf(line.Position, line.ProductId), line.Reason);

    private static NutrientValues Scale(NutrientValues values, decimal factor) => new(
        values.EnergyKcal * factor,
        values.ProteinG * factor,
        values.CarbohydrateG * factor,
        values.FatG * factor,
        values.FibreG * factor,
        values.SugarsG * factor,
        values.SaltG * factor);

    private static NutritionDisplayValuesDto Values(NutrientValues values)
    {
        var display = NutritionRounding.Display(values);
        return new NutritionDisplayValuesDto(
            display.EnergyKcal is { } kcal ? (int)kcal : null,
            Grams(display.ProteinG),
            Grams(display.CarbohydrateG),
            Grams(display.FatG),
            Grams(display.FibreG),
            Grams(display.SugarsG));
    }

    private static NutritionGramsDto? Grams(DisplayGrams? grams) =>
        grams is { } g ? new NutritionGramsDto(g.Value, g.IsBelowHalf) : null;
}

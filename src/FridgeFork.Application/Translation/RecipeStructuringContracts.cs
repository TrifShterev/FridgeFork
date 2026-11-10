using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Translation;

/// <summary>
/// An English recipe to structure. <c>IngredientLines</c> are the raw free-text lines in source order (for example
/// "2¾ tsp. kosher salt, divided, plus more"); the answer has exactly one row per line, in the same order. <c>Steps</c>
/// are only context for time and difficulty: each is cut to <see cref="RecipeStructuringLimits.MaxStepCharactersSent"/>
/// characters and at most <see cref="RecipeStructuringLimits.MaxStepsSent"/> are sent, so a long method never costs more tokens.
/// </summary>
public sealed record RecipeStructureInput(
    string Key,
    string Title,
    IReadOnlyList<string> IngredientLines,
    IReadOnlyList<string> Steps);

/// <summary>
/// One structured ingredient row, aligned by index with the input line it came from.
/// <list type="bullet">
/// <item><c>Skip</c> is true when the line is not an ingredient (a section header such as "For the sauce:"). Then
/// <c>Product</c> is empty, <c>Amount</c>/<c>AmountMax</c>/<c>Note</c> are null, <c>Unit</c> is Unspecified and <c>Optional</c> is false.</item>
/// <item><c>Product</c> is the canonical product name: generic, singular, lower-case English ("kosher salt" becomes "salt").</item>
/// <item><c>Amount</c> and <c>AmountMax</c> (the top of a range such as "2-3") are positive, in <c>Unit</c>. Both are null
/// for ToTaste and Unspecified. US units are already converted to metric (cup 240 ml, lb 450 g, ...).</item>
/// <item><c>Note</c> is a short English preparation note ("finely chopped"), or null.</item>
/// </list>
/// </summary>
public sealed record StructuredIngredient(
    string Product,
    decimal? Amount,
    decimal? AmountMax,
    Unit Unit,
    bool Optional,
    string? Note,
    bool Skip);

/// <summary>
/// The structured form of one recipe. <c>Course</c>, <c>Cuisine</c> and <c>Difficulty</c> are codes from
/// <see cref="ClassificationVocabulary"/> (the importer maps them 1:1 to the Domain enums, and stores the cuisine with
/// <see cref="ClassificationVocabulary.Cuisine.ToStoredCode"/>). <c>TotalMinutes</c> and <c>BaseServings</c> are the
/// model's estimates (positive). <c>Ingredients</c> has exactly as many rows as the input had lines, in the same order.
/// </summary>
public sealed record StructuredRecipe(
    string Key,
    string Course,
    string Cuisine,
    string Difficulty,
    int TotalMinutes,
    int BaseServings,
    IReadOnlyList<StructuredIngredient> Ingredients);

/// <summary>Size limits for recipe structuring.</summary>
public static class RecipeStructuringLimits
{
    /// <summary>Recipes per call. One call to the model covers up to this many.</summary>
    public const int MaxBatchRecipes = 25;

    public const int MaxIngredientLines = TranslationLimits.MaxIngredients;
    public const int MaxIngredientLineLength = 300;

    /// <summary>Only this many steps are sent, each cut to <see cref="MaxStepCharactersSent"/> characters.</summary>
    public const int MaxStepsSent = 20;

    public const int MaxStepCharactersSent = 300;

    public const int MaxProductLength = 80;
    public const int MaxNoteLength = 100;
    public const int MaxTotalMinutes = ClassificationLimits.MaxMinutes;
    public const int MaxServings = 100;

    /// <summary>The largest amount accepted (10 000 g or ml, or a count).</summary>
    public const decimal MaxAmount = 10_000m;

    /// <summary>An output text may be at most this many characters longer than the line it came from.</summary>
    public const int OutputSlack = 20;
}

/// <summary>The unit codes of structuring: the names of the Domain <see cref="Unit"/> enum that suit a metric kitchen.</summary>
public static class StructuringVocabulary
{
    /// <summary>
    /// The unit codes the model may return, which are exactly the names of <see cref="Unit"/> members. The Bulgarian
    /// household measures (CoffeeSpoon, TeaCup, CoffeeCup, Glass) are not offered for English recipes.
    /// </summary>
    public static IReadOnlyList<string> UnitCodes { get; } =
    [
        nameof(Unit.Unspecified),
        nameof(Unit.ToTaste),
        nameof(Unit.Pinch),
        nameof(Unit.Piece),
        nameof(Unit.Gram),
        nameof(Unit.Kilogram),
        nameof(Unit.Millilitre),
        nameof(Unit.Litre),
        nameof(Unit.Teaspoon),
        nameof(Unit.Tablespoon),
        nameof(Unit.Clove),
        nameof(Unit.Head),
        nameof(Unit.Bunch),
        nameof(Unit.Sprig),
        nameof(Unit.Leaf),
        nameof(Unit.Packet),
        nameof(Unit.Can),
        nameof(Unit.Jar),
        nameof(Unit.Cube),
        nameof(Unit.Slice),
        nameof(Unit.Drop),
        nameof(Unit.Handful),
        nameof(Unit.Bottle),
    ];

    /// <summary>Parses a unit code from <see cref="UnitCodes"/> (ordinal, case-sensitive).</summary>
    public static bool TryParseUnit(string? code, out Unit unit)
    {
        if (code is not null && UnitCodes.Contains(code, StringComparer.Ordinal) && Enum.TryParse(code, ignoreCase: false, out unit))
        {
            return true;
        }

        unit = Unit.Unspecified;
        return false;
    }

    /// <summary>True for the units that carry no amount.</summary>
    public static bool IsAmountless(Unit unit) => unit is Unit.Unspecified or Unit.ToTaste;
}

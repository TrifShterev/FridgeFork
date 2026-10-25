namespace FridgeFork.Importer.Mapping;

/// <summary>Which mapped recipes to load. The final choice is made at the Phase 1 checkpoint.</summary>
public enum ImportFilterKind
{
    /// <summary>Everything except non-food categories.</summary>
    All,

    /// <summary>
    /// Drops recipes with no ingredients or steps, very short instructions (&lt; 80 characters),
    /// or an ingredient name that cannot become a product. Keeps drinks and preserves.
    /// </summary>
    Quality,

    /// <summary>
    /// Quality, plus: dishes only (no drinks, preserves or unknown-course categories), every quantity parsed,
    /// and 1–50 source portions. Every kept recipe has a course from its category.
    /// </summary>
    Menu,
}

/// <summary>Decides whether a mapped recipe is loaded, and records why not. Pure.</summary>
public static class ImportFilter
{
    public const int MinInstructionLength = 80;

    public const int MaxSourcePortions = 50;

    /// <summary>The reasons <paramref name="recipe"/> is dropped by <paramref name="filter"/>; empty when it is kept.</summary>
    public static IReadOnlyList<string> Reasons(MappedRecipe recipe, ImportFilterKind filter)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        var reasons = new List<string>();

        if (recipe.CategoryKind == CategoryKind.NonFood)
        {
            reasons.Add("non-food category");
        }

        if (filter == ImportFilterKind.All)
        {
            return reasons;
        }

        if (recipe.Ingredients.Count == 0)
        {
            reasons.Add("no ingredients");
        }

        if (recipe.StepsBg.Count == 0)
        {
            reasons.Add("no steps");
        }

        if (recipe.InstructionLength < MinInstructionLength)
        {
            reasons.Add("instructions under 80 characters");
        }

        if (recipe.UnmappedIngredientLines > 0)
        {
            reasons.Add("ingredient name not usable");
        }

        if (filter == ImportFilterKind.Quality)
        {
            return reasons;
        }

        if (recipe.CategoryKind is CategoryKind.Drink)
        {
            reasons.Add("drink");
        }

        if (recipe.CategoryKind is CategoryKind.Preserve)
        {
            reasons.Add("preserve");
        }

        if (recipe.CategoryKind is CategoryKind.UnknownDish || recipe.Course is null)
        {
            reasons.Add("no course from category");
        }

        if (recipe.UnparsedQuantityLines > 0)
        {
            reasons.Add("unparsed quantity");
        }

        if (recipe.SourcePortions is < 1 or > MaxSourcePortions)
        {
            reasons.Add("portions outside 1–50");
        }

        return reasons;
    }

    public static bool Keeps(MappedRecipe recipe, ImportFilterKind filter) => Reasons(recipe, filter).Count == 0;
}

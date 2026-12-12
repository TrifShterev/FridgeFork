namespace FridgeFork.Domain.Catalogue;

/// <summary>What a recipe contains. Unknown is never "absent": see <see cref="IsComplete"/>.</summary>
/// <param name="Contains">OR of the confirmed allergens of the required ingredients.</param>
/// <param name="Optional">Per optional ingredient with confirmed, non-empty allergens ("if you add ...").</param>
/// <param name="IsComplete">True when every product, required and optional, is confirmed.</param>
/// <param name="UncheckedProductIds">Distinct unconfirmed products, in input order.</param>
public sealed record RecipeAllergens(
    Allergen Contains,
    IReadOnlyList<(Guid ProductId, Allergen Allergens)> Optional,
    bool IsComplete,
    IReadOnlyList<Guid> UncheckedProductIds);

/// <summary>Pure allergen rules, kept apart from <c>DietRules</c> on purpose.</summary>
public static class AllergenRules
{
    /// <summary>Any cereal bit sets <see cref="Allergen.Gluten"/>, any nut bit sets <see cref="Allergen.Nuts"/>.</summary>
    public static Allergen Normalize(Allergen a)
    {
        if ((a & AllergenMasks.Cereals) != Allergen.None)
        {
            a |= Allergen.Gluten;
        }

        if ((a & AllergenMasks.Nuts) != Allergen.None)
        {
            a |= Allergen.Nuts;
        }

        return a;
    }

    /// <summary>No undefined bits; Gluten needs a cereal bit; Nuts needs a nut bit.</summary>
    public static bool IsValid(Allergen a)
    {
        if ((a & ~AllergenMasks.All) != Allergen.None)
        {
            return false;
        }

        if ((a & Allergen.Gluten) != Allergen.None && (a & AllergenMasks.Cereals) == Allergen.None)
        {
            return false;
        }

        // AllergenMasks.Nuts is the detail mask; Allergen.Nuts is the category bit.
        return (a & Allergen.Nuts) == Allergen.None || (a & AllergenMasks.Nuts) != Allergen.None;
    }

    /// <summary>Aggregates product allergens for a recipe; unconfirmed products contribute nothing and are listed.</summary>
    public static RecipeAllergens ForRecipe(
        IEnumerable<(Guid ProductId, Allergen Allergens, bool Confirmed, bool IsOptional)> ingredients)
    {
        var contains = Allergen.None;
        var optional = new List<(Guid ProductId, Allergen Allergens)>();
        var unchecked_ = new List<Guid>();
        var seen = new HashSet<Guid>();

        foreach (var (productId, allergens, confirmed, isOptional) in ingredients)
        {
            if (!confirmed)
            {
                if (seen.Add(productId))
                {
                    unchecked_.Add(productId);
                }

                continue;
            }

            if (isOptional)
            {
                if (allergens != Allergen.None)
                {
                    optional.Add((productId, allergens));
                }
            }
            else
            {
                contains |= allergens;
            }
        }

        return new RecipeAllergens(contains, optional, unchecked_.Count == 0, unchecked_);
    }
}

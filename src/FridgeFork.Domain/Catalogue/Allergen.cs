namespace FridgeFork.Domain.Catalogue;

/// <summary>
/// The 14 allergens of Annex II of Regulation (EU) 1169/2011, plus detail bits that name the exact cereal or nut
/// the regulation requires. Separate from <see cref="ProductDietTraits"/> on purpose: diets are search filters,
/// allergens are a safety statement. Use <see cref="AllergenRules.Normalize"/> so a detail bit also sets its category.
/// </summary>
[Flags]
public enum Allergen : long
{
    None = 0,

    /// <summary>Cereals containing gluten. Valid only with at least one cereal bit.</summary>
    Gluten = 1L << 0,

    /// <summary>Crustaceans and products thereof.</summary>
    Crustaceans = 1L << 1,

    /// <summary>Eggs and products thereof.</summary>
    Eggs = 1L << 2,

    /// <summary>Fish and products thereof.</summary>
    Fish = 1L << 3,

    /// <summary>Peanuts (groundnuts) and products thereof.</summary>
    Peanuts = 1L << 4,

    /// <summary>Soybeans and products thereof.</summary>
    Soy = 1L << 5,

    /// <summary>Milk and products thereof, including lactose.</summary>
    Milk = 1L << 6,

    /// <summary>Tree nuts. Valid only with at least one nut bit. Pine nuts are NOT an Annex II nut.</summary>
    Nuts = 1L << 7,

    /// <summary>Celery and products thereof.</summary>
    Celery = 1L << 8,

    /// <summary>Mustard and products thereof.</summary>
    Mustard = 1L << 9,

    /// <summary>Sesame seeds and products thereof.</summary>
    Sesame = 1L << 10,

    /// <summary>Sulphur dioxide and sulphites above 10 mg/kg or 10 mg/l (expressed as SO2).</summary>
    Sulphites = 1L << 11,

    /// <summary>Lupin and products thereof.</summary>
    Lupin = 1L << 12,

    /// <summary>Molluscs and products thereof.</summary>
    Molluscs = 1L << 13,

    /// <summary>Gluten cereal: wheat.</summary>
    Wheat = 1L << 20,

    /// <summary>Gluten cereal: rye.</summary>
    Rye = 1L << 21,

    /// <summary>Gluten cereal: barley.</summary>
    Barley = 1L << 22,

    /// <summary>Gluten cereal: oats.</summary>
    Oats = 1L << 23,

    /// <summary>Gluten cereal: spelt.</summary>
    Spelt = 1L << 24,

    /// <summary>Gluten cereal: khorasan wheat.</summary>
    Khorasan = 1L << 25,

    /// <summary>Nut: almond.</summary>
    Almond = 1L << 30,

    /// <summary>Nut: hazelnut.</summary>
    Hazelnut = 1L << 31,

    /// <summary>Nut: walnut.</summary>
    Walnut = 1L << 32,

    /// <summary>Nut: cashew.</summary>
    Cashew = 1L << 33,

    /// <summary>Nut: pecan.</summary>
    Pecan = 1L << 34,

    /// <summary>Nut: Brazil nut.</summary>
    BrazilNut = 1L << 35,

    /// <summary>Nut: pistachio.</summary>
    Pistachio = 1L << 36,

    /// <summary>Nut: macadamia (Queensland nut).</summary>
    Macadamia = 1L << 37,
}

/// <summary>Helper masks over <see cref="Allergen"/>.</summary>
public static class AllergenMasks
{
    /// <summary>The 14 Annex II category bits.</summary>
    public const Allergen Categories =
        Allergen.Gluten | Allergen.Crustaceans | Allergen.Eggs | Allergen.Fish | Allergen.Peanuts | Allergen.Soy
        | Allergen.Milk | Allergen.Nuts | Allergen.Celery | Allergen.Mustard | Allergen.Sesame | Allergen.Sulphites
        | Allergen.Lupin | Allergen.Molluscs;

    /// <summary>Gluten cereal detail bits.</summary>
    public const Allergen Cereals =
        Allergen.Wheat | Allergen.Rye | Allergen.Barley | Allergen.Oats | Allergen.Spelt | Allergen.Khorasan;

    /// <summary>Nut detail bits.</summary>
    public const Allergen Nuts =
        Allergen.Almond | Allergen.Hazelnut | Allergen.Walnut | Allergen.Cashew | Allergen.Pecan
        | Allergen.BrazilNut | Allergen.Pistachio | Allergen.Macadamia;

    /// <summary>Every defined bit.</summary>
    public const Allergen All = Categories | Cereals | Nuts;
}

namespace FridgeFork.Domain.Catalogue;

/// <summary>Diet-relevant traits of a product. Combine with bitwise OR; diets exclude products by trait.</summary>
[Flags]
public enum ProductDietTraits
{
    /// <summary>No diet-relevant trait.</summary>
    None = 0,

    /// <summary>Meat, including poultry, game, lard and gelatin.</summary>
    Meat = 1,

    /// <summary>Fish and seafood.</summary>
    Fish = 2,

    /// <summary>Dairy products.</summary>
    Dairy = 4,

    /// <summary>Dairy that contains lactose.</summary>
    Lactose = 8,

    /// <summary>Eggs.</summary>
    Egg = 16,

    /// <summary>Contains gluten.</summary>
    Gluten = 32,

    /// <summary>Other animal-derived product, for example honey.</summary>
    AnimalByproduct = 64,

    /// <summary>High in carbohydrates: sugar, grains, starches, legumes, most fruit, potato and root vegetables.</summary>
    HighCarb = 128,
}

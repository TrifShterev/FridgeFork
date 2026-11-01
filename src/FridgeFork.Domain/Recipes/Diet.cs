namespace FridgeFork.Domain.Recipes;

/// <summary>A diet a user can follow. Combine with bitwise OR when several are chosen.</summary>
[Flags]
public enum Diet
{
    /// <summary>No diet.</summary>
    None = 0,

    /// <summary>No meat or fish.</summary>
    Vegetarian = 1,

    /// <summary>No animal products.</summary>
    Vegan = 2,

    /// <summary>No gluten.</summary>
    GlutenFree = 4,

    /// <summary>No lactose.</summary>
    LactoseFree = 8,

    /// <summary>Low carbohydrate.</summary>
    Keto = 16,

    /// <summary>Mediterranean style; judged per recipe, not per product.</summary>
    Mediterranean = 32,

    /// <summary>No meat; fish allowed.</summary>
    Pescatarian = 64,
}

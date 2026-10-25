namespace FridgeFork.Domain.Catalogue;

/// <summary>Product groups behind the quick-add chips and the category dots.</summary>
public enum ProductCategory
{
    /// <summary>Not classified yet (the importer's default until the classifier runs).</summary>
    Unclassified = 0,

    DairyAndEggs = 1,

    /// <summary>Vegetables, fruit, herbs and mushrooms.</summary>
    Vegetables = 2,

    MeatAndFish = 3,

    /// <summary>Dry goods, spices, oils, sauces, drinks and everything else.</summary>
    Pantry = 4,
}

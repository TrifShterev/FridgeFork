using FridgeFork.Domain.Catalogue;

namespace FridgeFork.Domain.Recipes;

/// <summary>Pure rules that map diets to excluded product traits and decide which diets a recipe fits.</summary>
public static class DietRules
{
    /// <summary>The seven single diets.</summary>
    public static IReadOnlyList<Diet> All { get; } =
    [
        Diet.Vegetarian, Diet.Vegan, Diet.GlutenFree, Diet.LactoseFree, Diet.Keto, Diet.Mediterranean, Diet.Pescatarian,
    ];

    /// <summary>Product traits a single diet forbids. Mediterranean returns None: it uses the recipe flag.</summary>
    public static ProductDietTraits ExcludedTraits(Diet singleDiet) => singleDiet switch
    {
        Diet.Vegetarian => ProductDietTraits.Meat | ProductDietTraits.Fish,
        Diet.Vegan => ProductDietTraits.Meat | ProductDietTraits.Fish | ProductDietTraits.Dairy
            | ProductDietTraits.Egg | ProductDietTraits.AnimalByproduct,
        Diet.Pescatarian => ProductDietTraits.Meat,
        Diet.GlutenFree => ProductDietTraits.Gluten,
        Diet.LactoseFree => ProductDietTraits.Lactose,
        Diet.Keto => ProductDietTraits.HighCarb,
        _ => ProductDietTraits.None,
    };

    /// <summary>
    /// The diets a recipe fits. A trait-based diet fits when every required product is classified and none has
    /// an excluded trait. Mediterranean fits only when <paramref name="isMediterranean"/> is true.
    /// </summary>
    public static Diet Compatible(IEnumerable<(ProductDietTraits Traits, bool Classified)> requiredProducts, bool? isMediterranean)
    {
        var products = requiredProducts as IReadOnlyCollection<(ProductDietTraits Traits, bool Classified)> ?? requiredProducts.ToList();
        var allClassified = products.All(p => p.Classified);
        var traits = ProductDietTraits.None;
        foreach (var p in products)
        {
            traits |= p.Traits;
        }

        var result = Diet.None;
        foreach (var diet in All)
        {
            var fits = diet == Diet.Mediterranean
                ? isMediterranean == true
                : allClassified && (traits & ExcludedTraits(diet)) == ProductDietTraits.None;
            if (fits)
            {
                result |= diet;
            }
        }

        return result;
    }
}

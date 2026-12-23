using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Infrastructure.Ai.Fake;

/// <summary>
/// Deterministic rules for the fake dish-type classifier (tests and CI). Words match by their start, so Bulgarian and English endings work.
/// <list type="number">
/// <item>a course of <c>Drink</c> is NoCook, high;</item>
/// <item>the first dish word found in the title or source category (soup, stew, sauce, bread, cake, pizza, pancake, jam, salad) gives that type, high;</item>
/// <item>otherwise the method words of the steps (grill, fry, steam, bake, boil): exactly one method is high, several give the first in that order, low;</item>
/// <item>otherwise unknown.</item>
/// </list>
/// </summary>
public static class FakeDishTypeRules
{
    private static readonly (DishType Type, string[] Prefixes)[] Dishes =
    [
        (DishType.Soup, ["soup", "супа", "супи", "чорба"]),
        (DishType.Stew, ["stew", "яхния"]),
        (DishType.Sauce, ["sauce", "сос"]),
        (DishType.Bread, ["bread", "хляб"]),
        (DishType.Cake, ["cake", "торта", "торти", "кекс"]),
        (DishType.Pizza, ["pizza", "пица"]),
        (DishType.Pancakes, ["pancake", "палачинк"]),
        (DishType.Jam, ["jam", "конфитюр"]),
        (DishType.NoCook, ["salad", "салата", "салати"]),
    ];

    private static readonly (DishType Type, string[] Prefixes)[] Methods =
    [
        (DishType.Grill, ["grill", "скара", "грил"]),
        (DishType.PanFry, ["fry", "fried", "пърж", "запърж"]),
        (DishType.Steam, ["steam"]),
        (DishType.Oven, ["bake", "baking", "roast", "oven", "фурн", "печ", "изпеч", "запеч"]),
        (DishType.Boil, ["boil", "simmer", "вари", "свар"]),
    ];

    public static DishTypeResultPayload Classify(DishTypeItemPayload recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        if (string.Equals(recipe.Course, "Drink", StringComparison.OrdinalIgnoreCase))
        {
            return Result(recipe.Key, DishType.NoCook, DishTypeVocabulary.High);
        }

        var heading = FakeWords.Of([recipe.Title, recipe.Category]);
        foreach (var (type, prefixes) in Dishes)
        {
            if (FakeWords.AnyStartsWith(heading, prefixes))
            {
                return Result(recipe.Key, type, DishTypeVocabulary.High);
            }
        }

        var steps = FakeWords.Of(recipe.Steps);
        var methods = Methods.Where(method => FakeWords.AnyStartsWith(steps, method.Prefixes)).Select(method => method.Type).ToArray();
        return methods.Length == 0
            ? new DishTypeResultPayload(recipe.Key, DishTypeVocabulary.Unknown, DishTypeVocabulary.Low)
            : Result(recipe.Key, methods[0], methods.Length == 1 ? DishTypeVocabulary.High : DishTypeVocabulary.Low);
    }

    private static DishTypeResultPayload Result(string key, DishType type, string confidence) => new(key, type.ToString(), confidence);
}

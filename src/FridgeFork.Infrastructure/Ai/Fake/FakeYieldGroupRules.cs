using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Infrastructure.Ai.Fake;

/// <summary>
/// Deterministic rules for the fake yield-group classifier (tests and CI). It reads only the product's Bulgarian and English names; words match
/// by their start. A canned or cooked product is NoChange; otherwise the first group in the table that matches wins, high. No match is unknown.
/// </summary>
public static class FakeYieldGroupRules
{
    private static readonly string[] Ready = ["canned", "cooked", "консерв", "варен", "сварен"];

    private static readonly (YieldGroup Group, string[] Prefixes)[] Groups =
    [
        (YieldGroup.NoChange, ["oil", "sugar", "flour", "cheese", "sauce", "олио", "зехтин", "захар", "брашно", "сирене", "кашкавал", "сос"]),
        (YieldGroup.CookingLiquid, ["water", "stock", "broth", "wine", "beer", "вода", "бульон", "вино", "бира"]),
        (YieldGroup.MincedMeat, ["mince", "кайма"]),
        (YieldGroup.ProcessedMeat, ["sausage", "bacon", "наденица", "бекон"]),
        (YieldGroup.Offal, ["liver", "дроб"]),
        (YieldGroup.Poultry, ["chicken", "turkey", "пиле", "пуешк"]),
        (YieldGroup.RedMeat, ["pork", "beef", "lamb", "veal", "свинск", "телешк", "агнешк"]),
        (YieldGroup.Fish, ["fish", "shrimp", "риба", "скарид"]),
        (YieldGroup.Eggs, ["egg", "яйц"]),
        (YieldGroup.Rice, ["rice", "ориз"]),
        (YieldGroup.Pasta, ["pasta", "spaghetti", "макарон", "спагет"]),
        (YieldGroup.DryBeans, ["bean", "боб", "фасул"]),
        (YieldGroup.DryLentils, ["lentil", "леща"]),
        (YieldGroup.Potatoes, ["potato", "картоф"]),
        (YieldGroup.Mushrooms, ["mushroom", "гъби"]),
        (YieldGroup.FruitVegetables, ["pepper", "tomato", "eggplant", "zucchini", "чушк", "пипер", "домат", "патладжан", "тиквичк"]),
        (YieldGroup.Vegetables, ["onion", "carrot", "cabbage", "лук", "морков", "зеле"]),
        (YieldGroup.Fruit, ["apple", "banana", "ябълк", "банан"]),
    ];

    public static YieldGroupResultPayload Classify(YieldGroupItemPayload product)
    {
        ArgumentNullException.ThrowIfNull(product);
        var words = FakeWords.Of([product.Bg, product.En]);
        if (FakeWords.AnyStartsWith(words, Ready))
        {
            return new YieldGroupResultPayload(product.Key, nameof(YieldGroup.NoChange), YieldGroupVocabulary.High);
        }

        foreach (var (group, prefixes) in Groups)
        {
            if (FakeWords.AnyStartsWith(words, prefixes))
            {
                return new YieldGroupResultPayload(product.Key, group.ToString(), YieldGroupVocabulary.High);
            }
        }

        return new YieldGroupResultPayload(product.Key, YieldGroupVocabulary.Unknown, YieldGroupVocabulary.Low);
    }
}

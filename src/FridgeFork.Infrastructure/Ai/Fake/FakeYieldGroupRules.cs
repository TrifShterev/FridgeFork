using System.Text.RegularExpressions;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Infrastructure.Ai.Fake;

/// <summary>
/// Deterministic rules for the fake yield-group classifier (tests and CI). It reads only the product's Bulgarian and English names; words match
/// by their start. A canned or cooked product is NoChange; then a porridge meal (cornmeal, polenta, semolina, grits; the importer rules' words) is
/// Meal; otherwise the first group in the table that matches wins, high. No match is unknown.
/// </summary>
public static class FakeYieldGroupRules
{
    private static readonly string[] Ready = ["canned", "tinned", "cooked", "boiled", "консерв", "варен", "сварен", "готвен"];

    // The same two patterns as the importer's YieldGroupRules (MealWords, NotMeal); keep them in step.
    private static readonly Regex MealWords = Rx(@"\bгрис\b|качамак|kachamak|царевичен грис|царевично брашно|царевичен шрот|\bполента\b|\bsemolina\b|\bcorn ?meal\b|maize meal|\bpolenta\b|\bgrits\b");

    private static readonly Regex NotMeal = Rx(@"\bcooked\b|pre-?cooked|\bprepared\b|\bready\b|готов|готвен|сварен|\bварен|консерв|canned|tinned|\bboiled\b|bread|хляб|pasta|паста|макарон|спагети|noodle|gnocchi|ньоки|pudding|пудинг|halva|халва|\bcake\b|muffin|cracker|chips|чипс|tortilla|\bmix\b|\btube\b|\bsauce\b|\bсос\b|\bmasa\b|фиде|vermicelli");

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

        var name = $"{product.Bg}\n{product.En}";
        if (MealWords.IsMatch(name) && !NotMeal.IsMatch(name))
        {
            return new YieldGroupResultPayload(product.Key, nameof(YieldGroup.Meal), YieldGroupVocabulary.High);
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

    private static Regex Rx(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}

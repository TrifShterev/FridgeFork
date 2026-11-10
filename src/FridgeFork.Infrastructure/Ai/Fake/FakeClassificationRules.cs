using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Glossary;
using static FridgeFork.Application.Translation.ClassificationVocabulary;

namespace FridgeFork.Infrastructure.Ai.Fake;

/// <summary>
/// Deterministic keyword rules for the fake classifier (Bulgarian keywords, case-insensitive substring match).
/// They give dry runs plausible spreads of courses and cuisines. They are not meant to be accurate.
/// </summary>
public static class FakeClassificationRules
{
    private static readonly string[] SideKeywords = ["гарнитура", "сос", "дресинг", "туршия", "хлебче", "питка"];
    private static readonly string[] StarterKeywords = ["салата", "супа", "чорба", "таратор", "предястие", "разядка", "мезе", "крем супа"];
    private static readonly string[] DessertKeywords =
        ["торта", "сладкиш", "кекс", "десерт", "бисквит", "баклава", "палачинк", "мъфин", "сладолед", "курабии", "крем карамел", "шоколад", "мус"];

    private static readonly (string Cuisine, string[] Keywords)[] CuisineKeywords =
    [
        (ClassificationVocabulary.Cuisine.Italian, ["италиан", "паста", "спагети", "пица", "ризото", "лазаня", "болонезе", "карбонара", "пармезан"]),
        (ClassificationVocabulary.Cuisine.Greek, ["гръцк", "цацики", "гирос"]),
        (ClassificationVocabulary.Cuisine.Turkish, ["турск", "кебап", "дюнер"]),
        (ClassificationVocabulary.Cuisine.French, ["френск", "киш", "суфле", "крем брюле"]),
        (ClassificationVocabulary.Cuisine.EastAsian, ["китайск", "японск", "суши", "соев", "уок"]),
        (ClassificationVocabulary.Cuisine.Indian, ["индийск", "къри"]),
        (ClassificationVocabulary.Cuisine.Mexican, ["мексиканск", "тако", "буррито", "начос"]),
    ];

    private static readonly string[] DrinkKeywords =
        ["коктейл", "напитк", "лимонад", "смути", "глинтвайн", "ликьор", "cocktail", "lemonade", "smoothie", "punch", "mulled", "sangria", "margarita", "martini", "mojito"];

    public static string Course(string title, string sourceCategory)
    {
        var text = Normalize(title) + " " + Normalize(sourceCategory);
        if (ContainsAny(text, DrinkKeywords))
        {
            return ClassificationVocabulary.Course.Drink;
        }

        if (ContainsAny(text, StarterKeywords) && !ContainsAny(text, ["крем карамел"]))
        {
            return ClassificationVocabulary.Course.Starter;
        }

        if (ContainsAny(text, DessertKeywords))
        {
            return ClassificationVocabulary.Course.Dessert;
        }

        return ContainsAny(text, SideKeywords) ? ClassificationVocabulary.Course.Side : ClassificationVocabulary.Course.Main;
    }

    public static string Cuisine(string title, string description, IReadOnlyList<string> ingredients)
    {
        var text = Normalize(title) + " " + Normalize(description) + " " + Normalize(string.Join(' ', ingredients));
        foreach (var (cuisine, keywords) in CuisineKeywords)
        {
            if (ContainsAny(text, keywords))
            {
                return cuisine;
            }
        }

        return ClassificationVocabulary.Cuisine.Bulgarian;
    }

    public static string Difficulty(int stepCount, int ingredientCount, int? minutes)
    {
        if (stepCount <= 3 && ingredientCount <= 6 && minutes is null or <= 30)
        {
            return ClassificationVocabulary.Difficulty.Easy;
        }

        return stepCount <= 7 && minutes is null or <= 120
            ? ClassificationVocabulary.Difficulty.Medium
            : ClassificationVocabulary.Difficulty.Hard;
    }

    public static (string Category, bool IsPantryStaple) Product(string name, TranslationGlossary glossary)
    {
        ArgumentNullException.ThrowIfNull(glossary);
        var entry = glossary.FindIngredient(name, TranslationLanguage.Bg);
        return entry is null ? (ProductCategory.Pantry, false) : (entry.Category!, entry.IsPantryStaple);
    }

    // Diet keywords (Bulgarian). A "prefix" keyword matches at the start of a word ("пилешк" in "пилешко филе"); an "exact" keyword
    // matches a whole word only ("мед" must not match "медальон", "кайма" must not match "каймак").
    private static readonly string[] MeatPrefixes =
        ["месо", "пиле", "пилешк", "свинск", "телешк", "агнешк", "бекон", "шунка", "наденица", "луканка", "желатин", "патешк", "пуешк", "заешк", "шпек", "суджук", "салам"];

    private static readonly string[] MeatExact = ["кайма", "кайми"];

    private static readonly string[] FishPrefixes = ["риба", "рибн", "скумрия", "сьомга", "пъстърва", "скарид", "мидия", "мидии", "калмар", "аншоа", "сардин", "хек", "цаца", "октопод"];

    private static readonly string[] FishExact = ["тон", "тона", "миди"];

    // Dairy that contains lactose (a "безлактоз" product is dairy without it).
    private static readonly string[] LactoseDairyPrefixes =
        ["мляко", "млечн", "сирене", "сметана", "извара", "кисело мляко", "йогурт", "кефир", "моцарела", "каймак", "краве масло", "прясно масло", "бита сметана", "мляко на прах"];

    // Hard aged cheese is dairy but has (almost) no lactose.
    private static readonly string[] HardCheesePrefixes = ["кашкавал", "пармезан", "чедър", "гауда", "ементал", "грюер"];

    private static readonly string[] PlantMilkMarkers = ["растителн", "соев", "овесен", "бадемов", "кокосов", "оризов", "лешников"];

    private static readonly string[] EggPrefixes = ["яйц", "яйчн"];

    private static readonly string[] GlutenPrefixes =
        ["брашно", "хляб", "макарони", "спагети", "галета", "грис", "бисквит", "пшенич", "ръж", "ръжен", "ечемик", "лазаня", "кускус", "булгур", "питка", "тесто", "бира"];

    // "кори" (pastry sheets) as a whole word only: "кориандър" and "кора от лимон" are not gluten.
    private static readonly string[] GlutenExact = ["кори"];

    private static readonly string[] HighCarbPrefixes =
        ["захар", "ориз", "картоф", "боб", "леща", "лещ", "нахут", "царевиц", "сироп", "конфитюр", "банан", "ябълк", "грозд", "кайсия", "праскова", "скорбял", "грах", "пудра захар"];

    private static readonly string[] HoneyExact = ["мед"];

    private static readonly string[] LegumePrefixes = ["боб", "леща", "лещ", "нахут", "грах"];

    private static readonly string[] MediterraneanExcluded =
        ["свинск", "бекон", "наденица", "шунка", "луканка", "суджук", "салам", "краве масло", "прясно масло", "сметана", "маргарин"];

    /// <summary>
    /// The diet traits (<see cref="DietTrait"/> codes, in vocabulary order) the keyword rules find in a Bulgarian product name.
    /// A product with none of them (a tomato) returns an empty list.
    /// </summary>
    public static IReadOnlyList<string> ProductDietTraits(string name)
    {
        var text = Normalize(name);
        var traits = new HashSet<string>(StringComparer.Ordinal);

        if (Matches(text, MeatPrefixes, MeatExact))
        {
            traits.Add(DietTrait.Meat);
        }

        if (Matches(text, FishPrefixes, FishExact))
        {
            traits.Add(DietTrait.Fish);
        }

        var plantMilk = ContainsAny(text, PlantMilkMarkers) && ContainsAny(text, ["МЛЯКО", "СМЕТАНА", "ЙОГУРТ", "КЕФИР"]);
        if (!plantMilk)
        {
            var lactoseDairy = Matches(text, LactoseDairyPrefixes, []);
            var hardCheese = Matches(text, HardCheesePrefixes, []);
            if (lactoseDairy || hardCheese)
            {
                traits.Add(DietTrait.Dairy);
            }

            if (lactoseDairy && !text.Contains("БЕЗЛАКТОЗ", StringComparison.Ordinal))
            {
                traits.Add(DietTrait.Lactose);
            }
        }

        if (Matches(text, EggPrefixes, []))
        {
            traits.Add(DietTrait.Egg);
        }

        var gluten = Matches(text, GlutenPrefixes, GlutenExact) && !text.Contains("БЕЗГЛУТЕН", StringComparison.Ordinal);
        if (gluten)
        {
            traits.Add(DietTrait.Gluten);
        }

        if (Matches(text, [], HoneyExact))
        {
            traits.Add(DietTrait.AnimalByproduct);
            traits.Add(DietTrait.HighCarb);
        }

        if (Matches(text, GlutenPrefixes, GlutenExact) || Matches(text, HighCarbPrefixes, []))
        {
            traits.Add(DietTrait.HighCarb);
        }

        return DietTrait.All.Where(traits.Contains).ToArray();
    }

    /// <summary>
    /// A deterministic Mediterranean rule: the recipe has olive oil (зехтин), fish or legumes, and none of pork, bacon,
    /// sausages, ham, butter, cream or margarine.
    /// </summary>
    public static bool IsMediterranean(string title, IReadOnlyList<string> ingredients)
    {
        var text = Normalize(title) + " | " + Normalize(string.Join(" | ", ingredients));
        if (Matches(text, MediterraneanExcluded, []))
        {
            return false;
        }

        return text.Contains("ЗЕХТИН", StringComparison.Ordinal)
            || Matches(text, FishPrefixes, FishExact)
            || Matches(text, LegumePrefixes, []);
    }

    /// <summary>True when a keyword is found at the start of a word (prefix) or as a whole word (exact).</summary>
    private static bool Matches(string upperText, string[] prefixes, string[] exact)
    {
        foreach (var keyword in prefixes)
        {
            if (FindWord(upperText, keyword.ToUpperInvariant(), wholeWord: false))
            {
                return true;
            }
        }

        foreach (var keyword in exact)
        {
            if (FindWord(upperText, keyword.ToUpperInvariant(), wholeWord: true))
            {
                return true;
            }
        }

        return false;
    }

    private static bool FindWord(string text, string keyword, bool wholeWord)
    {
        var index = 0;
        while ((index = text.IndexOf(keyword, index, StringComparison.Ordinal)) >= 0)
        {
            var startsWord = index == 0 || !char.IsLetter(text[index - 1]);
            var end = index + keyword.Length;
            var endsWord = end >= text.Length || !char.IsLetter(text[end]);
            if (startsWord && (!wholeWord || endsWord))
            {
                return true;
            }

            index++;
        }

        return false;
    }

    private static string Normalize(string? text) => text?.ToUpperInvariant() ?? string.Empty;

    private static bool ContainsAny(string upperText, string[] keywords) =>
        keywords.Any(keyword => upperText.Contains(keyword.ToUpperInvariant(), StringComparison.Ordinal));
}

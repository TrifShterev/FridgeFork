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

    public static string Course(string title, string sourceCategory)
    {
        var text = Normalize(title) + " " + Normalize(sourceCategory);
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

    private static string Normalize(string? text) => text?.ToUpperInvariant() ?? string.Empty;

    private static bool ContainsAny(string upperText, string[] keywords) =>
        keywords.Any(keyword => upperText.Contains(keyword.ToUpperInvariant(), StringComparison.Ordinal));
}

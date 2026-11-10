using System.Globalization;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Wire;
using FridgeFork.Domain.Common;

namespace FridgeFork.Infrastructure.Ai.Fake;

/// <summary>
/// Deterministic, offline "structuring" for the fake client: a naive parser of US ingredient lines ("2¾ tsp. kosher salt,
/// divided, plus more") and keyword rules for the recipe fields. The results are schema-valid and plausible, not accurate. It
/// lets the importer dry-run the English flow end to end, and lets tests run with zero real calls.
/// </summary>
public static class FakeStructuringRules
{
    private static readonly Dictionary<char, decimal> VulgarFractions = new()
    {
        ['¼'] = 0.25m, ['½'] = 0.5m, ['¾'] = 0.75m, ['⅓'] = 0.33m, ['⅔'] = 0.67m, ['⅛'] = 0.125m, ['⅜'] = 0.375m, ['⅝'] = 0.625m, ['⅞'] = 0.875m,
    };

    // Unit word (lower-case, no trailing dot) to the metric unit and the factor that converts the number into it.
    private static readonly Dictionary<string, (Unit Unit, decimal Factor)> Units = new(StringComparer.Ordinal)
    {
        ["tsp"] = (Unit.Teaspoon, 1), ["teaspoon"] = (Unit.Teaspoon, 1), ["teaspoons"] = (Unit.Teaspoon, 1),
        ["tbsp"] = (Unit.Tablespoon, 1), ["tablespoon"] = (Unit.Tablespoon, 1), ["tablespoons"] = (Unit.Tablespoon, 1),
        ["cup"] = (Unit.Millilitre, 240), ["cups"] = (Unit.Millilitre, 240),
        ["pint"] = (Unit.Millilitre, 470), ["pints"] = (Unit.Millilitre, 470),
        ["quart"] = (Unit.Millilitre, 950), ["quarts"] = (Unit.Millilitre, 950),
        ["gallon"] = (Unit.Millilitre, 3800), ["gallons"] = (Unit.Millilitre, 3800),
        ["oz"] = (Unit.Gram, 28), ["ounce"] = (Unit.Gram, 28), ["ounces"] = (Unit.Gram, 28),
        ["lb"] = (Unit.Gram, 450), ["lbs"] = (Unit.Gram, 450), ["pound"] = (Unit.Gram, 450), ["pounds"] = (Unit.Gram, 450),
        ["g"] = (Unit.Gram, 1), ["gram"] = (Unit.Gram, 1), ["grams"] = (Unit.Gram, 1),
        ["kg"] = (Unit.Kilogram, 1), ["ml"] = (Unit.Millilitre, 1), ["l"] = (Unit.Litre, 1),
        ["pinch"] = (Unit.Pinch, 1), ["dash"] = (Unit.Pinch, 1), ["pinches"] = (Unit.Pinch, 1),
        ["clove"] = (Unit.Clove, 1), ["cloves"] = (Unit.Clove, 1),
        ["head"] = (Unit.Head, 1), ["heads"] = (Unit.Head, 1),
        ["bunch"] = (Unit.Bunch, 1), ["bunches"] = (Unit.Bunch, 1),
        ["sprig"] = (Unit.Sprig, 1), ["sprigs"] = (Unit.Sprig, 1),
        ["leaf"] = (Unit.Leaf, 1), ["leaves"] = (Unit.Leaf, 1),
        ["packet"] = (Unit.Packet, 1), ["packets"] = (Unit.Packet, 1), ["package"] = (Unit.Packet, 1), ["packages"] = (Unit.Packet, 1),
        ["can"] = (Unit.Can, 1), ["cans"] = (Unit.Can, 1),
        ["jar"] = (Unit.Jar, 1), ["jars"] = (Unit.Jar, 1),
        ["cube"] = (Unit.Cube, 1), ["cubes"] = (Unit.Cube, 1),
        ["slice"] = (Unit.Slice, 1), ["slices"] = (Unit.Slice, 1),
        ["drop"] = (Unit.Drop, 1), ["drops"] = (Unit.Drop, 1),
        ["handful"] = (Unit.Handful, 1), ["handfuls"] = (Unit.Handful, 1),
        ["bottle"] = (Unit.Bottle, 1), ["bottles"] = (Unit.Bottle, 1),
    };

    private static readonly HashSet<string> DroppedWords = new(StringComparer.Ordinal)
    {
        "large", "small", "medium", "fresh", "freshly", "ground", "kosher", "extra-virgin", "extra", "virgin", "unsalted", "salted", "boneless", "skinless",
        "whole", "ripe", "raw", "finely", "coarsely", "chopped", "diced", "sliced", "minced", "plus", "more", "of", "a", "an", "the",
    };

    private static readonly string[] DessertWords =
        ["cake", "cookie", "pie", "tart", "pudding", "ice cream", "brownie", "cobbler", "custard", "mousse", "sorbet", "tiramisu", "cupcake", "crumble", "fudge"];

    private static readonly string[] StarterWords = ["salad", "soup", "appetizer", "bruschetta", "crostini", "gazpacho", "chowder", "bisque"];

    private static readonly string[] SideWords = ["sauce", "dressing", "relish", "chutney", "bread", "jam", "pickle", "rub", "vinaigrette", "gravy", "dip", "salsa", "marinade", "slaw"];

    private static readonly (string Cuisine, string[] Words)[] CuisineWords =
    [
        (ClassificationVocabulary.Cuisine.Italian, ["pasta", "risotto", "parmesan", "pizza", "lasagna", "spaghetti", "tiramisu", "pesto"]),
        (ClassificationVocabulary.Cuisine.Mexican, ["taco", "enchilada", "tortilla", "burrito", "guacamole", "quesadilla"]),
        (ClassificationVocabulary.Cuisine.Indian, ["curry", "masala", "tikka", "naan", "dal "]),
        (ClassificationVocabulary.Cuisine.EastAsian, ["stir-fry", "sushi", "teriyaki", "miso", "ramen", "dumpling"]),
        (ClassificationVocabulary.Cuisine.Greek, ["feta", "tzatziki", "gyro", "moussaka"]),
        (ClassificationVocabulary.Cuisine.French, ["ratatouille", "quiche", "crêpe", "souffle", "soufflé", "gratin", "béarnaise", "bouillabaisse"]),
    ];

    /// <summary>The structured answer for one recipe of the request.</summary>
    public static RecipeStructureResultPayload Structure(RecipeStructureItemPayload recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        var title = recipe.Title.ToLowerInvariant();
        var text = title + " " + string.Join(' ', recipe.IngredientLines).ToLowerInvariant();
        var minutes = Math.Clamp(15 + (7 * recipe.StepCount), 1, 240);
        return new RecipeStructureResultPayload(
            recipe.Key,
            Course(title),
            Cuisine(text),
            FakeClassificationRules.Difficulty(recipe.StepCount, recipe.IngredientLines.Count, minutes),
            minutes,
            4,
            recipe.IngredientLines.Select(ParseLine).ToArray());
    }

    private static string Course(string title)
    {
        var bgCourse = FakeClassificationRules.Course(title, string.Empty);
        if (bgCourse == ClassificationVocabulary.Course.Drink)
        {
            return bgCourse;
        }

        if (ContainsAny(title, DessertWords))
        {
            return ClassificationVocabulary.Course.Dessert;
        }

        if (ContainsAny(title, StarterWords))
        {
            return ClassificationVocabulary.Course.Starter;
        }

        return ContainsAny(title, SideWords) ? ClassificationVocabulary.Course.Side : ClassificationVocabulary.Course.Main;
    }

    private static string Cuisine(string text)
    {
        foreach (var (cuisine, words) in CuisineWords)
        {
            if (ContainsAny(text, words))
            {
                return cuisine;
            }
        }

        return ClassificationVocabulary.Cuisine.American;
    }

    /// <summary>Parses one line: leading amount (number, fraction, mixed number or range), optional parenthetical size, unit word, then product and note.</summary>
    public static IngredientRowPayload ParseLine(string line)
    {
        var text = (line ?? string.Empty).Trim();
        if (text.Length == 0 || text.EndsWith(':') || !text.Any(char.IsLetter))
        {
            return new IngredientRowPayload(string.Empty, 0, 0, nameof(Unit.Unspecified), false, string.Empty, true);
        }

        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        decimal amount = 0, amountMax = 0;
        var haveAmount = false;

        if (tokens.Count > 0 && TryParseQuantity(tokens[0], out var low, out var high))
        {
            haveAmount = true;
            amount = low;
            amountMax = high;
            tokens.RemoveAt(0);

            // A mixed number "1 1/2" or a spoken range "2 to 3".
            if (tokens.Count > 0 && high == 0 && TryParseQuantity(tokens[0], out var fraction, out var none) && none == 0 && tokens[0].Contains('/'))
            {
                amount += fraction;
                tokens.RemoveAt(0);
            }
            else if (tokens.Count > 1 && high == 0 && tokens[0] == "to" && TryParseQuantity(tokens[1], out var top, out _))
            {
                amountMax = top;
                tokens.RemoveRange(0, 2);
            }
        }

        string? parenthetical = null;
        if (haveAmount && tokens.Count > 0 && tokens[0].StartsWith('('))
        {
            var end = tokens.FindIndex(token => token.EndsWith(')'));
            if (end >= 0)
            {
                parenthetical = string.Join(' ', tokens.Take(end + 1)).Trim('(', ')');
                tokens.RemoveRange(0, end + 1);
            }
        }

        var unit = Unit.Unspecified;
        var factor = 1m;
        var unitFound = false;
        if (haveAmount && tokens.Count > 0)
        {
            var word = tokens[0].Trim('.', ',').ToLowerInvariant();
            if (word == "fl" && tokens.Count > 1 && tokens[1].TrimEnd('.', ',').Equals("oz", StringComparison.OrdinalIgnoreCase))
            {
                (unit, factor) = (Unit.Millilitre, 30);
                tokens.RemoveRange(0, 2);
                unitFound = true;
            }
            else if (Units.TryGetValue(word, out var found))
            {
                (unit, factor) = found;
                tokens.RemoveAt(0);
                unitFound = true;
            }
        }

        var rest = string.Join(' ', tokens);
        var comma = rest.IndexOf(',', StringComparison.Ordinal);
        var namePart = comma >= 0 ? rest[..comma] : rest;
        var note = comma >= 0 ? rest[(comma + 1)..].Trim() : string.Empty;
        if (parenthetical is not null && parenthetical.Length > 0)
        {
            note = note.Length == 0 ? parenthetical : parenthetical + ", " + note;
        }

        var lower = text.ToLowerInvariant();
        var optional = lower.Contains("optional", StringComparison.Ordinal);
        var product = Product(namePart);
        if (product.Length == 0)
        {
            product = Product(text);
        }

        if (product.Length == 0)
        {
            product = "ingredient";
        }

        if (haveAmount && amount > 0)
        {
            if (!unitFound)
            {
                unit = Unit.Piece;
            }

            var scaledMax = amountMax > amount ? Round(amountMax * factor) : 0;
            return new IngredientRowPayload(Clip(product, RecipeStructuringLimits.MaxProductLength), Round(amount * factor), scaledMax, unit.ToString(), optional, Clip(note, RecipeStructuringLimits.MaxNoteLength), false);
        }

        var toTaste = lower.Contains("to taste", StringComparison.Ordinal) || lower.Contains("as needed", StringComparison.Ordinal) || lower.Contains("for serving", StringComparison.Ordinal);
        return new IngredientRowPayload(
            Clip(product, RecipeStructuringLimits.MaxProductLength),
            0,
            0,
            (toTaste ? Unit.ToTaste : Unit.Unspecified).ToString(),
            optional,
            Clip(note, RecipeStructuringLimits.MaxNoteLength),
            false);
    }

    private static string Product(string name)
    {
        var words = name
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.Trim('(', ')', ',', '.').ToLowerInvariant())
            .Where(word => word.Length > 0 && !DroppedWords.Contains(word))
            .ToArray();
        return string.Join(' ', words);
    }

    private static bool TryParseQuantity(string token, out decimal low, out decimal high)
    {
        low = 0;
        high = 0;
        var parts = token.Split(['-', '–'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1 && TryParseNumber(parts[0], out low))
        {
            return true;
        }

        return parts.Length == 2 && TryParseNumber(parts[0], out low) && TryParseNumber(parts[1], out high) && high > low;
    }

    private static bool TryParseNumber(string token, out decimal value)
    {
        value = 0;
        if (token.Length == 0)
        {
            return false;
        }

        var last = token[^1];
        decimal fraction = 0;
        var whole = token;
        if (VulgarFractions.TryGetValue(last, out var vulgar))
        {
            fraction = vulgar;
            whole = token[..^1];
        }

        if (whole.Length == 0)
        {
            value = fraction;
            return true;
        }

        var slash = whole.IndexOf('/', StringComparison.Ordinal);
        if (slash > 0
            && decimal.TryParse(whole[..slash], NumberStyles.None, CultureInfo.InvariantCulture, out var numerator)
            && decimal.TryParse(whole[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var denominator)
            && denominator > 0)
        {
            value = Math.Round(numerator / denominator, 3) + fraction;
            return true;
        }

        if (decimal.TryParse(whole, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
        {
            value = number + fraction;
            return true;
        }

        return false;
    }

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max].TrimEnd();

    private static bool ContainsAny(string text, string[] words) => words.Any(word => text.Contains(word, StringComparison.Ordinal));
}

using System.Collections.Frozen;
using System.Globalization;

namespace FridgeFork.Application.RecipeImages;

/// <summary>
/// Turns a recipe title or a photo title into comparable food words: lower case, split on anything that is not a letter or a
/// digit, words without meaning for a dish dropped (see <see cref="StopWords"/>: articles, photo vocabulary such as "close"
/// and "top view", containers such as "plate" and "bowl"), a simple plural stem, and a small synonym map so that
/// "minced beef" meets "ground beef" and "aubergine" meets "eggplant".
/// </summary>
public static class PhotoTokenizer
{
    /// <summary>Words that say nothing about the dish.</summary>
    public static readonly FrozenSet<string> StopWords = new[]
    {
        // grammar
        "a", "an", "the", "and", "or", "of", "with", "without", "on", "in", "at", "to", "for", "from", "by", "my", "your", "our",
        // photo vocabulary
        "close", "closeup", "up", "top", "view", "shot", "photo", "photograph", "image", "picture", "overhead", "flat", "lay",
        "flatlay", "background", "isolated", "side", "angle", "macro", "stock", "free",
        // adjectives that fit any dish
        "fresh", "homemade", "delicious", "tasty", "yummy", "healthy", "easy", "quick", "simple", "best", "classic", "traditional",
        "rustic", "homestyle", "style", "perfect", "favorite", "favourite", "ultimate", "authentic", "real", "good", "great",
        // colours and materials of the setting
        "white", "wooden", "wood", "black", "dark", "light", "ceramic", "metal", "marble", "blue", "rustic",
        // containers and setting
        "table", "plate", "bowl", "cup", "dish", "glass", "board", "tray", "pan", "pot", "spoon", "fork", "knife", "napkin",
        "served", "serving", "food", "meal", "recipe", "kitchen",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> Synonyms = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["minced"] = "ground",
        ["mince"] = "ground",
        ["aubergine"] = "eggplant",
        ["courgette"] = "zucchini",
        ["coriander"] = "cilantro",
        ["rocket"] = "arugula",
        ["prawn"] = "shrimp",
        ["capsicum"] = "pepper",
        ["garbanzo"] = "chickpea",
        ["beetroot"] = "beet",
        ["biscuit"] = "cooky",
        ["yoghurt"] = "yogurt",
        ["omelette"] = "omelet",
        ["doughnut"] = "donut",
        ["cornflour"] = "cornstarch",
        ["icing"] = "frosting",
        ["scallion"] = "onion",
        ["chilli"] = "chili",
        ["chile"] = "chili",
        ["spaghetti"] = "pasta",
        ["tagliatelle"] = "pasta",
        ["fettuccine"] = "pasta",
        ["penne"] = "pasta",
        ["macaroni"] = "pasta",
        ["tomatoe"] = "tomato",
        ["potatoe"] = "potato",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The distinct, normalised words of <paramref name="text"/>, in order of first appearance.</summary>
    public static IReadOnlyList<string> Tokens(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var isWordChar = i < text.Length && char.IsLetterOrDigit(text[i]);
            if (isWordChar)
            {
                if (start < 0)
                {
                    start = i;
                }

                continue;
            }

            if (start >= 0)
            {
                var token = Normalise(text.AsSpan(start, i - start));
                if (token is not null && seen.Add(token))
                {
                    result.Add(token);
                }

                start = -1;
            }
        }

        return result;
    }

    /// <summary>The normalised form of one word, or null when it is a stop word, a number or a single letter.</summary>
    internal static string? Normalise(ReadOnlySpan<char> word)
    {
        var lower = string.Create(word.Length, word, static (buffer, source) => source.ToLower(buffer, CultureInfo.InvariantCulture));
        if (lower.Length < 2 || StopWords.Contains(lower) || IsNumber(lower))
        {
            return null;
        }

        var stem = Stem(lower);
        if (StopWords.Contains(stem))
        {
            return null;
        }

        return Synonyms.TryGetValue(stem, out var canonical) ? canonical : stem;
    }

    private static bool IsNumber(string word)
    {
        foreach (var c in word)
        {
            if (!char.IsDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Drops a plural ending: berries to berry, tomatoes to tomato, dishes to dish, eggs to egg.</summary>
    private static string Stem(string word)
    {
        if (word.Length <= 3)
        {
            return word;
        }

        // Singular -ie and plural -ies meet at -y: cookie and cookies are both "cooky".
        if (word.EndsWith("ie", StringComparison.Ordinal) && word.Length > 4)
        {
            return string.Concat(word.AsSpan(0, word.Length - 2), "y");
        }

        if (word.EndsWith("ies", StringComparison.Ordinal) && word.Length > 4)
        {
            return string.Concat(word.AsSpan(0, word.Length - 3), "y");
        }

        if (word.EndsWith("oes", StringComparison.Ordinal)
            || word.EndsWith("shes", StringComparison.Ordinal)
            || word.EndsWith("ches", StringComparison.Ordinal)
            || word.EndsWith("xes", StringComparison.Ordinal)
            || word.EndsWith("sses", StringComparison.Ordinal))
        {
            return word[..^2];
        }

        if (word.EndsWith('s')
            && !word.EndsWith("ss", StringComparison.Ordinal)
            && !word.EndsWith("us", StringComparison.Ordinal)
            && !word.EndsWith("is", StringComparison.Ordinal))
        {
            return word[..^1];
        }

        return word;
    }
}

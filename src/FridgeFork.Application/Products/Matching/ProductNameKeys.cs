using FridgeFork.Application.Suggestions.Local;

namespace FridgeFork.Application.Products.Matching;

/// <summary>
/// Lookup keys for English product names: <see cref="TextFolding.Fold"/> (lower case, accents removed, punctuation runs
/// collapsed to one space) plus a simple English singular of the last word. The singular rules are the ones of the
/// importer's <c>Csv/ProductMatcher</c>, moved here so the importer can later call this version.
/// </summary>
public static class ProductNameKeys
{
    /// <summary>The folded key of <paramref name="name"/> (empty for blank input).</summary>
    public static string Key(string? name) => TextFolding.Fold(name);

    /// <summary>
    /// A simple English singular of the last word of an already folded key ("tomatoes" to "tomato", "cherries" to "cherry",
    /// "peaches" to "peach", "carrots" to "carrot"). Words of three letters or fewer, and words ending in "ss", "us" or "is",
    /// are left alone.
    /// </summary>
    public static string Singular(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var space = key.LastIndexOf(' ');
        var head = key[..(space + 1)];
        var word = key[(space + 1)..];
        if (word.Length <= 3)
        {
            return key;
        }

        string singular;
        if (word.EndsWith("ies", StringComparison.Ordinal))
        {
            singular = word[..^3] + "y";
        }
        else if (word.EndsWith("oes", StringComparison.Ordinal) || word.EndsWith("ches", StringComparison.Ordinal)
            || word.EndsWith("shes", StringComparison.Ordinal) || word.EndsWith("xes", StringComparison.Ordinal))
        {
            singular = word[..^2];
        }
        else if (word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal) && !word.EndsWith("us", StringComparison.Ordinal)
            && !word.EndsWith("is", StringComparison.Ordinal))
        {
            singular = word[..^1];
        }
        else
        {
            singular = word;
        }

        return head + singular;
    }

    /// <summary>The key and its singular (one entry when they are equal).</summary>
    public static IEnumerable<string> Variants(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length == 0)
        {
            yield break;
        }

        yield return key;
        var singular = Singular(key);
        if (!string.Equals(singular, key, StringComparison.Ordinal))
        {
            yield return singular;
        }
    }

    /// <summary>True when the Levenshtein distance between <paramref name="a"/> and <paramref name="b"/> is at most 1.</summary>
    public static bool WithinOneEdit(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (Math.Abs(a.Length - b.Length) > 1)
        {
            return false;
        }

        if (a.Length > b.Length)
        {
            (a, b) = (b, a);
        }

        var i = 0;
        var j = 0;
        var edits = 0;
        while (i < a.Length && j < b.Length)
        {
            if (a[i] == b[j])
            {
                i++;
                j++;
                continue;
            }

            if (++edits > 1)
            {
                return false;
            }

            if (a.Length == b.Length)
            {
                i++;
            }

            j++;
        }

        return edits + (b.Length - j) + (a.Length - i) <= 1;
    }

    /// <summary>The trigram set of a folded key, padded with a space on both sides ("milk" → " mi", "mil", "ilk", "lk ").</summary>
    public static HashSet<string> Trigrams(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var padded = " " + key + " ";
        var set = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i + 3 <= padded.Length; i++)
        {
            set.Add(padded.Substring(i, 3));
        }

        return set;
    }

    /// <summary>Jaccard similarity of two trigram sets (0 when either is empty).</summary>
    public static double Similarity(IReadOnlySet<string> a, IReadOnlySet<string> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Count == 0 || b.Count == 0)
        {
            return 0;
        }

        var shared = 0;
        foreach (var gram in a)
        {
            if (b.Contains(gram))
            {
                shared++;
            }
        }

        return (double)shared / (a.Count + b.Count - shared);
    }
}

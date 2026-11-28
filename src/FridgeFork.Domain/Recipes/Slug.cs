using System.Globalization;
using System.Text;

namespace FridgeFork.Domain.Recipes;

/// <summary>
/// Builds URL slugs from titles. Cyrillic is transliterated with Bulgaria's official Streamlined
/// System (2009 Transliteration Act): "щ" → "sht", "ъ" → "a", and a word-final "ия" → "ia".
/// The result holds only [a-z0-9-], never starts or ends with "-", and is at most <see cref="MaxLength"/> long.
/// </summary>
public static class Slug
{
    public const int MaxLength = 100;

    private const string Fallback = "recipe";

    // Literal segments of the recipe routes; a recipe with one of these slugs would be unreachable by slug.
    // "cuisine" and "course" are the hub routes (/recipes/cuisine/{c}, /recipes/course/{c}).
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal) { "search", "cuisine", "course", "browse", "facets", "sitemap-feed", "featured" };

    private static readonly Dictionary<char, string> Cyrillic = new()
    {
        ['а'] = "a", ['б'] = "b", ['в'] = "v", ['г'] = "g", ['д'] = "d", ['е'] = "e", ['ж'] = "zh",
        ['з'] = "z", ['и'] = "i", ['й'] = "y", ['к'] = "k", ['л'] = "l", ['м'] = "m", ['н'] = "n",
        ['о'] = "o", ['п'] = "p", ['р'] = "r", ['с'] = "s", ['т'] = "t", ['у'] = "u", ['ф'] = "f",
        ['х'] = "h", ['ц'] = "ts", ['ч'] = "ch", ['ш'] = "sh", ['щ'] = "sht", ['ъ'] = "a", ['ь'] = "y",
        ['ю'] = "yu", ['я'] = "ya", ['ѝ'] = "i", ['ё'] = "yo", ['ы'] = "y", ['э'] = "e",
    };

    /// <summary>Returns the slug for <paramref name="title"/>, or "recipe" when nothing usable is left.</summary>
    public static string FromTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return Fallback;
        }

        var text = title.Normalize(NormalizationForm.FormKC).ToLower(CultureInfo.InvariantCulture);
        var builder = new StringBuilder(text.Length + 8);
        var pendingHyphen = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            string? piece = null;

            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                piece = c.ToString();
            }
            else if (c == 'и' && i + 1 < text.Length && text[i + 1] == 'я' && IsWordEnd(text, i + 2))
            {
                piece = "ia";
                i++;
            }
            else if (Cyrillic.TryGetValue(c, out var latin))
            {
                piece = latin;
            }
            else
            {
                var stripped = StripDiacritic(c);
                if (stripped is >= 'a' and <= 'z')
                {
                    piece = stripped.ToString();
                }
            }

            if (piece is null)
            {
                pendingHyphen = builder.Length > 0;
                continue;
            }

            if (pendingHyphen)
            {
                builder.Append('-');
                pendingHyphen = false;
            }

            builder.Append(piece);
        }

        var slug = builder.ToString();
        if (slug.Length > MaxLength)
        {
            slug = slug[..MaxLength];
            var lastHyphen = slug.LastIndexOf('-');
            if (lastHyphen > MaxLength / 2)
            {
                slug = slug[..lastHyphen];
            }

            slug = slug.TrimEnd('-');
        }

        if (slug.Length == 0)
        {
            return Fallback;
        }

        return IsReserved(slug) ? slug + "-" + Fallback : slug;
    }

    /// <summary>
    /// True when <paramref name="slug"/> collides with a literal route segment under <c>/recipes/</c> (for example
    /// <c>/api/v1/recipes/search</c>), so no recipe may own it. <see cref="FromTitle"/> never returns a reserved slug.
    /// </summary>
    public static bool IsReserved(string slug) => Reserved.Contains(slug);

    /// <summary>Appends "-<paramref name="suffix"/>" while keeping the result within <see cref="MaxLength"/>.</summary>
    public static string WithSuffix(string slug, string suffix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        ArgumentException.ThrowIfNullOrWhiteSpace(suffix);

        suffix = Normalize(suffix);
        if (suffix.Length == 0)
        {
            suffix = "x";
        }

        var tail = "-" + suffix;
        var head = slug.Length + tail.Length > MaxLength ? slug[..(MaxLength - tail.Length)].TrimEnd('-') : slug;
        return head + tail;
    }

    /// <summary>Lowercases, maps anything outside [a-z0-9-] to "-", collapses repeated dashes and trims them.</summary>
    public static string Normalize(string? value)
    {
        var builder = new StringBuilder();
        foreach (var c in (value ?? string.Empty).ToLowerInvariant())
        {
            var ok = c is >= 'a' and <= 'z' or >= '0' and <= '9';
            if (ok)
            {
                builder.Append(c);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        return builder.ToString().TrimEnd('-');
    }

    private static bool IsWordEnd(string text, int index) =>
        index >= text.Length || !char.IsLetterOrDigit(text[index]);

    private static char StripDiacritic(char c)
    {
        var decomposed = c.ToString().Normalize(NormalizationForm.FormD);
        return decomposed.Length > 0 ? decomposed[0] : c;
    }
}

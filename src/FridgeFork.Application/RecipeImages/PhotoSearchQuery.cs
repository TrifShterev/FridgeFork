using System.Text;
using System.Text.RegularExpressions;

namespace FridgeFork.Application.RecipeImages;

/// <summary>
/// Turns an English recipe title into at most two stock-photo search queries (pure, no I/O):
/// <list type="number">
/// <item>the <b>full title</b>, normalised: quotes and the bracket characters removed (the words inside kept), white space
/// collapsed;</item>
/// <item>the <b>core dish</b>: bracketed text dropped, the title cut at the first " with ", " in ", " by ", " under ",
/// " for ", " à la ", " on " (case-insensitive), at a dash between words (" - ", "–", "—") or at a comma, then at most
/// <see cref="MaxCoreWords"/> words. Left out when it is empty or the same as the first query.</item>
/// </list>
/// "Stuffed Mushrooms with Fillet and Processed Cheese" gives ["Stuffed Mushrooms with Fillet and Processed Cheese",
/// "Stuffed Mushrooms"]. Every query is at most <see cref="MaxQueryLength"/> characters (Pixabay's limit for <c>q</c>), cut
/// at a word boundary. A hyphen inside a word ("stir-fry") is not a dash.
/// </summary>
public static partial class PhotoSearchQuery
{
    /// <summary>The longest query sent to a search source.</summary>
    public const int MaxQueryLength = 100;

    /// <summary>The most words in the core-dish query.</summary>
    public const int MaxCoreWords = 4;

    /// <summary>The queries for <paramref name="titleEn"/>: none for a blank title, else the full title and, when it differs, the core dish.</summary>
    public static IReadOnlyList<string> Build(string? titleEn)
    {
        if (string.IsNullOrWhiteSpace(titleEn))
        {
            return [];
        }

        var full = Normalise(titleEn);
        if (full.Length == 0)
        {
            return [];
        }

        var core = Core(titleEn);
        return core.Length == 0 || string.Equals(core, full, StringComparison.OrdinalIgnoreCase)
            ? [full]
            : [full, core];
    }

    /// <summary>The core-dish query of <paramref name="titleEn"/> (may be empty).</summary>
    public static string Core(string? titleEn)
    {
        if (string.IsNullOrWhiteSpace(titleEn))
        {
            return string.Empty;
        }

        var withoutBrackets = Bracketed().Replace(titleEn, " ");
        var cut = CoreCut().Match(withoutBrackets);
        var head = cut.Success ? withoutBrackets[..cut.Index] : withoutBrackets;
        var words = Normalise(head).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Limit(string.Join(' ', words.Take(MaxCoreWords)));
    }

    /// <summary>Quotes and bracket characters removed (an apostrophe inside a word kept), white space collapsed, cut to <see cref="MaxQueryLength"/>.</summary>
    public static string Normalise(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (IsApostrophe(c) && i > 0 && i < text.Length - 1 && char.IsLetter(text[i - 1]) && char.IsLetter(text[i + 1]))
            {
                builder.Append('\'');
            }
            else if (IsQuoteOrBracket(c) || char.IsWhiteSpace(c) || char.IsControl(c))
            {
                builder.Append(' ');
            }
            else
            {
                builder.Append(c);
            }
        }

        return Limit(string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)));
    }

    /// <summary>At most <see cref="MaxQueryLength"/> characters, cut at the last space before the limit when there is one.</summary>
    private static string Limit(string query)
    {
        if (query.Length <= MaxQueryLength)
        {
            return query;
        }

        var cut = query.LastIndexOf(' ', MaxQueryLength);
        var head = cut > 0 ? query[..cut] : query[..MaxQueryLength];
        if (char.IsHighSurrogate(head[^1]))
        {
            head = head[..^1];
        }

        return head.TrimEnd();
    }

    private static bool IsApostrophe(char c) => c is '\'' or '’';

    private static bool IsQuoteOrBracket(char c) =>
        c is '"' or '\'' or '`' or '‘' or '’' or '‚' or '‛' or '“' or '”' or '„' or '«' or '»'
            or '(' or ')' or '[' or ']' or '{' or '}';

    /// <summary>Text in round, square or curly brackets (one level).</summary>
    [GeneratedRegex(@"\([^)]*\)?|\[[^\]]*\]?|\{[^}]*\}?", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Bracketed();

    /// <summary>Where the core dish ends: a joining word between spaces, a spaced or long dash, or a comma.</summary>
    [GeneratedRegex(@"\s(?:with|in|by|under|for|à\s+la|a\s+la|on)\s|\s[-–—]\s|[–—]|,", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex CoreCut();
}

using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Common;

/// <summary>The ISO 639-1 codes of the content languages: <c>bg</c>, <c>en</c>, <c>fi</c>. Bulgarian is the default.</summary>
public static class LanguageCodes
{
    public const Language Default = Language.Bg;

    /// <summary>Every supported language, in a fixed order (bg, en, fi).</summary>
    public static IReadOnlyList<Language> All { get; } = [Language.Bg, Language.En, Language.Fi];

    public static string ToCode(this Language language) => language switch
    {
        Language.Bg => "bg",
        Language.En => "en",
        Language.Fi => "fi",
        _ => throw new ArgumentOutOfRangeException(nameof(language), language, "Unsupported language."),
    };

    /// <summary>
    /// Parses <c>bg</c>, <c>en</c> or <c>fi</c>, case-insensitively. A region suffix is ignored
    /// (<c>en-GB</c> is English), so the method also accepts Accept-Language tags.
    /// </summary>
    public static bool TryParse(string? code, out Language language)
    {
        language = Default;
        var trimmed = code?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        var dash = trimmed.IndexOfAny(['-', '_']);
        var primary = dash > 0 ? trimmed[..dash] : trimmed;
        foreach (var candidate in All)
        {
            if (string.Equals(primary, candidate.ToCode(), StringComparison.OrdinalIgnoreCase))
            {
                language = candidate;
                return true;
            }
        }

        return false;
    }
}

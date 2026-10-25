namespace FridgeFork.Application.Translation;

/// <summary>
/// A language the AI layer reads or writes. On the wire (prompts and JSON payloads) it is the
/// ISO 639-1 code <c>bg</c>, <c>en</c> or <c>fi</c>. The importer maps it to the Domain language enum.
/// </summary>
public enum TranslationLanguage
{
    /// <summary>Bulgarian: the catalogue source language.</summary>
    Bg = 0,

    /// <summary>English.</summary>
    En = 1,

    /// <summary>Finnish.</summary>
    Fi = 2,
}

/// <summary>Helpers for <see cref="TranslationLanguage"/>.</summary>
public static class TranslationLanguages
{
    /// <summary>Every supported language, in a fixed order (bg, en, fi).</summary>
    public static IReadOnlyList<TranslationLanguage> All { get; } =
        [TranslationLanguage.Bg, TranslationLanguage.En, TranslationLanguage.Fi];

    public static bool IsSupported(this TranslationLanguage language) =>
        language is TranslationLanguage.Bg or TranslationLanguage.En or TranslationLanguage.Fi;

    /// <summary>The ISO 639-1 code: <c>bg</c>, <c>en</c> or <c>fi</c>.</summary>
    public static string ToIsoCode(this TranslationLanguage language) => language switch
    {
        TranslationLanguage.Bg => "bg",
        TranslationLanguage.En => "en",
        TranslationLanguage.Fi => "fi",
        _ => throw new ArgumentOutOfRangeException(nameof(language), language, "Unsupported language."),
    };

    /// <summary>The English name used inside prompts, e.g. "Bulgarian".</summary>
    public static string ToEnglishName(this TranslationLanguage language) => language switch
    {
        TranslationLanguage.Bg => "Bulgarian",
        TranslationLanguage.En => "English",
        TranslationLanguage.Fi => "Finnish",
        _ => throw new ArgumentOutOfRangeException(nameof(language), language, "Unsupported language."),
    };

    /// <summary>Parses <c>bg</c>, <c>en</c> or <c>fi</c> (case-insensitive, surrounding spaces ignored).</summary>
    public static bool TryParseIsoCode(string? code, out TranslationLanguage language)
    {
        var trimmed = code?.Trim();
        foreach (var candidate in All)
        {
            if (string.Equals(trimmed, candidate.ToIsoCode(), StringComparison.OrdinalIgnoreCase))
            {
                language = candidate;
                return true;
            }
        }

        language = default;
        return false;
    }

    public static TranslationLanguage ParseIsoCode(string code) =>
        TryParseIsoCode(code, out var language)
            ? language
            : throw new ArgumentException($"'{code}' is not a supported language code (bg, en, fi).", nameof(code));

    /// <summary>The two other languages, e.g. the Machine translation targets of a user or web recipe.</summary>
    public static IReadOnlyList<TranslationLanguage> OtherLanguages(this TranslationLanguage language) =>
        All.Where(candidate => candidate != language).ToArray();
}

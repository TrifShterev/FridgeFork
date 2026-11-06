using System.Text;

namespace FridgeFork.Application.Translation.Glossary;

/// <summary>What a glossary entry covers.</summary>
public enum GlossaryKind
{
    /// <summary>Units and measures ("с.л." is "tbsp" / "rkl").</summary>
    Unit = 0,

    /// <summary>Cooking verbs and fixed cooking phrases, in the imperative as used in steps.</summary>
    Verb = 1,

    /// <summary>Common ingredients. These carry a product category and a pantry-staple flag.</summary>
    Ingredient = 2,
}

/// <summary>
/// One fixed term in all three languages. <c>Note</c> (English) clarifies the term for the model. For
/// <see cref="GlossaryKind.Ingredient"/> entries, <c>Category</c> is a <see cref="ClassificationVocabulary.ProductCategory"/>
/// code; it serves as a classification example and as the fake classifier's lookup.
/// </summary>
public sealed record GlossaryEntry(
    GlossaryKind Kind,
    string Bg,
    string En,
    string Fi,
    string? Note = null,
    string? Category = null,
    bool IsPantryStaple = false)
{
    public string Term(TranslationLanguage language) => language switch
    {
        TranslationLanguage.Bg => Bg,
        TranslationLanguage.En => En,
        TranslationLanguage.Fi => Fi,
        _ => throw new ArgumentOutOfRangeException(nameof(language), language, "Unsupported language."),
    };
}

/// <summary>
/// The fixed translation glossary: units, cooking verbs and common ingredients in BG, EN and FI. It is trusted data
/// that ships in code, so it may go in the system instruction. Entries are checked once, at construction.
/// </summary>
public sealed class TranslationGlossary
{
    public const int MaxTermLength = 60;

    private static readonly (GlossaryKind Kind, string Heading)[] Sections =
    [
        (GlossaryKind.Unit, "Units and measures"),
        (GlossaryKind.Verb, "Cooking verbs and phrases"),
        (GlossaryKind.Ingredient, "Ingredients"),
    ];

    /// <summary>The glossary that ships with FridgeFork.</summary>
    public static TranslationGlossary Default { get; } = new(GlossaryData.Entries);

    public TranslationGlossary(IEnumerable<GlossaryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Entries = entries.ToArray();
        var problems = Validate(Entries);
        if (problems.Count > 0)
        {
            throw new ArgumentException("Invalid glossary: " + string.Join(" ", problems), nameof(entries));
        }
    }

    public IReadOnlyList<GlossaryEntry> Entries { get; }

    public IEnumerable<GlossaryEntry> OfKind(GlossaryKind kind) => Entries.Where(entry => entry.Kind == kind);

    /// <summary>
    /// Every problem in a list of entries (an empty list means the entries are valid). The checks are: terms are
    /// non-empty, trimmed, single-line and at most <see cref="MaxTermLength"/> characters; (Kind, Bg) is unique;
    /// ingredient categories come from the vocabulary; non-ingredients carry no category or staple flag.
    /// </summary>
    public static IReadOnlyList<string> Validate(IReadOnlyList<GlossaryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var problems = new List<string>();
        var seen = new HashSet<(GlossaryKind, string)>();

        foreach (var entry in entries)
        {
            if (entry is null)
            {
                problems.Add("A glossary entry is null.");
                continue;
            }

            foreach (var language in TranslationLanguages.All)
            {
                var term = entry.Term(language);
                if (string.IsNullOrWhiteSpace(term) || term != term.Trim() || term.Length > MaxTermLength || term.Any(char.IsControl))
                {
                    problems.Add($"Entry '{entry.Bg}' has an invalid {language.ToIsoCode()} term.");
                }
            }

            if (!seen.Add((entry.Kind, entry.Bg?.ToUpperInvariant() ?? string.Empty)))
            {
                problems.Add($"Entry '{entry.Bg}' ({entry.Kind}) is duplicated.");
            }

            if (entry.Kind == GlossaryKind.Ingredient)
            {
                if (entry.Category is null || !ClassificationVocabulary.ProductCategory.All.Contains(entry.Category))
                {
                    problems.Add($"Ingredient '{entry.Bg}' has an unknown category '{entry.Category}'.");
                }
            }
            else if (entry.Category is not null || entry.IsPantryStaple)
            {
                problems.Add($"Entry '{entry.Bg}' is not an ingredient but has a category or staple flag.");
            }
        }

        return problems;
    }

    /// <summary>
    /// The glossary as prompt text for one direction, e.g. <c>- с.л. → tbsp (tablespoon, 15 ml)</c>, grouped by kind,
    /// always in the same order. The output is deterministic, so identical prompt prefixes can benefit from provider-side caching.
    /// </summary>
    public string FormatForPrompt(TranslationLanguage source, TranslationLanguage target, params GlossaryKind[] kinds)
    {
        var include = kinds.Length == 0 ? [GlossaryKind.Unit, GlossaryKind.Verb, GlossaryKind.Ingredient] : kinds;
        var builder = new StringBuilder();
        foreach (var (kind, heading) in Sections)
        {
            if (!include.Contains(kind))
            {
                continue;
            }

            builder.Append(heading).Append(':').Append('\n');
            foreach (var entry in OfKind(kind))
            {
                builder.Append("- ").Append(entry.Term(source)).Append(" → ").Append(entry.Term(target));
                if (entry.Note is not null)
                {
                    builder.Append(" (").Append(entry.Note).Append(')');
                }

                builder.Append('\n');
            }
        }

        return builder.ToString().TrimEnd('\n');
    }

    /// <summary>
    /// The glossary as prompt text for a request whose source language is not known yet: one line per term with all three
    /// languages, e.g. <c>- с.л. | tbsp | rkl (tablespoon, 15 ml)</c>, in the order bg | en | fi. Deterministic, like
    /// <see cref="FormatForPrompt"/>.
    /// </summary>
    public string FormatAllLanguagesForPrompt(params GlossaryKind[] kinds)
    {
        var include = kinds.Length == 0 ? [GlossaryKind.Unit, GlossaryKind.Verb, GlossaryKind.Ingredient] : kinds;
        var builder = new StringBuilder();
        foreach (var (kind, heading) in Sections)
        {
            if (!include.Contains(kind))
            {
                continue;
            }

            builder.Append(heading).Append(':').Append('\n');
            foreach (var entry in OfKind(kind))
            {
                builder.Append("- ").Append(entry.Bg).Append(" | ").Append(entry.En).Append(" | ").Append(entry.Fi);
                if (entry.Note is not null)
                {
                    builder.Append(" (").Append(entry.Note).Append(')');
                }

                builder.Append('\n');
            }
        }

        return builder.ToString().TrimEnd('\n');
    }

    /// <summary>
    /// The ingredient entry that best matches a product name in <paramref name="language"/>, or null. A match is a
    /// term at a word start: the whole term, or (for terms of 5+ characters) the term minus its last letter, which
    /// is a crude stem for plurals such as "домати" or "яйца". The longest match wins. This is a heuristic, used for
    /// fake classification and hints. It is not authoritative.
    /// </summary>
    public GlossaryEntry? FindIngredient(string? name, TranslationLanguage language)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var haystack = " " + name.Trim().ToUpperInvariant();
        GlossaryEntry? best = null;
        var bestLength = 0;
        foreach (var entry in OfKind(GlossaryKind.Ingredient))
        {
            var term = entry.Term(language).ToUpperInvariant();
            var stem = term.Length >= 5 ? term[..^1] : term;
            if (stem.Length > bestLength && haystack.Contains(" " + stem, StringComparison.Ordinal))
            {
                best = entry;
                bestLength = stem.Length;
            }
        }

        return best;
    }
}

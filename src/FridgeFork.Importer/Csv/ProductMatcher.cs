using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Csv;

/// <summary>
/// Matches English product names from the structurer to products already in the database, by their EN translation
/// name or synonyms (case-insensitive, trimmed, plural/singular tolerant). A name match beats a synonym match.
/// <para>
/// TODO: the singular rules were copied to <c>FridgeFork.Application.Products.Matching.ProductNameKeys</c> (used by the
/// SnapMyFridge resolver). Switch to it once the importer tests confirm that the key folding (accents, punctuation) is
/// identical; it was left alone so the import behaviour does not change.
/// </para>
/// </summary>
internal sealed class ProductMatcher
{
    private readonly Dictionary<string, Guid> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> _bySynonym = new(StringComparer.Ordinal);

    /// <summary>Products known to the matcher (those with an EN translation).</summary>
    public int ProductCount { get; private set; }

    public static async Task<ProductMatcher> LoadAsync(FridgeForkDbContext db, CancellationToken cancellationToken)
    {
        var products = await db.Products
            .AsNoTracking()
            .Include(p => p.Translations.Where(t => t.Lang == Language.En))
            .ToListAsync(cancellationToken);

        // Deterministic: older / lower external ids win a tie.
        var ordered = products
            .Where(p => p.Translations.Count > 0)
            .OrderBy(p => p.ExternalId ?? "￿", StringComparer.Ordinal)
            .ThenBy(p => p.Id)
            .ToList();

        var matcher = new ProductMatcher { ProductCount = ordered.Count };
        foreach (var product in ordered)
        {
            var en = product.Translations[0];
            matcher.Add(matcher._byName, [en.Name], product.Id);
            matcher.Add(matcher._bySynonym, en.Synonyms, product.Id);
        }

        // Singular forms of database names rank below every exact spelling.
        foreach (var product in ordered)
        {
            var en = product.Translations[0];
            matcher.AddSingulars(matcher._byName, [en.Name], product.Id);
            matcher.AddSingulars(matcher._bySynonym, en.Synonyms, product.Id);
        }

        return matcher;
    }

    /// <summary>For tests and dry runs: a matcher over explicit (id, name, synonyms) entries.</summary>
    public static ProductMatcher Of(IEnumerable<(Guid Id, string Name, string[] Synonyms)> products)
    {
        var list = products.ToList();
        var matcher = new ProductMatcher { ProductCount = list.Count };
        foreach (var (id, name, synonyms) in list)
        {
            matcher.Add(matcher._byName, [name], id);
            matcher.Add(matcher._bySynonym, synonyms, id);
        }

        foreach (var (id, name, synonyms) in list)
        {
            matcher.AddSingulars(matcher._byName, [name], id);
            matcher.AddSingulars(matcher._bySynonym, synonyms, id);
        }

        return matcher;
    }

    public Guid? Match(string name)
    {
        var normalised = Normalise(name);
        if (normalised.Length == 0)
        {
            return null;
        }

        var variants = new[] { normalised, Singular(normalised) };
        foreach (var variant in variants)
        {
            if (_byName.TryGetValue(variant, out var id))
            {
                return id;
            }
        }

        foreach (var variant in variants)
        {
            if (_bySynonym.TryGetValue(variant, out var id))
            {
                return id;
            }
        }

        return null;
    }

    public static string Normalise(string? name) => CsvText.CleanLine(name).ToLowerInvariant();

    /// <summary>A simple English singular of the last word ("tomatoes" to "tomato", "cherries" to "cherry", "carrots" to "carrot").</summary>
    public static string Singular(string name)
    {
        var space = name.LastIndexOf(' ');
        var head = name[..(space + 1)];
        var word = name[(space + 1)..];
        if (word.Length <= 3)
        {
            return name;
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
        else if (word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal) && !word.EndsWith("us", StringComparison.Ordinal) && !word.EndsWith("is", StringComparison.Ordinal))
        {
            singular = word[..^1];
        }
        else
        {
            singular = word;
        }

        return head + singular;
    }

    private void Add(Dictionary<string, Guid> index, IEnumerable<string> names, Guid id)
    {
        foreach (var name in names)
        {
            var key = Normalise(name);
            if (key.Length > 0)
            {
                index.TryAdd(key, id);
            }
        }
    }

    private void AddSingulars(Dictionary<string, Guid> index, IEnumerable<string> names, Guid id)
    {
        foreach (var name in names)
        {
            var key = Normalise(name);
            if (key.Length > 0)
            {
                index.TryAdd(Singular(key), id);
            }
        }
    }
}

using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Suggestions.Local;

/// <summary>
/// Accent- and case-insensitive prefix search over product names and synonyms in one language. A query matches
/// when it is a prefix of the whole folded name or synonym, or of any word in it ("chee" finds "cream cheese").
/// Built once per index version: a sorted array of word-start suffixes, searched by binary search.
/// </summary>
public sealed class ProductSearchIndex
{
    private readonly Entry[] _entries;
    private readonly IndexedProduct[] _byUsage;

    internal ProductSearchIndex(Language language, IEnumerable<IndexedProduct> products)
    {
        Language = language;
        var entries = new List<Entry>();
        var searchable = new List<IndexedProduct>();
        foreach (var product in products)
        {
            if (!product.IsSearchable(language))
            {
                continue;
            }

            searchable.Add(product);
            var name = product.Names[language];
            AddEntries(entries, product, name.Name, isSynonym: false);
            foreach (var synonym in name.Synonyms)
            {
                AddEntries(entries, product, synonym, isSynonym: true);
            }
        }

        entries.Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key));
        _entries = [.. entries];
        _byUsage = [.. searchable
            .OrderByDescending(p => p.UsageCount)
            .ThenBy(p => TextFolding.Fold(p.NameIn(language)), StringComparer.Ordinal)
            .ThenBy(p => p.Id)];
    }

    public Language Language { get; }

    /// <summary>
    /// Finds up to <paramref name="limit"/> products. An empty <paramref name="query"/> lists products by how many
    /// listed recipes use them (the quick-add order). Ranking: exact name, name prefix, synonym prefix, word prefix
    /// in the name, word prefix in a synonym; then usage (desc), then name.
    /// </summary>
    public IReadOnlyList<ProductSearchHit> Search(string? query, ProductCategory? category, int limit)
    {
        if (limit <= 0)
        {
            return [];
        }

        var folded = TextFolding.Fold(query);
        if (folded.Length == 0)
        {
            return [.. _byUsage
                .Where(p => category is null || p.Category == category)
                .Take(limit)
                .Select(p => new ProductSearchHit(p, p.NameIn(Language), null))];
        }

        var best = new Dictionary<Guid, (int Rank, Entry Entry)>();
        for (var i = LowerBound(folded); i < _entries.Length && _entries[i].Key.StartsWith(folded, StringComparison.Ordinal); i++)
        {
            var entry = _entries[i];
            if (category is not null && entry.Product.Category != category)
            {
                continue;
            }

            var rank = entry switch
            {
                { IsSynonym: false, AtStart: true } when entry.Key.Length == folded.Length => 0,
                { IsSynonym: false, AtStart: true } => 1,
                { IsSynonym: true, AtStart: true } => 2,
                { IsSynonym: false } => 3,
                _ => 4,
            };

            if (!best.TryGetValue(entry.Product.Id, out var current) || rank < current.Rank)
            {
                best[entry.Product.Id] = (rank, entry);
            }
        }

        return [.. best.Values
            .OrderBy(h => h.Rank)
            .ThenByDescending(h => h.Entry.Product.UsageCount)
            .ThenBy(h => h.Entry.Product.NameIn(Language).Length)
            .ThenBy(h => TextFolding.Fold(h.Entry.Product.NameIn(Language)), StringComparer.Ordinal)
            .ThenBy(h => h.Entry.Product.Id)
            .Take(limit)
            .Select(h => new ProductSearchHit(h.Entry.Product, h.Entry.Product.NameIn(Language), h.Entry.IsSynonym ? h.Entry.Text : null))];
    }

    private static void AddEntries(List<Entry> entries, IndexedProduct product, string text, bool isSynonym)
    {
        var key = TextFolding.Fold(text);
        if (key.Length == 0)
        {
            return;
        }

        entries.Add(new Entry(key, product, text, isSynonym, AtStart: true));
        for (var i = 1; i < key.Length; i++)
        {
            if (key[i - 1] == ' ')
            {
                entries.Add(new Entry(key[i..], product, text, isSynonym, AtStart: false));
            }
        }
    }

    private int LowerBound(string key)
    {
        int low = 0, high = _entries.Length;
        while (low < high)
        {
            var mid = low + ((high - low) / 2);
            if (string.CompareOrdinal(_entries[mid].Key, key) < 0)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        return low;
    }

    private sealed record Entry(string Key, IndexedProduct Product, string Text, bool IsSynonym, bool AtStart);
}

/// <summary>One product search result.</summary>
/// <param name="Product">The product.</param>
/// <param name="Name">Its name in the search language.</param>
/// <param name="MatchedSynonym">The synonym that matched, when the match was on a synonym rather than the name.</param>
public sealed record ProductSearchHit(IndexedProduct Product, string Name, string? MatchedSynonym);

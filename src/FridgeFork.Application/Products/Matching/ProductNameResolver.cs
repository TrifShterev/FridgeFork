using System.Runtime.CompilerServices;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Vision;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Fridge;

namespace FridgeFork.Application.Products.Matching;

/// <summary>
/// Resolves a generic English label (from the vision model) to a catalogue product, in memory over the current
/// <see cref="CatalogueIndex"/> version (AGENTS.md rule 6: no database query per scan). Only <see cref="ProductStatus.Active"/>
/// products are candidates. The label is untrusted plain text and is only used as a lookup key.
/// </summary>
public interface IProductNameResolver
{
    /// <summary>
    /// Resolves <paramref name="label"/>; <paramref name="hint"/> (the model's category) only breaks ties. Throws
    /// <see cref="Common.CatalogueNotReadyException"/> before the catalogue has loaded.
    /// </summary>
    ProductResolution Resolve(string label, VisionCategory hint);
}

/// <summary>The outcome of <see cref="IProductNameResolver.Resolve"/>.</summary>
/// <param name="Kind">How the label matched (<see cref="DetectionMatchKind.None"/> when it did not).</param>
/// <param name="Best">The best product, or null when <see cref="DetectionMatchKind.None"/>.</param>
/// <param name="Alternatives">Up to three other candidates in rank order (never including <paramref name="Best"/>).</param>
public sealed record ProductResolution(DetectionMatchKind Kind, IndexedProduct? Best, IReadOnlyList<IndexedProduct> Alternatives)
{
    public static ProductResolution Unmatched { get; } = new(DetectionMatchKind.None, null, []);
}

/// <summary>
/// <see cref="IProductNameResolver"/>. The lookup tables are built once per <see cref="CatalogueData"/> version (on first
/// use) and dropped with it. Steps, first hit wins:
/// <list type="number">
/// <item><b>Exact</b>: the folded label, or its singular, equals the folded English name (or its singular) of exactly one
/// product.</item>
/// <item><b>Synonym</b>: the same against English synonyms.</item>
/// <item><b>Generalised</b>: the label without leading qualifier words ("cherry tomato" → "tomato", "fresh whole milk" →
/// "whole milk" → "milk") matches a name, then a synonym; longest remainder first.</item>
/// <item><b>Fuzzy</b>: names and synonyms within one edit (both 5+ letters), ending with the whole label ("pepper" → "bell
/// pepper"), or with trigram similarity ≥ 0.6; up to three candidates.</item>
/// <item>Otherwise <see cref="DetectionMatchKind.None"/>.</item>
/// </list>
/// A tie between products at steps 1–3 is broken by the category hint; a tie that remains is reported as Fuzzy with the
/// tied products as candidates. English names and synonyms are used whatever their review status (matching is internal;
/// only shown names are ever displayed).
/// </summary>
public sealed class ProductNameResolver(CatalogueIndex index) : IProductNameResolver
{
    /// <summary>The most candidates a fuzzy match offers (best + alternatives).</summary>
    public const int MaxCandidates = 3;

    /// <summary>The most alternatives offered next to the best product.</summary>
    public const int MaxAlternatives = 3;

    /// <summary>Trigram similarity at or above which a name is a fuzzy candidate.</summary>
    public const double MinSimilarity = 0.6;

    /// <summary>The shortest key (in characters) for the one-edit rule.</summary>
    public const int MinEditDistanceLength = 5;

    /// <summary>The fuzzy score of a product whose name ends with the whole label ("pepper" → "bell pepper").</summary>
    public const double HeadNounScore = 0.65;

    private readonly ConditionalWeakTable<CatalogueData, Lookup> _lookups = [];

    public ProductResolution Resolve(string label, VisionCategory hint)
    {
        var data = index.Current;
        var lookup = _lookups.GetValue(data, static d => new Lookup(d));
        return lookup.Resolve(label, CategoryOf(hint));
    }

    /// <summary>The catalogue category the model's category points to, or null when it says nothing useful.</summary>
    public static ProductCategory? CategoryOf(VisionCategory hint) => hint switch
    {
        VisionCategory.DairyAndEggs => ProductCategory.DairyAndEggs,
        VisionCategory.Vegetables or VisionCategory.Fruit => ProductCategory.Vegetables,
        VisionCategory.MeatAndFish => ProductCategory.MeatAndFish,
        VisionCategory.Pantry or VisionCategory.Drinks => ProductCategory.Pantry,
        _ => null,
    };

    private sealed class Lookup
    {
        private readonly Dictionary<string, List<IndexedProduct>> _byName = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<IndexedProduct>> _bySynonym = new(StringComparer.Ordinal);
        private readonly List<(string Key, HashSet<string> Grams, IndexedProduct Product)> _fuzzy = [];

        public Lookup(CatalogueData data)
        {
            // Deterministic order: most used first, then by id.
            var products = data.ProductRows.Values
                .Where(row => row.Status == ProductStatus.Active && data.Products.ContainsKey(row.Id))
                .OrderByDescending(row => data.Products[row.Id].UsageCount)
                .ThenBy(row => row.Id);

            var seenFuzzy = new HashSet<(string, Guid)>();
            foreach (var row in products)
            {
                var product = data.Products[row.Id];
                foreach (var name in row.Names.Where(n => n.Lang == Language.En))
                {
                    Add(_byName, name.Name, product, seenFuzzy);
                    foreach (var synonym in name.Synonyms)
                    {
                        Add(_bySynonym, synonym, product, seenFuzzy);
                    }
                }
            }
        }

        public ProductResolution Resolve(string label, ProductCategory? hint)
        {
            var key = ProductNameKeys.Key(label);
            if (key.Length == 0)
            {
                return ProductResolution.Unmatched;
            }

            var grams = ProductNameKeys.Trigrams(key);

            if (Find(_byName, key) is { Count: > 0 } byName)
            {
                return Decide(DetectionMatchKind.Exact, byName, hint, key, grams);
            }

            if (Find(_bySynonym, key) is { Count: > 0 } bySynonym)
            {
                return Decide(DetectionMatchKind.Synonym, bySynonym, hint, key, grams);
            }

            var words = key.Split(' ');
            for (var skip = 1; skip < words.Length; skip++)
            {
                var rest = string.Join(' ', words[skip..]);
                var hits = Find(_byName, rest);
                if (hits.Count == 0)
                {
                    hits = Find(_bySynonym, rest);
                }

                if (hits.Count > 0)
                {
                    return Decide(DetectionMatchKind.Generalised, hits, hint, key, grams);
                }
            }

            var fuzzy = Fuzzy(key, grams, hint, exclude: null);
            return fuzzy.Count == 0
                ? ProductResolution.Unmatched
                : new ProductResolution(DetectionMatchKind.Fuzzy, fuzzy[0], [.. fuzzy.Skip(1).Take(MaxCandidates - 1)]);
        }

        /// <summary>A single hit (or one left after the category hint) wins; a remaining tie is Fuzzy.</summary>
        private ProductResolution Decide(
            DetectionMatchKind kind,
            List<IndexedProduct> hits,
            ProductCategory? hint,
            string key,
            HashSet<string> grams)
        {
            var winners = hits;
            if (hits.Count > 1 && hint is { } category)
            {
                var sameCategory = hits.Where(p => p.Category == category).ToList();
                if (sameCategory.Count > 0)
                {
                    winners = sameCategory;
                }
            }

            if (winners.Count == 1)
            {
                var best = winners[0];
                var alternatives = kind is DetectionMatchKind.Exact or DetectionMatchKind.Synonym
                    ? hits.Where(p => p.Id != best.Id).Take(MaxAlternatives).ToList()
                    : [.. hits.Where(p => p.Id != best.Id).Concat(Fuzzy(key, grams, hint, exclude: best.Id)).DistinctBy(p => p.Id).Take(MaxAlternatives)];
                return new ProductResolution(kind, best, alternatives);
            }

            // A tie: the tied products are the candidates, best first.
            return new ProductResolution(DetectionMatchKind.Fuzzy, winners[0], [.. winners.Skip(1).Take(MaxCandidates - 1)]);
        }

        private List<IndexedProduct> Fuzzy(string key, HashSet<string> grams, ProductCategory? hint, Guid? exclude)
        {
            var scores = new Dictionary<Guid, (double Score, IndexedProduct Product)>();
            foreach (var (candidateKey, candidateGrams, product) in _fuzzy)
            {
                if (product.Id == exclude)
                {
                    continue;
                }

                // Jaccard >= 0.6 needs the smaller set at least 0.6 of the larger.
                var small = Math.Min(grams.Count, candidateGrams.Count);
                var large = Math.Max(grams.Count, candidateGrams.Count);
                var oneEdit = key.Length >= MinEditDistanceLength && candidateKey.Length >= MinEditDistanceLength
                    && ProductNameKeys.WithinOneEdit(key, candidateKey);
                double score;
                if (oneEdit)
                {
                    score = 1.0;
                }
                else if (candidateKey.EndsWith(" " + key, StringComparison.Ordinal)
                    || ProductNameKeys.Singular(candidateKey).EndsWith(" " + ProductNameKeys.Singular(key), StringComparison.Ordinal))
                {
                    // The label is the head noun of a more specific product ("pepper" → bell pepper, black pepper).
                    score = HeadNounScore;
                }
                else if (small >= MinSimilarity * large)
                {
                    score = ProductNameKeys.Similarity(grams, candidateGrams);
                    if (score < MinSimilarity)
                    {
                        continue;
                    }
                }
                else
                {
                    continue;
                }

                if (!scores.TryGetValue(product.Id, out var current) || score > current.Score)
                {
                    scores[product.Id] = (score, product);
                }
            }

            return
            [
                .. scores.Values
                    .OrderByDescending(s => s.Score)
                    .ThenByDescending(s => hint is { } category && s.Product.Category == category)
                    .ThenByDescending(s => s.Product.UsageCount)
                    .ThenBy(s => s.Product.Id)
                    .Select(s => s.Product)
                    .Take(MaxCandidates),
            ];
        }

        private static List<IndexedProduct> Find(Dictionary<string, List<IndexedProduct>> table, string key)
        {
            List<IndexedProduct>? found = null;
            foreach (var variant in ProductNameKeys.Variants(key))
            {
                if (table.TryGetValue(variant, out var hits))
                {
                    found ??= [];
                    foreach (var hit in hits)
                    {
                        if (!found.Exists(p => p.Id == hit.Id))
                        {
                            found.Add(hit);
                        }
                    }
                }
            }

            return found ?? [];
        }

        private void Add(
            Dictionary<string, List<IndexedProduct>> table,
            string? text,
            IndexedProduct product,
            HashSet<(string, Guid)> seenFuzzy)
        {
            var key = ProductNameKeys.Key(text);
            if (key.Length == 0)
            {
                return;
            }

            foreach (var variant in ProductNameKeys.Variants(key))
            {
                if (!table.TryGetValue(variant, out var list))
                {
                    table[variant] = list = [];
                }

                if (!list.Exists(p => p.Id == product.Id))
                {
                    list.Add(product);
                }
            }

            if (seenFuzzy.Add((key, product.Id)))
            {
                _fuzzy.Add((key, ProductNameKeys.Trigrams(key), product));
            }
        }
    }
}

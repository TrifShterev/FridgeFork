using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence;

/// <summary>A reference food in memory: the values a candidate summary needs and the names for display.</summary>
public sealed record IndexedFood(
    Guid Id,
    string Source,
    string SourceFoodId,
    FoodState State,
    bool IsDish,
    decimal EnergyKcal,
    decimal? ProteinG,
    decimal? FatG,
    decimal? CarbohydrateG,
    string? EnName,
    string? FiName,
    string? BgName);

public enum MatchTier
{
    Head = 0,
    AllTokens = 1,
    Synonym = 2,
    Exact = 3,
}

/// <summary>One ranked candidate food for a product.</summary>
public sealed record FoodCandidate(int FoodIndex, MatchTier Tier, int BaseScore, int Rank);

/// <summary>The names of one product, for matching (plan section 8: deterministic scoring with the existing TextFolding).</summary>
public sealed record FoodSearchNames(
    IReadOnlyList<string> Bg,
    IReadOnlyList<string> BgSynonyms,
    IReadOnlyList<string> En,
    IReadOnlyList<string> EnSynonyms,
    IReadOnlyList<string> Fi,
    IReadOnlyList<string> FiSynonyms)
{
    /// <summary>The names of a product from its translations (any status; blank names skipped).</summary>
    public static FoodSearchNames From(IEnumerable<(Language Lang, string Name, IReadOnlyList<string> Synonyms)> translations)
    {
        ArgumentNullException.ThrowIfNull(translations);
        var list = translations.ToList();
        IReadOnlyList<string> Primary(Language l) => list.Where(t => t.Lang == l && !string.IsNullOrWhiteSpace(t.Name)).Select(t => t.Name).ToList();
        IReadOnlyList<string> Syn(Language l) => list.Where(t => t.Lang == l).SelectMany(t => t.Synonyms).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        return new FoodSearchNames(Primary(Language.Bg), Syn(Language.Bg), Primary(Language.En), Syn(Language.En), Primary(Language.Fi), Syn(Language.Fi));
    }
}

/// <summary>
/// An in-memory index over the usable reference foods (not retired, not energy-flagged, with energy): exact keys and an inverted
/// token index per language. Bulgarian names match only НЦОЗА, English names Fineli EN and USDA, Finnish names Fineli FI.
/// </summary>
public sealed class NutritionFoodIndex
{
    private const int MaxCandidates = 8;

    // Trailing source segments that only say the food is in its plain state ("Onions, raw").
    private static readonly HashSet<string> PlainSegments = new(StringComparer.Ordinal)
    {
        "raw", "fresh", "uncooked", "all varieties", "all commercial varieties", "whole", "average", "mature seeds",
    };

    private static readonly HashSet<string> NoiseTokens = new(StringComparer.Ordinal) { "raw", "fresh", "uncooked", "the", "of", "and", "with", "or" };

    private sealed record Entry(int FoodIndex, Language Lang, string Full, string Stripped, string[] Tokens, string[] HeadTokens);

    private readonly List<IndexedFood> _foods = [];
    private readonly List<Entry> _entries = [];
    private readonly Dictionary<(Language, string), List<int>> _exact = [];
    private readonly Dictionary<(Language, string), List<int>> _postings = [];

    public IReadOnlyList<IndexedFood> Foods => _foods;

    public static async Task<NutritionFoodIndex> LoadAsync(FridgeForkDbContext db, CancellationToken ct)
    {
        var sources = await db.NutritionSources.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Code, ct);
        var foods = await db.FoodNutrition.AsNoTracking()
            .Where(f => !f.IsRetired && !f.IsEnergyFlagged && f.EnergyKcal != null)
            .Select(f => new { f.Id, f.SourceId, f.SourceFoodId, f.State, f.IsDish, Kcal = f.EnergyKcal!.Value, f.ProteinG, f.FatG, f.CarbohydrateG })
            .ToListAsync(ct);
        var usable = foods.Select(f => f.Id).ToHashSet();
        var names = (await db.FoodNutritionNames.AsNoTracking().Select(n => new { n.FoodNutritionId, n.Lang, n.Name, n.IsAlias }).ToListAsync(ct))
            .Where(n => usable.Contains(n.FoodNutritionId))
            .GroupBy(n => n.FoodNutritionId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var index = new NutritionFoodIndex();
        foreach (var f in foods)
        {
            var source = sources.GetValueOrDefault(f.SourceId, "?");
            var own = names.GetValueOrDefault(f.Id) ?? [];
            string? Pick(Language lang) => own.Where(n => n.Lang == lang && !n.IsAlias).Select(n => n.Name).FirstOrDefault()
                ?? own.Where(n => n.Lang == lang).Select(n => n.Name).FirstOrDefault();
            var foodIndex = index._foods.Count;
            index._foods.Add(new IndexedFood(f.Id, source, f.SourceFoodId, f.State, f.IsDish, f.Kcal, f.ProteinG, f.FatG, f.CarbohydrateG, Pick(Language.En), Pick(Language.Fi), Pick(Language.Bg)));
            foreach (var n in own)
            {
                // НЦОЗА English names are not used: Bulgarian products match it by their Bulgarian names only.
                if (source == "ncpha" && n.Lang != Language.Bg)
                {
                    continue;
                }

                index.AddEntry(foodIndex, n.Lang, n.Name);
            }
        }

        return index;
    }

    private void AddEntry(int foodIndex, Language lang, string name)
    {
        var segments = name.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return;
        }

        var kept = segments.Where((s, i) => i == 0 || !PlainSegments.Contains(TextFolding.Fold(s))).ToArray();
        var full = Key(lang, TextFolding.Fold(name));
        var stripped = Key(lang, TextFolding.Fold(string.Join(' ', kept)));
        var tokens = Tokens(lang, string.Join(' ', kept));
        var head = Tokens(lang, segments[0]);
        if (tokens.Length == 0)
        {
            return;
        }

        var entryIndex = _entries.Count;
        _entries.Add(new Entry(foodIndex, lang, full, stripped, tokens, head));
        AddTo(_exact, (lang, full), entryIndex);
        if (stripped != full)
        {
            AddTo(_exact, (lang, stripped), entryIndex);
        }

        foreach (var token in tokens.Distinct())
        {
            AddTo(_postings, (lang, token), entryIndex);
        }
    }

    private static void AddTo(Dictionary<(Language, string), List<int>> map, (Language, string) key, int value)
    {
        if (!map.TryGetValue(key, out var list))
        {
            map[key] = list = [];
        }

        list.Add(value);
    }

    // ------------------------------------------------------------------ text

    private static string Key(Language lang, string folded) => string.Join(' ', Tokens(lang, folded));

    public static string[] Tokens(Language lang, string text) =>
        TextFolding.Fold(text).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !NoiseTokens.Contains(t))
            .Select(t => Stem(lang, t))
            .ToArray();

    private static string Stem(Language lang, string t)
    {
        switch (lang)
        {
            case Language.En when t.Length > 3:
                if (t.EndsWith("ies", StringComparison.Ordinal))
                {
                    return t[..^3] + "y";
                }

                if (t.EndsWith("oes", StringComparison.Ordinal) || t.EndsWith("ches", StringComparison.Ordinal) || t.EndsWith("shes", StringComparison.Ordinal) || t.EndsWith("sses", StringComparison.Ordinal) || t.EndsWith("xes", StringComparison.Ordinal))
                {
                    return t[..^2];
                }

                return t.EndsWith('s') && !t.EndsWith("ss", StringComparison.Ordinal) ? t[..^1] : t;
            case Language.Bg when t.Length > 4 && "иаяео".Contains(t[^1], StringComparison.Ordinal):
                return t[..^1];
            default:
                return t;
        }
    }

    // ------------------------------------------------------------------ search

    /// <summary>The ranked candidate foods for a product, best first, at most <paramref name="max"/>.</summary>
    public List<FoodCandidate> Search(FoodSearchNames names, int max = MaxCandidates)
    {
        var best = new Dictionary<int, (MatchTier Tier, int Score)>();
        void Offer(int foodIndex, MatchTier tier, int score)
        {
            if (!best.TryGetValue(foodIndex, out var cur) || score > cur.Score)
            {
                best[foodIndex] = (tier, score);
            }
        }

        Run(Language.Bg, names.Bg, names.BgSynonyms, Offer);
        Run(Language.En, names.En, names.EnSynonyms, Offer);
        Run(Language.Fi, names.Fi, names.FiSynonyms, Offer);

        // Never offer a dish for a basic ingredient: dishes stay only when no real food scores at all.
        var hasPlainFood = best.Any(p => !_foods[p.Key].IsDish && p.Value.Score >= 45);
        var ranked = best
            .Where(p => !hasPlainFood || !_foods[p.Key].IsDish)
            .Select(p => new FoodCandidate(p.Key, p.Value.Tier, p.Value.Score, p.Value.Score + Bonus(_foods[p.Key], p.Value.Tier)))
            .OrderByDescending(c => c.Rank)
            .ThenBy(c => _foods[c.FoodIndex].Source, StringComparer.Ordinal)
            .ThenBy(c => _foods[c.FoodIndex].SourceFoodId, StringComparer.Ordinal)
            .Take(max)
            .ToList();
        return ranked;
    }

    private static int Bonus(IndexedFood food, MatchTier tier)
    {
        var state = food.State switch
        {
            FoodState.Raw => 6,
            FoodState.Unknown => 0,
            _ => -10,
        };
        var source = food.Source switch
        {
            "fineli" => 4,
            "ncpha" => 3,
            "usda-foundation" => 3,
            "usda-sr" => 2,
            _ => 0,
        };
        var dish = food.IsDish ? -25 : 0;
        return state + source + dish;
    }

    private void Run(Language lang, IReadOnlyList<string> primary, IReadOnlyList<string> synonyms, Action<int, MatchTier, int> offer)
    {
        foreach (var (name, isSynonym) in primary.Select(n => (n, false)).Concat(synonyms.Select(n => (n, true))))
        {
            var tokens = Tokens(lang, name);
            if (tokens.Length == 0)
            {
                continue;
            }

            var key = string.Join(' ', tokens);
            if (_exact.TryGetValue((lang, key), out var exact))
            {
                foreach (var e in exact)
                {
                    offer(_entries[e].FoodIndex, isSynonym ? MatchTier.Synonym : MatchTier.Exact, isSynonym ? 95 : 100);
                }
            }

            var wanted = tokens.Distinct().ToArray();
            List<int>? smallest = null;
            foreach (var token in wanted)
            {
                if (!_postings.TryGetValue((lang, token), out var posting))
                {
                    smallest = null;
                    break;
                }

                if (smallest is null || posting.Count < smallest.Count)
                {
                    smallest = posting;
                }
            }

            if (smallest is not null)
            {
                foreach (var e in smallest)
                {
                    var entry = _entries[e];
                    if (wanted.All(t => Array.IndexOf(entry.Tokens, t) >= 0))
                    {
                        var extra = Math.Max(0, entry.Tokens.Length - wanted.Length);
                        offer(entry.FoodIndex, MatchTier.AllTokens, Math.Max(55, 88 - (6 * extra)) - (isSynonym ? 2 : 0));
                    }
                }
            }

            if (tokens.Length > 1)
            {
                var headToken = tokens[^1];
                if (_postings.TryGetValue((lang, headToken), out var headPosting))
                {
                    foreach (var e in headPosting)
                    {
                        var entry = _entries[e];
                        if (Array.IndexOf(entry.HeadTokens, headToken) >= 0)
                        {
                            offer(entry.FoodIndex, MatchTier.Head, Math.Max(25, 45 - (3 * Math.Max(0, entry.HeadTokens.Length - 1))));
                        }
                    }
                }
            }
        }
    }

    /// <summary>Same-source exact ties make an Exact match ambiguous.</summary>
    public bool IsUnambiguousExact(List<FoodCandidate> ranked)
    {
        if (ranked.Count == 0 || ranked[0].Tier is not (MatchTier.Exact or MatchTier.Synonym))
        {
            return false;
        }

        var top = _foods[ranked[0].FoodIndex];
        if (top.IsDish)
        {
            return false;
        }

        return !ranked.Skip(1).Any(c => c.Tier == ranked[0].Tier && _foods[c.FoodIndex].Source == top.Source);
    }
}

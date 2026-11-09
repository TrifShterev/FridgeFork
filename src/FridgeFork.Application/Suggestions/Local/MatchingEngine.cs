using FridgeFork.Application.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Suggestions.Local;

/// <summary>Scoring weights of the <see cref="MatchingEngine"/>. The defaults are the product rules.</summary>
public sealed record MatchingOptions
{
    /// <summary>Subtracted per missing required product.</summary>
    public double MissingPenalty { get; init; } = 0.08;

    /// <summary>Added per fridge product the recipe uses, up to <see cref="FridgeUseBonusCap"/> products.</summary>
    public double FridgeUseBonus { get; init; } = 0.02;

    public int FridgeUseBonusCap { get; init; } = 5;

    /// <summary>Added when the recipe takes at most <see cref="QuickMinutes"/> minutes.</summary>
    public double QuickBonus { get; init; } = 0.05;

    public int QuickMinutes { get; init; } = 30;

    /// <summary>Added when the recipe takes at most <see cref="ShortMinutes"/> minutes (and is not quick).</summary>
    public double ShortBonus { get; init; } = 0.02;

    public int ShortMinutes { get; init; } = 45;

    /// <summary>Diversity: candidates within this score distance of the best one may be swapped in for variety.</summary>
    public double DiversityWindow { get; init; } = 0.25;

    /// <summary>Diversity: at most this many top candidates are considered for variety.</summary>
    public int DiversityPoolSize { get; init; } = 30;

    /// <summary>Diversity: subtracted per already-picked recipe of the same cuisine, and again per same course.</summary>
    public double DiversityPenalty { get; init; } = 0.15;

    public static MatchingOptions Default { get; } = new();
}

/// <summary>How well one recipe fits a fridge.</summary>
/// <param name="Recipe">The recipe.</param>
/// <param name="MatchedRequired">Required products available (fridge or pantry staple).</param>
/// <param name="Coverage">MatchedRequired ÷ Required.Count, 0..1.</param>
/// <param name="MissingRequired">Required products not available, in ingredient order.</param>
/// <param name="UsedFridge">Non-staple fridge products the recipe uses (required or optional).</param>
/// <param name="Score">Coverage − penalties + bonuses; the ranking key.</param>
public sealed record RecipeMatch(
    IndexedRecipe Recipe,
    int MatchedRequired,
    double Coverage,
    IReadOnlyList<Guid> MissingRequired,
    IReadOnlyList<Guid> UsedFridge,
    double Score)
{
    public bool UsesFridge => UsedFridge.Count > 0;
}

/// <summary>
/// Pure, in-memory recipe matching. No database, no I/O.
/// <list type="bullet">
/// <item>Pantry staples count as available even when not in the fridge.</item>
/// <item>Coverage = matched required ÷ total required. Optional ingredients never penalise.</item>
/// <item>Score = coverage − <see cref="MatchingOptions.MissingPenalty"/> per missing required product
/// + <see cref="MatchingOptions.FridgeUseBonus"/> per used fridge product (capped) + a quick/short-time bonus.</item>
/// <item>Ranking: score, then coverage, then recipes with a photo first, then fewer minutes, then recipe id
/// (deterministic; see <see cref="Compare"/>).</item>
/// </list>
/// </summary>
public sealed class MatchingEngine(MatchingOptions options)
{
    public MatchingEngine()
        : this(MatchingOptions.Default)
    {
    }

    public MatchingOptions Options { get; } = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>
    /// Scores every listed recipe of <paramref name="data"/> against <paramref name="fridge"/>, best first. With a
    /// <paramref name="cookingTime"/> filter set, recipes outside it (and those with unknown time, 0 minutes) are left
    /// out before scoring, so nothing built from the result (picks, menus) can contain them. Likewise, with
    /// <paramref name="diets"/> set, only recipes that fit every chosen diet (<see cref="IndexedRecipe.Diets"/>) are kept.
    /// </summary>
    public IReadOnlyList<RecipeMatch> Rank(CatalogueData data, IReadOnlySet<Guid> fridge, CookingTimeRange cookingTime = default, Diet diets = Diet.None)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(fridge);

        var matches = new List<RecipeMatch>(data.Recipes.Count);
        foreach (var recipe in data.Recipes)
        {
            if ((recipe.Diets & diets) == diets && cookingTime.Includes(recipe.Minutes))
            {
                matches.Add(Score(recipe, data, fridge));
            }
        }

        matches.Sort(Compare);
        return matches;
    }

    /// <summary>Scores one recipe.</summary>
    public RecipeMatch Score(IndexedRecipe recipe, CatalogueData data, IReadOnlySet<Guid> fridge)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(fridge);

        var missing = new List<Guid>();
        var matched = 0;
        foreach (var productId in recipe.Required)
        {
            if (fridge.Contains(productId) || IsPantryStaple(data, productId))
            {
                matched++;
            }
            else
            {
                missing.Add(productId);
            }
        }

        var used = new List<Guid>();
        foreach (var productId in recipe.Required.Concat(recipe.Optional))
        {
            if (fridge.Contains(productId) && !IsPantryStaple(data, productId))
            {
                used.Add(productId);
            }
        }

        var coverage = recipe.Required.Count == 0 ? 0d : (double)matched / recipe.Required.Count;
        var score = coverage
            - (Options.MissingPenalty * missing.Count)
            + (Options.FridgeUseBonus * Math.Min(used.Count, Options.FridgeUseBonusCap))
            + TimeBonus(recipe.Minutes);

        return new RecipeMatch(recipe, matched, coverage, missing, used, score);
    }

    /// <summary>
    /// Picks up to <paramref name="count"/> recipes that use the fridge, varied by cuisine and course: among the
    /// top candidates within <see cref="MatchingOptions.DiversityWindow"/> of the best, each pick maximises
    /// score − <see cref="MatchingOptions.DiversityPenalty"/> × (picked with the same cuisine + picked with the same
    /// course); equal values keep rank order (<see cref="Compare"/>). Remaining slots are filled in rank order. Recipes in <paramref name="exclude"/> (shown in earlier
    /// rounds) are never candidates; with no exclusions the result is the round-0 pick.
    /// </summary>
    public IReadOnlyList<RecipeMatch> PickDiverse(IReadOnlyList<RecipeMatch> ranked, int count, IReadOnlySet<Guid>? exclude = null)
    {
        ArgumentNullException.ThrowIfNull(ranked);
        var candidates = ranked.Where(m => m.UsesFridge && (exclude is null || !exclude.Contains(m.Recipe.Id))).ToList();
        if (count <= 0 || candidates.Count == 0)
        {
            return [];
        }

        var top = candidates[0].Score;
        var pool = candidates
            .Take(Options.DiversityPoolSize)
            .Where(m => m.Score >= top - Options.DiversityWindow)
            .ToList();

        var picked = new List<RecipeMatch>(count);
        while (picked.Count < count && pool.Count > 0)
        {
            RecipeMatch? best = null;
            var bestValue = double.NegativeInfinity;
            foreach (var candidate in pool)
            {
                var sameCuisine = candidate.Recipe.Cuisine is null
                    ? 0
                    : picked.Count(p => p.Recipe.Cuisine == candidate.Recipe.Cuisine);
                var sameCourse = candidate.Recipe.Course is null
                    ? 0
                    : picked.Count(p => p.Recipe.Course == candidate.Recipe.Course);
                var value = candidate.Score - (Options.DiversityPenalty * (sameCuisine + sameCourse));
                // Strictly better (beyond float noise) only: on a tie the earlier candidate in rank order wins, so the
                // ranking's own tiebreaks (coverage, photo, minutes, id) carry over into the picks.
                if (best is null || value > bestValue + ScoreTolerance)
                {
                    best = candidate;
                    bestValue = value;
                }
            }

            picked.Add(best!);
            pool.Remove(best!);
        }

        foreach (var candidate in candidates)
        {
            if (picked.Count >= count)
            {
                break;
            }

            if (!picked.Contains(candidate))
            {
                picked.Add(candidate);
            }
        }

        return picked;
    }

    /// <summary>
    /// Two scores closer than this are the same score. Distinct real scores differ by far more (coverage fractions over at
    /// most a few dozen products, weights in hundredths), so this only absorbs floating-point noise when different
    /// penalty/bonus mixes add up to the same value.
    /// </summary>
    public const double ScoreTolerance = 1e-9;

    /// <summary>
    /// The ranking order: score desc (equal within <see cref="ScoreTolerance"/>), coverage desc, then a recipe with a
    /// photo (<see cref="IndexedRecipe.HasPhoto"/>) before one without, then minutes asc, then id asc. The photo is only a
    /// tiebreak between recipes of the same match quality (same score and coverage): it never lifts a worse match.
    /// </summary>
    public static int Compare(RecipeMatch? a, RecipeMatch? b)
    {
        if (ReferenceEquals(a, b))
        {
            return 0;
        }

        if (a is null)
        {
            return 1;
        }

        if (b is null)
        {
            return -1;
        }

        if (Math.Abs(a.Score - b.Score) > ScoreTolerance)
        {
            return b.Score.CompareTo(a.Score);
        }

        var byCoverage = b.Coverage.CompareTo(a.Coverage);
        if (byCoverage != 0)
        {
            return byCoverage;
        }

        var byPhoto = b.Recipe.HasPhoto.CompareTo(a.Recipe.HasPhoto);
        if (byPhoto != 0)
        {
            return byPhoto;
        }

        var byMinutes = a.Recipe.Minutes.CompareTo(b.Recipe.Minutes);
        return byMinutes != 0 ? byMinutes : a.Recipe.Id.CompareTo(b.Recipe.Id);
    }

    private static bool IsPantryStaple(CatalogueData data, Guid productId) =>
        data.Products.TryGetValue(productId, out var product) && product.IsPantryStaple;

    private double TimeBonus(int minutes) => minutes switch
    {
        <= 0 => 0,
        _ when minutes <= Options.QuickMinutes => Options.QuickBonus,
        _ when minutes <= Options.ShortMinutes => Options.ShortBonus,
        _ => 0,
    };
}

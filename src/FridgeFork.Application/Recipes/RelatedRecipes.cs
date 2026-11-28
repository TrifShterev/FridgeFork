using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Recipes;

/// <summary>
/// The "related recipes" of a recipe page (pure, in memory over <see cref="CatalogueData.IndexableIn"/>): indexable recipes
/// shown in the page's language, never the recipe itself and never a gotvach.bg one. Tiers, in order: same cuisine and
/// same course, same cuisine, then same course from other cuisines. Within a tier, recipes with a photo come first, then
/// a stable per-page shuffle (an FNV-1a mix of the two recipe ids), so every page links its own mix and the links spread
/// over the catalogue instead of all pointing at the same few recipes. Deterministic for a given index version.
/// </summary>
public static class RelatedRecipes
{
    /// <summary>How many related recipes a recipe page shows.</summary>
    public const int Count = 6;

    /// <summary>The related recipes of <paramref name="recipeId"/>, at most <paramref name="count"/>.</summary>
    /// <param name="data">The index version.</param>
    /// <param name="recipeId">The recipe of the page (excluded).</param>
    /// <param name="cuisine">Its cuisine code (any case), or null.</param>
    /// <param name="course">Its course, or null.</param>
    /// <param name="language">The page's language: only recipes shown in it themselves are picked.</param>
    /// <param name="count">How many at most.</param>
    public static IReadOnlyList<IndexedRecipe> For(
        CatalogueData data,
        Guid recipeId,
        string? cuisine,
        Course? course,
        Language language,
        int count = Count)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (count <= 0)
        {
            return [];
        }

        var catalogue = data.IndexableIn(language);
        var cuisineCode = string.IsNullOrWhiteSpace(cuisine) ? null : cuisine.Trim().ToLowerInvariant();
        IReadOnlyList<IndexedRecipe> sameCuisine = cuisineCode is not null && catalogue.ByCuisine.TryGetValue(cuisineCode, out var byCuisine)
            ? byCuisine
            : [];
        IReadOnlyList<IndexedRecipe> sameCourse = course is { } c && catalogue.ByCourse.TryGetValue(c, out var byCourse)
            ? byCourse
            : [];

        var picked = new List<IndexedRecipe>(count);
        var taken = new HashSet<Guid> { recipeId };
        Take(sameCuisine.Where(r => course is not null && r.Course == course));
        Take(sameCuisine);
        Take(sameCourse);
        return picked;

        void Take(IEnumerable<IndexedRecipe> tier)
        {
            if (picked.Count >= count)
            {
                return;
            }

            var best = Top(tier.Where(r => !taken.Contains(r.Id)), recipeId, count - picked.Count);
            foreach (var recipe in best)
            {
                taken.Add(recipe.Id);
                picked.Add(recipe);
            }
        }
    }

    /// <summary>The first <paramref name="k"/> candidates by (photo first, then the per-page mix), in one pass.</summary>
    private static List<IndexedRecipe> Top(IEnumerable<IndexedRecipe> candidates, Guid pageId, int k)
    {
        var top = new List<(IndexedRecipe Recipe, bool Photo, ulong Mix)>(k + 1);
        foreach (var recipe in candidates)
        {
            var entry = (recipe, recipe.HasPhoto, Mix(pageId, recipe.Id));
            var at = top.Count;
            while (at > 0 && Before(entry, top[at - 1]))
            {
                at--;
            }

            if (at >= k)
            {
                continue;
            }

            top.Insert(at, entry);
            if (top.Count > k)
            {
                top.RemoveAt(top.Count - 1);
            }
        }

        return [.. top.Select(t => t.Recipe)];
    }

    private static bool Before((IndexedRecipe Recipe, bool Photo, ulong Mix) a, (IndexedRecipe Recipe, bool Photo, ulong Mix) b) =>
        a.Photo != b.Photo ? a.Photo : a.Mix != b.Mix ? a.Mix < b.Mix : a.Recipe.Id.CompareTo(b.Recipe.Id) < 0;

    /// <summary>FNV-1a over the XOR of the two ids' bytes: stable across processes (unlike <see cref="HashCode"/>).</summary>
    private static ulong Mix(Guid a, Guid b)
    {
        Span<byte> x = stackalloc byte[16];
        Span<byte> y = stackalloc byte[16];
        a.TryWriteBytes(x);
        b.TryWriteBytes(y);
        var hash = 14695981039346656037UL;
        for (var i = 0; i < 16; i++)
        {
            hash ^= (byte)(x[i] ^ y[i]);
            hash *= 1099511628211UL;
        }

        return hash;
    }
}

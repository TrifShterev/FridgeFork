using System.Collections.Frozen;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Suggestions.Local;

/// <summary>
/// The indexable recipes of one index version (<see cref="IndexedRecipe.IsIndexable"/>) shown in one language, in the
/// browse order, with the cuisine and course groups the hub pages and related-recipe lists need. Built once per index
/// version and language, on first use (<see cref="CatalogueData.IndexableIn"/>); immutable.
/// <para>
/// Browse order: recipes with a photo first, then by folded title in the language, then id (deterministic, so pages are
/// stable while the index version lives).
/// </para>
/// </summary>
public sealed class IndexableCatalogue
{
    internal IndexableCatalogue(Language language, IEnumerable<IndexedRecipe> recipes, RecipeTextIndex text)
    {
        Language = language;
        Recipes = [.. recipes
            .Where(r => r.IsIndexable && r.IsShownIn(language))
            .OrderByDescending(r => r.HasPhoto)
            .ThenBy(r => text.For(r.Id)?.Title ?? r.Slug, StringComparer.Ordinal)
            .ThenBy(r => r.Id)];
        ByCuisine = Recipes
            .Where(r => r.Cuisine is not null)
            .GroupBy(r => r.Cuisine!, StringComparer.Ordinal)
            .ToFrozenDictionary(g => g.Key, g => (IReadOnlyList<IndexedRecipe>)[.. g], StringComparer.Ordinal);
        ByCourse = Recipes
            .Where(r => r.Course is not null)
            .GroupBy(r => r.Course!.Value)
            .ToFrozenDictionary(g => g.Key, g => (IReadOnlyList<IndexedRecipe>)[.. g]);
    }

    /// <summary>The language every recipe here is shown in itself.</summary>
    public Language Language { get; }

    /// <summary>Indexable recipes shown in <see cref="Language"/>, in browse order.</summary>
    public IReadOnlyList<IndexedRecipe> Recipes { get; }

    /// <summary><see cref="Recipes"/> per lower-case cuisine code (recipes without a cuisine are in no group), in browse order.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<IndexedRecipe>> ByCuisine { get; }

    /// <summary><see cref="Recipes"/> per course (recipes without a course are in no group), in browse order.</summary>
    public IReadOnlyDictionary<Course, IReadOnlyList<IndexedRecipe>> ByCourse { get; }
}

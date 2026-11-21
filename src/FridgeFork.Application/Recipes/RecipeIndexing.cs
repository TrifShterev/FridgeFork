using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Recipes;

/// <summary>
/// Which recipes search engines may index (docs/seo-plan.md, "How gotvach.bg recipes are kept out of search"). One rule,
/// server-side, used by the recipe page (<c>isIndexable</c>), the catalogue index and every SEO feed (sitemap feed,
/// browse hubs, facets, related recipes), so they never disagree.
/// </summary>
public static class RecipeIndexing
{
    /// <summary>
    /// True when the recipe may be indexed: it is listed for guests (<see cref="RecipeVisibility.IsListed"/>: public, not
    /// deleted, its translations shown) and its content does not come from gotvach.bg
    /// (<see cref="ContentSource.Gotvach"/>, which is also the fail-closed default of an unset source).
    /// </summary>
    /// <param name="isListed">The result of <see cref="RecipeVisibility.IsListed"/> for the recipe (false for a deleted one).</param>
    /// <param name="source">The recipe's content source.</param>
    public static bool IsIndexable(bool isListed, ContentSource source) =>
        isListed && source != ContentSource.Gotvach && Enum.IsDefined(source);

    /// <summary>
    /// <see cref="IsIndexable(bool, ContentSource)"/> with the listing rule applied to the recipe's origin, visibility and
    /// translation statuses. A soft-deleted recipe never reaches this call (the readers treat it as not existing).
    /// </summary>
    public static bool IsIndexable(
        Origin origin,
        Visibility visibility,
        IReadOnlyDictionary<Language, TranslationStatus> statuses,
        ContentSource source)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        return IsIndexable(RecipeVisibility.IsListed(origin, visibility, statuses), source);
    }
}

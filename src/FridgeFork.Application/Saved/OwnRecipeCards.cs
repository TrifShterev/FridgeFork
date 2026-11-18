using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Saved;

/// <summary>
/// The owner path of My Kitchen: cards for the caller's own approved recipes that the catalogue index does not hold (a
/// Private recipe never is in it), read with <see cref="IOwnRecipeCardReader"/> in one query.
/// </summary>
internal static class OwnRecipeCards
{
    /// <summary>
    /// Cards for those of <paramref name="recipeIds"/> that are not in <paramref name="data"/> but are the caller's own
    /// approved recipes, keyed by id. No query when every id is in the index.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, RecipeCardDto>> LoadAsync(
        IOwnRecipeCardReader reader,
        Guid userId,
        IEnumerable<Guid> recipeIds,
        CatalogueData data,
        Language language,
        CancellationToken cancellationToken)
    {
        var missing = recipeIds.Where(id => !data.RecipesById.ContainsKey(id)).Distinct().ToList();
        if (missing.Count == 0)
        {
            return new Dictionary<Guid, RecipeCardDto>();
        }

        var rows = await reader.GetApprovedAsync(userId, missing, cancellationToken);
        var cards = new Dictionary<Guid, RecipeCardDto>(rows.Count);
        foreach (var row in rows)
        {
            if (RecipeCards.Own(row, language) is { } card)
            {
                cards[row.Id] = card;
            }
        }

        return cards;
    }

    /// <summary>True when the recipe is the caller's own approved recipe (Public or Private), whatever the index holds.</summary>
    public static async Task<bool> IsOwnApprovedAsync(IOwnRecipeCardReader reader, Guid userId, Guid recipeId, CancellationToken cancellationToken) =>
        (await reader.GetApprovedAsync(userId, [recipeId], cancellationToken)).Count > 0;
}

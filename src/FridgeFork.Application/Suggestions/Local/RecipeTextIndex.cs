using System.Collections.Frozen;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Suggestions.Local;

/// <summary>Folded search text of one recipe in one language (<see cref="TextFolding.Fold"/>).</summary>
/// <param name="Title">The folded title in the served language.</param>
/// <param name="Ingredients">The folded names of its products (required and optional) in the served language, space-separated.</param>
public sealed record RecipeSearchText(string Title, string Ingredients);

/// <summary>
/// Accent- and case-insensitive search text of every listed recipe for one request language, built once per index
/// version and language on first use (<see cref="CatalogueData.RecipeTextIn"/>). Each recipe uses its served language
/// (the requested one when shown, else a shown fallback, rule 7), so search matches what the card shows.
/// </summary>
public sealed class RecipeTextIndex
{
    private readonly FrozenDictionary<Guid, RecipeSearchText> _entries;

    internal RecipeTextIndex(Language language, IEnumerable<IndexedRecipe> recipes, IReadOnlyDictionary<Guid, IndexedProduct> products)
    {
        _entries = recipes.ToFrozenDictionary(r => r.Id, r =>
        {
            var served = r.ServedLanguage(language);
            var ingredients = r.Required.Concat(r.Optional)
                .Where(products.ContainsKey)
                .Select(id => TextFolding.Fold(products[id].NameIn(served)))
                .Where(name => name.Length > 0);
            return new RecipeSearchText(TextFolding.Fold(r.TitleIn(served)), string.Join(' ', ingredients));
        });
    }

    /// <summary>The recipe's search text, or null when it is not listed.</summary>
    public RecipeSearchText? For(Guid recipeId) => _entries.GetValueOrDefault(recipeId);
}

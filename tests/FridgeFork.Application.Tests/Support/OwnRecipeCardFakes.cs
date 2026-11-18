using FridgeFork.Application.Abstractions.Saved;

namespace FridgeFork.Application.Tests.Support;

/// <summary>
/// An <see cref="IOwnRecipeCardReader"/> over a list. It answers only the cards and ingredient sets whose author matches
/// the caller and whose id was asked for, the way the SQL reader does (a foreign or unknown id is simply absent).
/// </summary>
internal sealed class FakeOwnRecipeCards : IOwnRecipeCardReader
{
    public List<(Guid AuthorId, OwnRecipeCard Card)> Cards { get; } = [];

    /// <summary>The own recipes with their ingredient lines (for the shopping list): author, recipe id, base servings, lines.</summary>
    public List<(Guid AuthorId, OwnRecipeIngredients Recipe)> Ingredients { get; } = [];

    /// <summary>How often <see cref="GetApprovedAsync"/> was asked (cards: the title and slug read of the list).</summary>
    public int Calls { get; private set; }

    /// <summary>How often <see cref="GetIngredientsAsync"/> was asked.</summary>
    public int IngredientCalls { get; private set; }

    /// <summary>The recipe ids of the last <see cref="GetIngredientsAsync"/> call.</summary>
    public IReadOnlyCollection<Guid>? LastIngredientIds { get; private set; }

    public Task<IReadOnlyList<OwnRecipeCard>> GetApprovedAsync(Guid authorId, IReadOnlyCollection<Guid> recipeIds, CancellationToken cancellationToken)
    {
        Calls++;
        IReadOnlyList<OwnRecipeCard> found = [.. Cards
            .Where(c => c.AuthorId == authorId && recipeIds.Contains(c.Card.Id))
            .Select(c => c.Card)];
        return Task.FromResult(found);
    }

    public Task<IReadOnlyList<OwnRecipeIngredients>> GetIngredientsAsync(Guid authorId, IReadOnlyCollection<Guid> recipeIds, CancellationToken cancellationToken)
    {
        IngredientCalls++;
        LastIngredientIds = recipeIds;
        if (recipeIds.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<OwnRecipeIngredients>>([]);
        }

        IReadOnlyList<OwnRecipeIngredients> found = [.. Ingredients
            .Where(r => r.AuthorId == authorId && recipeIds.Contains(r.Recipe.Id))
            .Select(r => r.Recipe)];
        return Task.FromResult(found);
    }
}

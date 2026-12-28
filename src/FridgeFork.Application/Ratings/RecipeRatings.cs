using FluentValidation;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Ratings;

/// <summary>Problem codes of the rating use cases.</summary>
public static class RatingProblemCodes
{
    /// <summary>The caller tried to rate a recipe they wrote (409).</summary>
    public const string RatingOwnRecipe = "rating-own-recipe";
}

/// <summary>A recipe's rating ("Fork-o-meter").</summary>
/// <param name="Average">The average of the counted votes (1..5), rounded to one decimal; null when nobody has voted.</param>
/// <param name="Count">How many votes are counted (votes of deleted accounts are not).</param>
/// <param name="MyStars">The signed-in caller's own vote (1..5), or null (no vote, or a guest).</param>
public sealed record RecipeRatingDto(double? Average, int Count, int? MyStars)
{
    /// <summary>The DTO of <paramref name="totals"/> with the caller's vote.</summary>
    public static RecipeRatingDto From(RatingTotals totals, int? myStars) =>
        new(RatingMath.Average(totals), Math.Max(0, totals.Count), myStars);
}

/// <summary>Rating arithmetic shared by the recipe page and the recipe cards.</summary>
public static class RatingMath
{
    /// <summary>The lowest vote.</summary>
    public const int MinStars = 1;

    /// <summary>The highest vote.</summary>
    public const int MaxStars = 5;

    /// <summary>
    /// Sum ÷ count rounded to one decimal, half away from zero (computed in decimal, so 4.25 → 4.3 and 4.35 → 4.4
    /// exactly); null when the count is 0.
    /// </summary>
    public static double? Average(RatingTotals totals) =>
        totals.Count <= 0
            ? null
            : (double)Math.Round((decimal)totals.Sum / totals.Count, 1, MidpointRounding.AwayFromZero);
}

/// <summary>The body of <c>PUT /api/v1/me/recipe-ratings/{recipeId}</c>.</summary>
/// <param name="Stars">The vote: 1 ("Feed it to the cat") to 5 ("Chef's kiss!").</param>
public sealed record RateRecipeRequest(int Stars);

/// <summary>A vote: the route's <c>recipeId</c> and the body's <c>stars</c>.</summary>
/// <param name="RecipeId">The recipe id from the route.</param>
/// <param name="Stars">1..5.</param>
public sealed record RateRecipeCommand(Guid RecipeId, int Stars);

/// <summary>Rules for <see cref="RateRecipeCommand"/>: a recipe id and 1..5 stars.</summary>
public sealed class RateRecipeCommandValidator : AbstractValidator<RateRecipeCommand>
{
    public RateRecipeCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
        RuleFor(c => c.Stars).InclusiveBetween(RatingMath.MinStars, RatingMath.MaxStars);
    }
}

/// <summary>A vote to take back (<c>DELETE /api/v1/me/recipe-ratings/{recipeId}</c>).</summary>
/// <param name="RecipeId">The recipe id from the route.</param>
public sealed record RemoveRecipeRatingCommand(Guid RecipeId);

/// <summary>Rules for <see cref="RemoveRecipeRatingCommand"/>.</summary>
public sealed class RemoveRecipeRatingCommandValidator : AbstractValidator<RemoveRecipeRatingCommand>
{
    public RemoveRecipeRatingCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
    }
}

/// <summary>
/// Use case: rate a recipe 1..5, or change one's vote (one vote per user and recipe). Signed-in users (User level and
/// above). Only listed recipes can be rated (in the catalogue index: Public, rule 7), so a private, pending, rejected or
/// unknown recipe is 404. The author of a user recipe cannot rate it (409 <c>rating-own-recipe</c>). The voter is the
/// caller from the access token, never an id from the request. After the write the recipe's totals are read back and put
/// into the <see cref="RecipeRatingCache"/>, so cards show the new average at once.
/// </summary>
public sealed class RateRecipeHandler(
    IRecipeRatingStore store,
    IOwnRecipeCardReader ownRecipes,
    CatalogueIndex index,
    RecipeRatingCache cache,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<RecipeRatingDto> HandleAsync(RateRecipeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireLevel(RoleLevel.User);
        if (!index.Current.RecipesById.TryGetValue(command.RecipeId, out var recipe))
        {
            throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        }

        // Only user recipes have an author. The reader also answers for recipes shared in the caller's company (never
        // listed, so never here), so only a card the caller wrote (IsOwn) blocks the vote.
        if (recipe.Origin == Origin.User
            && (await ownRecipes.GetApprovedAsync(userId, [command.RecipeId], cancellationToken)).Any(card => card.IsOwn))
        {
            throw new StateConflictException(RatingProblemCodes.RatingOwnRecipe, "Authors can't rate their own recipe.");
        }

        var stars = (byte)command.Stars;
        await store.UpsertAsync(userId, command.RecipeId, stars, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);

        // The vote is committed: the read back must reach the cache even when the client hangs up (nothing reloads it later).
        var readToken = cache.BeginRead();
        var totals = await store.GetTotalsAsync(command.RecipeId, CancellationToken.None);
        cache.Update(command.RecipeId, totals, readToken);
        return RecipeRatingDto.From(totals, stars);
    }
}

/// <summary>
/// Use case: take back one's vote (idempotent: 200 also when there was none). Any signed-in user, whatever the recipe's
/// state now. Returns the recipe's rating without the caller's vote; a recipe that is not listed (any more) answers an
/// empty rating (ratings are shown for listed recipes only).
/// </summary>
public sealed class RemoveRecipeRatingHandler(
    IRecipeRatingStore store,
    CatalogueIndex index,
    RecipeRatingCache cache,
    ICurrentUser caller)
{
    public async Task<RecipeRatingDto> HandleAsync(RemoveRecipeRatingCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireLevel(RoleLevel.User);
        var removed = await store.DeleteAsync(userId, command.RecipeId, cancellationToken);
        var totals = cache.Get(command.RecipeId);
        if (removed)
        {
            // Committed: read back whatever the client does (as after a vote).
            var readToken = cache.BeginRead();
            totals = await store.GetTotalsAsync(command.RecipeId, CancellationToken.None);
            cache.Update(command.RecipeId, totals, readToken);
        }

        var listed = index.Snapshot?.RecipesById.ContainsKey(command.RecipeId) == true;
        return RecipeRatingDto.From(listed ? totals : RatingTotals.None, myStars: null);
    }
}

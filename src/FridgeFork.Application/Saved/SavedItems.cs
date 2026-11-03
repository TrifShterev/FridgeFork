using FluentValidation;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Common;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Saved;

/// <summary>Problem codes of the saved-items use cases.</summary>
public static class SavedProblemCodes
{
    /// <summary>A User-level account is at its saved-recipe cap (409).</summary>
    public const string SavedLimitReached = "saved-limit-reached";
}

/// <summary>A recipe to save or remove (<c>PUT</c> / <c>DELETE /api/v1/me/saved-recipes/{recipeId}</c>).</summary>
/// <param name="RecipeId">The recipe id (from a recipe card).</param>
public sealed record SavedRecipeCommand(Guid RecipeId);

/// <summary>Rules for <see cref="SavedRecipeCommand"/>.</summary>
public sealed class SavedRecipeCommandValidator : AbstractValidator<SavedRecipeCommand>
{
    public SavedRecipeCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
    }
}

/// <summary>The body of <c>PUT /api/v1/me/saved-menus/{menuId}</c>: the menu's three recipes, as the menu card has them.</summary>
/// <param name="StarterId">The starter's recipe id.</param>
/// <param name="MainId">The main course's recipe id.</param>
/// <param name="DessertId">The dessert's recipe id.</param>
/// <param name="Theme">The menu's theme (send the menu card's <c>cuisine</c>), at most 60 characters of plain text, or null.</param>
public sealed record SaveMenuRequest(Guid StarterId, Guid MainId, Guid DessertId, string? Theme);

/// <summary>A menu to save: the route's <c>menuId</c> and the body.</summary>
/// <param name="MenuId">The menu id from the route.</param>
/// <param name="Body">The body.</param>
public sealed record SaveMenuCommand(Guid MenuId, SaveMenuRequest Body);

/// <summary>
/// Rules for <see cref="SaveMenuCommand"/>: three different, non-empty recipe ids; a plain-text theme of at most 60
/// characters; and <c>menuId</c> must be the key of the three ids (<see cref="MenuKey.From"/>), so a client cannot save
/// one menu under another's id.
/// </summary>
public sealed class SaveMenuCommandValidator : AbstractValidator<SaveMenuCommand>
{
    public const int MaxThemeLength = 60;

    public SaveMenuCommandValidator()
    {
        RuleFor(c => c.MenuId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.StarterId).NotEmpty().OverridePropertyName("starterId").When(c => c.Body is not null);
        RuleFor(c => c.Body.MainId).NotEmpty().OverridePropertyName("mainId").When(c => c.Body is not null);
        RuleFor(c => c.Body.DessertId).NotEmpty().OverridePropertyName("dessertId").When(c => c.Body is not null);
        RuleFor(c => c.Body.Theme)
            .MaximumLength(MaxThemeLength)
            .PlainTextLine()
            .OverridePropertyName("theme")
            .When(c => c.Body?.Theme is not null);
        RuleFor(c => c.Body)
            .Must(b => b.StarterId != b.MainId && b.MainId != b.DessertId && b.StarterId != b.DessertId)
            .WithMessage("A menu needs three different recipes.")
            .OverridePropertyName("body")
            .When(c => c.Body is not null);
        RuleFor(c => c.MenuId)
            .Must((c, menuId) => MenuKey.From(c.Body.StarterId, c.Body.MainId, c.Body.DessertId) == menuId)
            .WithMessage("'menuId' is not the id of this starter, main and dessert.")
            .When(c => c.Body is not null);
    }
}

/// <summary>A saved menu to remove (<c>DELETE /api/v1/me/saved-menus/{menuId}</c>).</summary>
/// <param name="MenuId">The menu id.</param>
public sealed record RemoveSavedMenuCommand(Guid MenuId);

/// <summary>Rules for <see cref="RemoveSavedMenuCommand"/>.</summary>
public sealed class RemoveSavedMenuCommandValidator : AbstractValidator<RemoveSavedMenuCommand>
{
    public RemoveSavedMenuCommandValidator()
    {
        RuleFor(c => c.MenuId).NotEmpty();
    }
}

/// <summary>
/// Use case: save a recipe (idempotent). Signed-in users (User level and above). The recipe must be listed in the
/// catalogue index (rule 7), otherwise 404. A User-level account at its cap (<see cref="SavesOptions.FreeRecipeLimit"/>)
/// gets 409 <c>saved-limit-reached</c>; re-saving a recipe that is already saved always succeeds and is not counted.
/// Pro and above have no cap. The owner is the caller, never an id from the request.
/// </summary>
public sealed class SaveRecipeHandler(ISavedItemsStore store, CatalogueIndex index, ICurrentUser caller, SavesOptions saves)
{
    public async Task HandleAsync(SavedRecipeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireLevel(RoleLevel.User);
        if (!index.Current.RecipesById.ContainsKey(command.RecipeId))
        {
            throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        }

        var limit = Capabilities.For(caller.Level(), saves).SavedRecipeLimit;
        var outcome = await store.SaveRecipeAsync(userId, command.RecipeId, limit, cancellationToken);
        if (outcome == SaveRecipeOutcome.LimitReached)
        {
            throw new StateConflictException(SavedProblemCodes.SavedLimitReached, "The saved-recipe limit is reached.");
        }
    }
}

/// <summary>
/// Use case: remove a saved recipe (idempotent). Any signed-in user, whatever the level, so a downgraded account can
/// always clear its saves. Hidden or deleted recipes can be removed too.
/// </summary>
public sealed class RemoveSavedRecipeHandler(ISavedItemsStore store, ICurrentUser caller)
{
    public async Task HandleAsync(SavedRecipeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireSignedIn();
        await store.RemoveRecipeAsync(userId, command.RecipeId, cancellationToken);
    }
}

/// <summary>
/// Use case: save a menu (idempotent). Pro and above (403 below). The id/recipes match is checked by the validator;
/// here the three recipes must be listed in the catalogue index (404 otherwise).
/// </summary>
public sealed class SaveMenuHandler(ISavedItemsStore store, CatalogueIndex index, ICurrentUser caller)
{
    public async Task HandleAsync(SaveMenuCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireLevel(RoleLevel.Pro);
        var recipes = index.Current.RecipesById;
        foreach (var recipeId in new[] { command.Body.StarterId, command.Body.MainId, command.Body.DessertId })
        {
            if (!recipes.ContainsKey(recipeId))
            {
                throw new EntityNotFoundException("Recipe", recipeId.ToString());
            }
        }

        var theme = string.IsNullOrWhiteSpace(command.Body.Theme) ? null : command.Body.Theme.Trim();
        await store.SaveMenuAsync(
            new SavedMenuEntry(userId, command.MenuId, command.Body.StarterId, command.Body.MainId, command.Body.DessertId, theme),
            cancellationToken);
    }
}

/// <summary>
/// Use case: remove a saved menu (idempotent). Any signed-in user, so an account that lost Pro can still remove the
/// menus it saved.
/// </summary>
public sealed class RemoveSavedMenuHandler(ISavedItemsStore store, ICurrentUser caller)
{
    public async Task HandleAsync(RemoveSavedMenuCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var userId = caller.RequireSignedIn();
        await store.RemoveMenuAsync(userId, command.MenuId, cancellationToken);
    }
}

/// <summary>A saved recipe on the dashboard.</summary>
/// <param name="Recipe">The recipe card (no fridge match: <c>coverage</c> 0, no used or missing products).</param>
/// <param name="SavedAt">When it was saved (UTC).</param>
public sealed record SavedRecipeDto(RecipeCardDto Recipe, DateTimeOffset SavedAt);

/// <summary>A saved menu on the dashboard.</summary>
/// <param name="MenuId">The menu id (remove it with <c>DELETE /me/saved-menus/{menuId}</c>).</param>
/// <param name="Theme">The theme it was saved with (usually a cuisine code), or null.</param>
/// <param name="SavedAt">When it was saved (UTC).</param>
/// <param name="Starter">The starter, or null when that recipe is no longer listed.</param>
/// <param name="Main">The main course, or null when that recipe is no longer listed.</param>
/// <param name="Dessert">The dessert, or null when that recipe is no longer listed.</param>
/// <param name="TotalMinutes">Sum of the listed courses' minutes.</param>
/// <param name="IsComplete">True when all three recipes are still listed.</param>
public sealed record SavedMenuDto(
    Guid MenuId,
    string? Theme,
    DateTimeOffset SavedAt,
    RecipeCardDto? Starter,
    RecipeCardDto? Main,
    RecipeCardDto? Dessert,
    int TotalMinutes,
    bool IsComplete);

/// <summary>The dashboard: everything the user saved (<c>GET /api/v1/me/dashboard</c>).</summary>
/// <param name="Recipes">Saved recipes that are still listed, newest first, in the request language.</param>
/// <param name="UnavailableRecipeIds">Saved recipes that are no longer listed (hidden or deleted since): offer to remove them.</param>
/// <param name="Menus">Saved menus, newest first (kept after a downgrade from Pro, and removable).</param>
/// <param name="SavedRecipeCount">Every saved recipe, unavailable ones included (what the cap counts).</param>
/// <param name="SavedRecipeLimit">The cap for this account, or null (no cap: Pro and above).</param>
public sealed record DashboardResponse(
    IReadOnlyList<SavedRecipeDto> Recipes,
    IReadOnlyList<Guid> UnavailableRecipeIds,
    IReadOnlyList<SavedMenuDto> Menus,
    int SavedRecipeCount,
    int? SavedRecipeLimit);

/// <summary>
/// Use case: the caller's dashboard. Any signed-in user. Cards come from the in-memory catalogue index (no recipe
/// query per item); only the saved rows are read from the database.
/// </summary>
public sealed class GetDashboardHandler(ISavedItemsStore store, CatalogueIndex index, ICurrentUser caller, SavesOptions saves)
{
    public async Task<DashboardResponse> HandleAsync(Language language, CancellationToken cancellationToken)
    {
        var userId = caller.RequireSignedIn();
        var data = index.Current;
        var saved = await store.ListAsync(userId, cancellationToken);

        var recipes = new List<SavedRecipeDto>(saved.Recipes.Count);
        var unavailable = new List<Guid>();
        foreach (var row in saved.Recipes)
        {
            if (data.RecipesById.TryGetValue(row.RecipeId, out var recipe))
            {
                recipes.Add(new SavedRecipeDto(RecipeCards.Plain(recipe, language), Utc.From(row.SavedAt)));
            }
            else
            {
                unavailable.Add(row.RecipeId);
            }
        }

        var menus = saved.Menus.Select(row =>
        {
            var starter = Card(row.StarterId);
            var main = Card(row.MainId);
            var dessert = Card(row.DessertId);
            return new SavedMenuDto(
                row.MenuId,
                row.Theme,
                Utc.From(row.SavedAt),
                starter,
                main,
                dessert,
                (starter?.Minutes ?? 0) + (main?.Minutes ?? 0) + (dessert?.Minutes ?? 0),
                starter is not null && main is not null && dessert is not null);
        }).ToList();

        return new DashboardResponse(
            recipes,
            unavailable,
            menus,
            saved.Recipes.Count,
            Capabilities.For(caller.Level(), saves).SavedRecipeLimit);

        RecipeCardDto? Card(Guid recipeId) =>
            data.RecipesById.TryGetValue(recipeId, out var recipe) ? RecipeCards.Plain(recipe, language) : null;
    }
}

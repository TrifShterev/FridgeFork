using FluentValidation;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Fridge;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Common;
using FridgeFork.Application.Ratings;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Saved;

/// <summary>Problem codes of the saved-items use cases.</summary>
public static class SavedProblemCodes
{
    /// <summary>The account is at its plan's cap of saved recipes or saved menus (409, with a <c>kind</c> extension).</summary>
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
/// What kind of kept item hit its cap. On the wire (<c>kind</c> extension): <c>recipe</c>, <c>menu</c>,
/// <c>customMenu</c>, <c>cookbook</c>.
/// </summary>
public enum SavedItemKind
{
    /// <summary>A saved recipe.</summary>
    Recipe = 0,

    /// <summary>A saved menu.</summary>
    Menu = 1,

    /// <summary>A custom (user-built, named) menu (<c>/me/menus</c>).</summary>
    CustomMenu = 2,

    /// <summary>A cookbook (<c>/me/cookbooks</c>).</summary>
    Cookbook = 3,

    /// <summary>An extra (named) fridge besides the main fridge (<c>/me/fridges</c>).</summary>
    Fridge = 4,
}

/// <summary>
/// The account is at its cap of visible saved recipes, saved menus, custom menus, cookbooks or extra fridges. Maps to
/// <b>409</b> <c>saved-limit-reached</c> with the extensions <c>code</c>, <c>kind</c> (<c>recipe</c> | <c>menu</c> |
/// <c>customMenu</c> | <c>cookbook</c> | <c>fridge</c>) and <c>limit</c>.
/// </summary>
public sealed class SavedLimitReachedException : Exception
{
    public SavedLimitReachedException(SavedItemKind kind, int limit)
        : base($"The {WireName(kind)} limit ({limit}) is reached.")
    {
        Kind = kind;
        Limit = limit;
    }

    public SavedLimitReachedException()
        : base("The saved-items limit is reached.")
    {
    }

    public SavedLimitReachedException(string message)
        : base(message)
    {
    }

    public SavedLimitReachedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public SavedItemKind Kind { get; }

    public int Limit { get; }

    /// <summary>The wire name of <see cref="Kind"/>.</summary>
    public string KindName => WireName(Kind);

    /// <summary>The wire name of a kind: <c>recipe</c>, <c>menu</c>, <c>customMenu</c>, <c>cookbook</c> or <c>fridge</c>.</summary>
    public static string WireName(SavedItemKind kind) => kind switch
    {
        SavedItemKind.Menu => "menu",
        SavedItemKind.CustomMenu => "customMenu",
        SavedItemKind.Cookbook => "cookbook",
        SavedItemKind.Fridge => "fridge",
        _ => "recipe",
    };
}

/// <summary>The body of <c>PATCH /api/v1/me/saved-menus/{menuId}</c>.</summary>
/// <param name="Name">The menu's new name (1–80 characters of plain text, trimmed), or null to clear it (the app then shows the theme).</param>
public sealed record RenameSavedMenuRequest(string? Name);

/// <summary>A saved menu to rename: the route's <c>menuId</c> and the body.</summary>
/// <param name="MenuId">The menu id from the route.</param>
/// <param name="Body">The body.</param>
public sealed record RenameSavedMenuCommand(Guid MenuId, RenameSavedMenuRequest Body);

/// <summary>Rules for <see cref="RenameSavedMenuCommand"/>: a menu id; a name that is null or 1–80 characters of one-line plain text after trimming.</summary>
public sealed class RenameSavedMenuCommandValidator : AbstractValidator<RenameSavedMenuCommand>
{
    public const int MaxNameLength = 80;

    public RenameSavedMenuCommandValidator()
    {
        RuleFor(c => c.MenuId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.Name!.Trim())
            .NotEmpty()
            .MaximumLength(MaxNameLength)
            .PlainTextLine()
            .OverridePropertyName("name")
            .When(c => c.Body?.Name is not null);
    }
}

/// <summary>
/// Use case: rename a saved menu, or clear its name (<c>null</c>). Any signed-in user (naming is not a paid feature). The
/// menu must be saved by the caller and visible (404 otherwise: another user's menu, a hidden one, or one not saved).
/// </summary>
public sealed class RenameSavedMenuHandler(ISavedItemsStore store, SavedItemsPlanSync planSync)
{
    public async Task HandleAsync(RenameSavedMenuCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, _) = await planSync.SyncAsync(cancellationToken);
        var name = string.IsNullOrWhiteSpace(command.Body.Name) ? null : command.Body.Name.Trim();
        if (!await store.RenameMenuAsync(userId, command.MenuId, name, cancellationToken))
        {
            throw new EntityNotFoundException("SavedMenu", command.MenuId.ToString());
        }
    }
}

/// <summary>
/// Brings the caller's saved rows in line with their current plan, lazily, in one place: every saved-items handler (save,
/// remove, dashboard) calls it first. It covers an admin plan change, a self-service downgrade and a lapsed paid plan
/// alike: a drop hides the visible saves (kept, not deleted), a rise brings back the saves hidden from a plan at or
/// below the new one (<see cref="ISavedItemsStore.SyncPlanAsync"/>).
/// </summary>
public sealed class SavedItemsPlanSync(
    ISavedItemsStore store,
    ICurrentUser caller,
    TimeProvider timeProvider,
    PlanAccessResolver? plans = null)
{
    /// <summary>
    /// Syncs the signed-in caller (User and above) and returns their id and effective plan (<see cref="PlanAccessResolver"/>:
    /// the level plus the Business tier of an active Business organization). Guests: 401. The rows are synced to the plan's
    /// <see cref="EffectivePlan.FeatureLevel"/> (Premium for a Business account), so a Business plan that ends hides the extras
    /// like any other drop, and a renewed one brings them back.
    /// </summary>
    public async Task<(Guid UserId, EffectivePlan Plan)> SyncAsync(CancellationToken cancellationToken)
    {
        var userId = caller.RequireLevel(RoleLevel.User);
        var plan = plans is null ? EffectivePlan.Of(caller.Level()) : await plans.ResolveAsync(cancellationToken);
        await store.SyncPlanAsync(userId, plan.FeatureLevel, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        return (userId, plan);
    }
}

/// <summary>
/// Use case: save a recipe to My Kitchen (idempotent). Signed-in users (User level and above). The recipe must be listed
/// in the catalogue index (rule 7) <b>or</b> be the caller's own approved recipe (public or private, see
/// <see cref="IOwnRecipeCardReader"/>), otherwise 404 (another user's private recipe looks unknown). An account at its
/// plan's cap of visible saved recipes (<see cref="PlanLimitsOptions"/>: 1 Free, 3 Pro, 99 Premium, none for Admin and
/// above) gets 409 <c>saved-limit-reached</c> (<c>kind</c> = <c>recipe</c>); the caller's own recipes are never capped and
/// never counted; re-saving a recipe that is already saved always succeeds and is not counted. The owner is the caller,
/// never an id from the request.
/// </summary>
public sealed class SaveRecipeHandler(
    ISavedItemsStore store,
    IOwnRecipeCardReader ownRecipes,
    CatalogueIndex index,
    SavedItemsPlanSync planSync,
    PlanLimitsOptions limits)
{
    public async Task HandleAsync(SavedRecipeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        var isOwn = await RecipeSaves.ResolveAsync(ownRecipes, index, userId, command.RecipeId, cancellationToken);
        await RecipeSaves.SaveAsync(store, userId, command.RecipeId, RecipeSaves.LimitFor(isOwn, limits.For(level)), cancellationToken);
    }
}

/// <summary>The shared steps of saving a recipe (<see cref="SaveRecipeHandler"/> and "Add to cookbook").</summary>
internal static class RecipeSaves
{
    /// <summary>
    /// 404 unless the recipe is listed in the catalogue index or answered by <see cref="IOwnRecipeCardReader.GetApprovedAsync"/>
    /// (the caller's own approved recipes and recipes shared in their company). Returns true when it is the caller's own
    /// (<c>IsOwn</c>): only those are exempt from the save cap.
    /// </summary>
    public static async Task<bool> ResolveAsync(
        IOwnRecipeCardReader ownRecipes,
        CatalogueIndex index,
        Guid userId,
        Guid recipeId,
        CancellationToken cancellationToken)
    {
        var card = (await ownRecipes.GetApprovedAsync(userId, [recipeId], cancellationToken)).FirstOrDefault(c => c.Id == recipeId);
        if (card is null && !index.Current.RecipesById.ContainsKey(recipeId))
        {
            throw new EntityNotFoundException("Recipe", recipeId.ToString());
        }

        return card?.IsOwn == true;
    }

    /// <summary>The save cap for a recipe: none for the caller's own, else the plan's saved-recipe cap (null = no cap).</summary>
    public static int? LimitFor(bool isOwn, PlanTierLimits tier) => isOwn ? null : tier.SavedRecipes;

    /// <summary>
    /// Saves the recipe idempotently (<see cref="ISavedItemsStore.SaveRecipeAsync"/>: a visible save is left as it is, a
    /// hidden one is made visible again and counts toward the cap). At the cap: 409 <c>saved-limit-reached</c> with
    /// <c>kind</c> = <c>recipe</c>, nothing written.
    /// </summary>
    public static async Task<SaveOutcome> SaveAsync(
        ISavedItemsStore store,
        Guid userId,
        Guid recipeId,
        int? limit,
        CancellationToken cancellationToken)
    {
        var outcome = await store.SaveRecipeAsync(userId, recipeId, limit, cancellationToken);
        if (outcome == SaveOutcome.LimitReached)
        {
            throw new SavedLimitReachedException(SavedItemKind.Recipe, limit ?? 0);
        }

        return outcome;
    }
}

/// <summary>
/// Use case: remove a saved recipe (idempotent). Any signed-in user, whatever the level, so a downgraded account can
/// always clear its saves. Recipes unlisted from the catalogue, and saves hidden by a downgrade, can be removed too.
/// </summary>
public sealed class RemoveSavedRecipeHandler(ISavedItemsStore store, SavedItemsPlanSync planSync)
{
    public async Task HandleAsync(SavedRecipeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, _) = await planSync.SyncAsync(cancellationToken);
        await store.RemoveRecipeAsync(userId, command.RecipeId, cancellationToken);
    }
}

/// <summary>
/// Use case: save a menu (idempotent). Signed-in users (User level and above). The id/recipes match is checked by the
/// validator; here the three recipes must be listed in the catalogue index (404 otherwise). An account at its plan's cap
/// of visible saved menus (1 Free, 3 Pro, 99 Premium, none for Admin and above) gets 409 <c>saved-limit-reached</c>
/// (<c>kind</c> = <c>menu</c>); re-saving a menu that is already saved always succeeds.
/// </summary>
public sealed class SaveMenuHandler(ISavedItemsStore store, CatalogueIndex index, SavedItemsPlanSync planSync, PlanLimitsOptions limits)
{
    public async Task HandleAsync(SaveMenuCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        var recipes = index.Current.RecipesById;
        foreach (var recipeId in new[] { command.Body.StarterId, command.Body.MainId, command.Body.DessertId })
        {
            if (!recipes.ContainsKey(recipeId))
            {
                throw new EntityNotFoundException("Recipe", recipeId.ToString());
            }
        }

        var theme = string.IsNullOrWhiteSpace(command.Body.Theme) ? null : command.Body.Theme.Trim();
        var limit = limits.For(level).SavedMenus;
        var outcome = await store.SaveMenuAsync(
            new SavedMenuEntry(userId, command.MenuId, command.Body.StarterId, command.Body.MainId, command.Body.DessertId, theme),
            limit,
            cancellationToken);
        if (outcome == SaveOutcome.LimitReached)
        {
            throw new SavedLimitReachedException(SavedItemKind.Menu, limit ?? 0);
        }
    }
}

/// <summary>
/// Use case: remove a saved menu (idempotent). Any signed-in user, so a downgraded account can always remove the menus
/// it saved (hidden ones included).
/// </summary>
public sealed class RemoveSavedMenuHandler(ISavedItemsStore store, SavedItemsPlanSync planSync)
{
    public async Task HandleAsync(RemoveSavedMenuCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var (userId, _) = await planSync.SyncAsync(cancellationToken);
        await store.RemoveMenuAsync(userId, command.MenuId, cancellationToken);
    }
}

/// <summary>A saved recipe on the dashboard.</summary>
/// <param name="Recipe">The recipe card (no fridge match: <c>coverage</c> 0, no used or missing products).</param>
/// <param name="SavedAt">When it was saved (UTC).</param>
/// <param name="IsMine">
/// True when the caller wrote it (show a "My recipe" tag): it is not counted toward the cap, a downgrade never hides it,
/// and removing it from My Kitchen keeps it in My Recipes (add it back from there).
/// </param>
public sealed record SavedRecipeDto(RecipeCardDto Recipe, DateTimeOffset SavedAt, bool IsMine);

/// <summary>A saved menu on the dashboard.</summary>
/// <param name="MenuId">The menu id (remove it with <c>DELETE /me/saved-menus/{menuId}</c>).</param>
/// <param name="Theme">The theme it was saved with (usually a cuisine code), or null.</param>
/// <param name="SavedAt">When it was saved (UTC).</param>
/// <param name="Starter">The starter, or null when that recipe is no longer listed.</param>
/// <param name="Main">The main course, or null when that recipe is no longer listed.</param>
/// <param name="Dessert">The dessert, or null when that recipe is no longer listed.</param>
/// <param name="TotalMinutes">Sum of the listed courses' minutes.</param>
/// <param name="IsComplete">True when all three recipes are still listed.</param>
/// <param name="Name">The user's own name for the menu (<c>PATCH /me/saved-menus/{menuId}</c>), or null: then show the theme.</param>
/// <param name="Missing">
/// What the menu's listed courses need that the caller's <b>active</b> fridge lacks: required products that are neither in
/// it nor pantry staples (optional ingredients never count), without duplicates, in course order. Empty means "Nothing
/// missing". Computed per request against the fridge as it is now.
/// </param>
public sealed record SavedMenuDto(
    Guid MenuId,
    string? Theme,
    DateTimeOffset SavedAt,
    RecipeCardDto? Starter,
    RecipeCardDto? Main,
    RecipeCardDto? Dessert,
    int TotalMinutes,
    bool IsComplete,
    string? Name,
    IReadOnlyList<MissingProductDto> Missing);

/// <summary>Saves kept for the user but hidden after a downgrade (see <see cref="DashboardResponse.HiddenCount"/>).</summary>
/// <param name="Recipes">Hidden saved recipes.</param>
/// <param name="Menus">Hidden saved menus.</param>
/// <param name="Total">Both together (the number the "kept for you" banner shows; 0 = no banner).</param>
public sealed record HiddenSavedCountDto(int Recipes, int Menus, int Total);

/// <summary>The dashboard: everything the user saved and can see (<c>GET /api/v1/me/dashboard</c>).</summary>
/// <param name="Recipes">
/// Visible saved recipes that can be shown, newest first, in the request language: listed catalogue recipes and the
/// caller's own approved recipes (public or private; <c>isMine</c>).
/// </param>
/// <param name="UnavailableRecipeIds">Visible saved recipes that can no longer be shown (unlisted or deleted since, or no longer approved): offer to remove them.</param>
/// <param name="Menus">Visible saved menus, newest first.</param>
/// <param name="SavedRecipeCount">
/// Visible saved recipes that are not the caller's own, unavailable ones included (what the recipe cap counts; own
/// recipes never count).
/// </param>
/// <param name="SavedRecipeLimit">The recipe cap of this account's plan, or null (no cap: Admin and above).</param>
/// <param name="SavedMenuCount">Visible saved menus (what the menu cap counts).</param>
/// <param name="SavedMenuLimit">The menu cap of this account's plan, or null (no cap: Admin and above).</param>
/// <param name="HiddenCount">
/// Saves hidden by a downgrade, per kind and in total. They are kept, not listed and not counted toward a cap, and come
/// back when the account is again on at least the plan it had when they were hidden.
/// </param>
public sealed record DashboardResponse(
    IReadOnlyList<SavedRecipeDto> Recipes,
    IReadOnlyList<Guid> UnavailableRecipeIds,
    IReadOnlyList<SavedMenuDto> Menus,
    int SavedRecipeCount,
    int? SavedRecipeLimit,
    int SavedMenuCount,
    int? SavedMenuLimit,
    HiddenSavedCountDto HiddenCount);

/// <summary>
/// Use case: the caller's dashboard. Any signed-in user. Syncs the saves with the caller's plan first
/// (<see cref="SavedItemsPlanSync"/>). Cards come from the in-memory catalogue index (no recipe query per item); the
/// caller's own approved recipes the index does not hold (private ones) are read in one query
/// (<see cref="IOwnRecipeCardReader"/>), so they show instead of falling into <c>unavailableRecipeIds</c>. The saved
/// recipe count leaves the caller's own recipes out (they never count toward the cap). Each saved menu's <c>missing</c>
/// list is computed against the caller's active fridge, read once and only when there is a saved menu.
/// </summary>
public sealed class GetDashboardHandler(
    ISavedItemsStore store,
    IOwnRecipeCardReader ownRecipes,
    CatalogueIndex index,
    SavedItemsPlanSync planSync,
    PlanLimitsOptions limits,
    RecipeRatingCache? ratings = null,
    RecipeCommentCountCache? comments = null,
    IUserFridgeStore? fridge = null,
    NutritionAccess? nutrition = null)
{
    public async Task<DashboardResponse> HandleAsync(Language language, CancellationToken cancellationToken)
    {
        var (userId, level) = await planSync.SyncAsync(cancellationToken);
        var data = index.Current;
        var saved = await store.ListAsync(userId, cancellationToken);
        var hidden = await store.HiddenCountAsync(userId, cancellationToken);
        var tier = limits.For(level);
        var withNutrition = nutrition is not null && await nutrition.IsShownAsync(cancellationToken);

        // Every saved recipe the index does not hold is looked up (once): own approved recipes and company-shared ones.
        var ownIds = saved.Recipes.Select(r => r.RecipeId)
            .Concat(saved.Menus.SelectMany(m => new[] { m.StarterId, m.MainId, m.DessertId }));
        var own = await OwnRecipeCards.LoadAsync(ownRecipes, userId, ownIds, data, language, cancellationToken);

        // The menus' "missing" lists are computed against the active fridge: one read, only when there is a saved menu.
        IReadOnlySet<Guid>? fridgeProducts = fridge is not null && saved.Menus.Count > 0
            ? (await fridge.ListAsync(userId, cancellationToken)).Select(i => i.ProductId).ToHashSet()
            : null;

        var recipes = new List<SavedRecipeDto>(saved.Recipes.Count);
        var unavailable = new List<Guid>();
        foreach (var row in saved.Recipes)
        {
            if (Card(row.RecipeId) is { } card)
            {
                recipes.Add(new SavedRecipeDto(card, Utc.From(row.SavedAt), row.IsOwn));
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
                starter is not null && main is not null && dessert is not null,
                row.Name,
                fridgeProducts is null ? [] : RecipeCards.MissingFor([row.StarterId, row.MainId, row.DessertId], data, fridgeProducts, language));
        }).ToList();

        return new DashboardResponse(
            recipes,
            unavailable,
            menus,
            saved.Recipes.Count(r => !r.IsOwn),
            tier.SavedRecipes,
            saved.Menus.Count,
            tier.SavedMenus,
            new HiddenSavedCountDto(hidden.Recipes, hidden.Menus, hidden.Total));

        RecipeCardDto? Card(Guid recipeId) =>
            data.RecipesById.TryGetValue(recipeId, out var recipe)
                ? RecipeCards.Plain(recipe, language, ratings, comments, withNutrition)
                : own.GetValueOrDefault(recipeId);
    }
}

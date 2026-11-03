namespace FridgeFork.Application.Abstractions.Saved;

/// <summary>
/// A user's saved recipes (<c>SavedRecipe</c> rows) and saved menus (<c>SavedMenu</c> rows). Implemented by domain-data
/// in <c>Infrastructure/Persistence/Stores</c>, registered <b>scoped</b> by <c>AddPersistence()</c>.
/// <para>
/// Every method takes the owner's <c>userId</c>, which handlers take from the access token (<c>ICurrentUser</c>), never
/// from the URL or body: an implementation must scope <b>every</b> read and write to that user. Writes commit
/// immediately (their own unit of work). <c>SavedAt</c> is set from the injected <see cref="TimeProvider"/> (UTC).
/// The callers have already checked that the recipes exist and are listed (<c>CatalogueIndex</c>); a foreign-key
/// violation that still happens (a recipe hard-deleted meanwhile) is thrown as
/// <see cref="Persistence.EntityNotFoundException"/>, never as an EF Core or SqlClient exception.
/// </para>
/// </summary>
public interface ISavedItemsStore
{
    /// <summary>
    /// Saves a recipe for the user, idempotently and atomically with respect to the cap:
    /// <list type="bullet">
    /// <item>already saved → <see cref="SaveRecipeOutcome.AlreadySaved"/> (nothing changes, the cap is not checked, so a
    /// user at or over the cap can re-save);</item>
    /// <item>otherwise, when <paramref name="limit"/> is set and the user already has <paramref name="limit"/> or more
    /// saved recipes (all rows, including recipes hidden since) → <see cref="SaveRecipeOutcome.LimitReached"/>, nothing
    /// inserted;</item>
    /// <item>otherwise inserts the row → <see cref="SaveRecipeOutcome.Saved"/>.</item>
    /// </list>
    /// The count check and the insert must not let two concurrent saves of the same user go over the cap (e.g. one
    /// conditional <c>INSERT ... SELECT ... WHERE (SELECT COUNT(*) ...) &lt; @limit</c>, or a serializable transaction).
    /// Two concurrent saves of the same recipe must end with one row and neither may fail (treat a primary-key
    /// violation as <see cref="SaveRecipeOutcome.AlreadySaved"/>).
    /// </summary>
    /// <param name="userId">The owner.</param>
    /// <param name="recipeId">The recipe.</param>
    /// <param name="limit">The cap on saved recipes, or null for no cap (Pro and above).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<SaveRecipeOutcome> SaveRecipeAsync(Guid userId, Guid recipeId, int? limit, CancellationToken cancellationToken);

    /// <summary>Removes a saved recipe. Idempotent: returns false when it was not saved.</summary>
    Task<bool> RemoveRecipeAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken);

    /// <summary>The number of the user's saved-recipe rows (including recipes hidden or deleted since they were saved).</summary>
    Task<int> CountRecipesAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Saves a menu idempotently: inserts the row when (<c>UserId</c>, <c>MenuId</c>) is new and returns true; when it
    /// already exists, changes nothing (the first <c>SavedAt</c> and <c>Theme</c> stay) and returns false. A
    /// primary-key violation from a concurrent save counts as "already exists". The caller has verified that
    /// <see cref="SavedMenuEntry.MenuId"/> is the key of the three recipe ids.
    /// </summary>
    Task<bool> SaveMenuAsync(SavedMenuEntry menu, CancellationToken cancellationToken);

    /// <summary>Removes a saved menu. Idempotent: returns false when it was not saved.</summary>
    Task<bool> RemoveMenuAsync(Guid userId, Guid menuId, CancellationToken cancellationToken);

    /// <summary>
    /// Everything the user saved, for the dashboard: every saved-recipe row and every saved-menu row (recipes hidden or
    /// soft-deleted since are included; the caller decides what to show), each list newest first (<c>SavedAt</c>
    /// descending, then id ascending). Read-only, no tracking.
    /// </summary>
    Task<SavedItems> ListAsync(Guid userId, CancellationToken cancellationToken);
}

/// <summary>The outcome of <see cref="ISavedItemsStore.SaveRecipeAsync"/>.</summary>
public enum SaveRecipeOutcome
{
    /// <summary>A new row was inserted.</summary>
    Saved = 0,

    /// <summary>The recipe was already saved; nothing changed.</summary>
    AlreadySaved = 1,

    /// <summary>The user is at or over the cap; nothing changed.</summary>
    LimitReached = 2,
}

/// <summary>A menu to save (maps 1:1 onto a <c>SavedMenu</c> row; <c>SavedAt</c> is set by the store).</summary>
/// <param name="UserId">The owner (from the access token).</param>
/// <param name="MenuId">The deterministic menu key (<c>MenuKey.From(StarterId, MainId, DessertId)</c>).</param>
/// <param name="StarterId">Starter recipe id.</param>
/// <param name="MainId">Main course recipe id.</param>
/// <param name="DessertId">Dessert recipe id.</param>
/// <param name="Theme">The menu's theme (usually its cuisine code), at most 60 characters, or null.</param>
public sealed record SavedMenuEntry(Guid UserId, Guid MenuId, Guid StarterId, Guid MainId, Guid DessertId, string? Theme);

/// <summary>A saved-recipe row.</summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="SavedAt">When it was saved (UTC).</param>
public sealed record SavedRecipeRecord(Guid RecipeId, DateTime SavedAt);

/// <summary>A saved-menu row.</summary>
/// <param name="MenuId">The menu key.</param>
/// <param name="StarterId">Starter recipe id.</param>
/// <param name="MainId">Main course recipe id.</param>
/// <param name="DessertId">Dessert recipe id.</param>
/// <param name="Theme">Theme, or null.</param>
/// <param name="SavedAt">When it was saved (UTC).</param>
public sealed record SavedMenuRecord(Guid MenuId, Guid StarterId, Guid MainId, Guid DessertId, string? Theme, DateTime SavedAt);

/// <summary>Everything a user saved.</summary>
/// <param name="Recipes">Saved recipes, newest first.</param>
/// <param name="Menus">Saved menus, newest first.</param>
public sealed record SavedItems(IReadOnlyList<SavedRecipeRecord> Recipes, IReadOnlyList<SavedMenuRecord> Menus);

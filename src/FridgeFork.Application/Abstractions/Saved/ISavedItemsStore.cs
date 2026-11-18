using FridgeFork.Domain.Common;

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
/// <para>
/// <b>Hidden rows.</b> When an account drops to a lower plan, its saves are hidden, not deleted
/// (<see cref="SyncPlanAsync"/>): a hidden row has <c>HiddenAt</c> and <c>HiddenFromPlan</c> set. A row is
/// <b>visible</b> when <c>HiddenAt</c> is null. Hidden rows are never listed and never count toward a cap: every list and
/// count of this port is over visible rows only, except <see cref="HiddenCountAsync"/>. The handlers call
/// <see cref="SyncPlanAsync"/> first, so the rows match the caller's current plan before anything else runs.
/// </para>
/// <para>
/// <b>Caps</b> (save recipe, save menu) are enforced atomically per user: the count and the insert or un-hide must not
/// let two concurrent saves of the same user go over the cap. Use the pattern of the current recipe save: one statement
/// whose existence probe and count take <c>UPDLOCK, HOLDLOCK</c> range locks on the user's rows (or the same hints inside
/// one transaction).
/// </para>
/// <para>
/// <b>Own recipes.</b> A saved-recipe row is <b>own</b> when its recipe has <c>Origin</c> = User and <c>AuthorId</c> =
/// the row's <c>UserId</c> (the user wrote it; whatever its visibility, deleted or not). Own rows are the author's
/// recipes in My Kitchen: they <b>never count toward the recipe cap</b> (every recipe count of this port leaves them out)
/// and are <b>never hidden by a downgrade</b> (<see cref="SyncPlanAsync"/> skips them).
/// </para>
/// </summary>
public interface ISavedItemsStore
{
    /// <summary>
    /// Saves a recipe for the user, idempotently and atomically with respect to the cap:
    /// <list type="bullet">
    /// <item>already saved and visible → <see cref="SaveOutcome.AlreadySaved"/> (nothing changes, the cap is not checked,
    /// so a user at or over the cap can re-save);</item>
    /// <item>otherwise, when <paramref name="limit"/> is set and the user already has <paramref name="limit"/> or more
    /// <b>visible, not own</b> saved recipes (see "Own recipes" above) → <see cref="SaveOutcome.LimitReached"/>, nothing
    /// written;</item>
    /// <item>otherwise, when the recipe is saved as a <b>hidden</b> row → that row is made visible again
    /// (<c>HiddenAt</c> and <c>HiddenFromPlan</c> cleared; <c>SavedAt</c> stays) → <see cref="SaveOutcome.Saved"/>;</item>
    /// <item>otherwise inserts the row → <see cref="SaveOutcome.Saved"/>.</item>
    /// </list>
    /// Two concurrent saves of the same recipe must end with one row and neither may fail (treat a primary-key
    /// violation as <see cref="SaveOutcome.AlreadySaved"/>). The handler passes <paramref name="limit"/> = null when the
    /// recipe is the user's own (an own recipe is saved without any cap check).
    /// </summary>
    /// <param name="userId">The owner.</param>
    /// <param name="recipeId">The recipe.</param>
    /// <param name="limit">
    /// The cap on visible, not own saved recipes, or null for no cap (Admin and above, or the user's own recipe).
    /// </param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<SaveOutcome> SaveRecipeAsync(Guid userId, Guid recipeId, int? limit, CancellationToken cancellationToken);

    /// <summary>
    /// Removes a saved recipe, visible or hidden. Idempotent: returns false when it was not saved.
    /// </summary>
    Task<bool> RemoveRecipeAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken);

    /// <summary>
    /// The number of the user's <b>visible, not own</b> saved-recipe rows (including recipes unlisted or deleted from the
    /// catalogue since they were saved; excluding rows hidden by a downgrade and the user's own recipes). This is what the
    /// recipe cap counts.
    /// </summary>
    Task<int> CountRecipesAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Saves a menu, idempotently and atomically with respect to the cap, with exactly the rules of
    /// <see cref="SaveRecipeAsync"/> keyed by (<c>UserId</c>, <c>MenuId</c>):
    /// <list type="bullet">
    /// <item>already saved and visible → <see cref="SaveOutcome.AlreadySaved"/> (nothing changes: the first
    /// <c>SavedAt</c> and <c>Theme</c> stay; the cap is not checked);</item>
    /// <item>otherwise, when <paramref name="limit"/> is set and the user already has <paramref name="limit"/> or more
    /// visible saved menus → <see cref="SaveOutcome.LimitReached"/>, nothing written;</item>
    /// <item>otherwise, when the menu is saved as a hidden row → that row is made visible again (<c>SavedAt</c> and
    /// <c>Theme</c> stay) → <see cref="SaveOutcome.Saved"/>;</item>
    /// <item>otherwise inserts the row → <see cref="SaveOutcome.Saved"/>.</item>
    /// </list>
    /// A primary-key violation from a concurrent save counts as <see cref="SaveOutcome.AlreadySaved"/>. The caller has
    /// verified that <see cref="SavedMenuEntry.MenuId"/> is the key of the three recipe ids.
    /// </summary>
    /// <param name="entry">The menu to save.</param>
    /// <param name="limit">The cap on visible saved menus, or null for no cap (Admin and above).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<SaveOutcome> SaveMenuAsync(SavedMenuEntry entry, int? limit, CancellationToken cancellationToken);

    /// <summary>Removes a saved menu, visible or hidden. Idempotent: returns false when it was not saved.</summary>
    Task<bool> RemoveMenuAsync(Guid userId, Guid menuId, CancellationToken cancellationToken);

    /// <summary>The number of the user's <b>visible</b> saved-menu rows. This is what the menu cap counts.</summary>
    Task<int> CountMenusAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Sets (or clears) the user's own name of a saved menu: <c>SavedMenus.Name</c> of the row (<paramref name="userId"/>,
    /// <paramref name="menuId"/>) becomes <paramref name="name"/> (already trimmed plain text of 1–80 characters, or null
    /// to fall back to the theme). Only a <b>visible</b> row is renamed; nothing else changes (<c>SavedAt</c>,
    /// <c>Theme</c> and the recipes stay). One statement, scoped to the user.
    /// </summary>
    /// <param name="userId">The owner (from the access token).</param>
    /// <param name="menuId">The menu key.</param>
    /// <param name="name">The new name, or null to clear it.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>
    /// True when the user has this menu saved and visible (also when the name was already that value); false when it is
    /// not saved, is hidden by a downgrade, or is another user's menu (nothing changes then).
    /// </returns>
    Task<bool> RenameMenuAsync(Guid userId, Guid menuId, string? name, CancellationToken cancellationToken);

    /// <summary>
    /// How many of the user's saved recipes and saved menus are hidden (<c>HiddenAt</c> set), for the dashboard's "kept for
    /// you" banner. Read-only.
    /// </summary>
    Task<HiddenSavedCount> HiddenCountAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Everything the user saved and can see, for the dashboard: every <b>visible</b> saved-recipe row and every visible
    /// saved-menu row (recipes unlisted or soft-deleted from the catalogue since are included; the caller decides what to
    /// show; hidden rows are left out), each list newest first (<c>SavedAt</c> descending, then id ascending). Read-only,
    /// no tracking. Each recipe row carries <see cref="SavedRecipeRecord.IsOwn"/> (projected in the same query from the
    /// recipe's <c>Origin</c> and <c>AuthorId</c>).
    /// </summary>
    Task<SavedItems> ListAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Brings the user's saved rows in line with their current plan. The store keeps the plan the rows were last synced
    /// to in <c>AspNetUsers.SavedItemsPlan</c>, as a <b>role name</b> (<see cref="Roles"/>: <c>User</c>, <c>Pro</c>,
    /// <c>Premium</c>, <c>Admin</c>, <c>SuperAdmin</c>), never as a <see cref="RoleLevel"/> number; names are mapped to
    /// levels with <see cref="Roles.LevelOf"/> (case-insensitive; an unknown name counts as <see cref="RoleLevel.None"/>).
    /// <para>
    /// Atomic per user: one transaction that first locks the user's <c>AspNetUsers</c> row (<c>UPDLOCK</c>), so two
    /// concurrent syncs (or a sync racing a save, which locks the saved rows) cannot hide or restore twice.
    /// </para>
    /// <list type="bullet">
    /// <item><b>No stored plan</b> (null): store the name of <paramref name="level"/>; nothing is hidden or restored →
    /// <see cref="PlanSyncKind.Recorded"/>.</item>
    /// <item><b>Same level</b>: write nothing → <see cref="PlanSyncKind.Unchanged"/>.</item>
    /// <item><b>Drop</b> (<paramref name="level"/> below the stored level): every visible row in <c>SavedRecipes</c>
    /// <b>except own rows</b> (see "Own recipes" above; they always stay visible) and every visible row in
    /// <c>SavedMenus</c> of the user gets <c>HiddenAt</c> = <paramref name="nowUtc"/> and <c>HiddenFromPlan</c> = the
    /// <b>stored</b> (previous) plan name; then the new plan name is stored → <see cref="PlanSyncKind.Hidden"/>
    /// (<see cref="PlanSyncResult.Recipes"/> counts only the rows actually hidden). Rows that were already hidden keep
    /// their <c>HiddenAt</c> and <c>HiddenFromPlan</c>.</item>
    /// <item><b>Rise</b> (<paramref name="level"/> above the stored level): every hidden row of the user whose
    /// <c>HiddenFromPlan</c> maps to a level at or below <paramref name="level"/> is made visible again (<c>HiddenAt</c>
    /// and <c>HiddenFromPlan</c> cleared, <c>SavedAt</c> kept; no cap applies, an account may end up over its cap); then
    /// the new plan name is stored → <see cref="PlanSyncKind.Restored"/> (also when no row qualified).</item>
    /// </list>
    /// An account that does not exist: nothing is written → <see cref="PlanSyncKind.Unchanged"/>.
    /// </summary>
    /// <param name="userId">The owner (from the access token).</param>
    /// <param name="level">The caller's effective level now (User or above; <see cref="RoleLevel.None"/> throws <see cref="ArgumentOutOfRangeException"/>).</param>
    /// <param name="nowUtc">The request's "now": <c>HiddenAt</c> of rows hidden by a drop.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What changed, with the number of rows hidden or restored.</returns>
    Task<PlanSyncResult> SyncPlanAsync(Guid userId, RoleLevel level, DateTime nowUtc, CancellationToken cancellationToken);
}

/// <summary>The outcome of <see cref="ISavedItemsStore.SaveRecipeAsync"/> and <see cref="ISavedItemsStore.SaveMenuAsync"/>.</summary>
public enum SaveOutcome
{
    /// <summary>A new row was inserted, or a hidden row was made visible again.</summary>
    Saved = 0,

    /// <summary>The item was already saved and visible; nothing changed.</summary>
    AlreadySaved = 1,

    /// <summary>The user is at or over the cap; nothing changed.</summary>
    LimitReached = 2,
}

/// <summary>What <see cref="ISavedItemsStore.SyncPlanAsync"/> did.</summary>
public enum PlanSyncKind
{
    /// <summary>The stored plan already matched (or the account does not exist); nothing was written.</summary>
    Unchanged = 0,

    /// <summary>No plan was stored yet; it was recorded, nothing hidden or restored.</summary>
    Recorded = 1,

    /// <summary>The plan dropped: the visible rows were hidden.</summary>
    Hidden = 2,

    /// <summary>The plan rose: the qualifying hidden rows were made visible again.</summary>
    Restored = 3,
}

/// <summary>The outcome of <see cref="ISavedItemsStore.SyncPlanAsync"/>.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="Recipes">Saved-recipe rows hidden (<see cref="PlanSyncKind.Hidden"/>) or restored (<see cref="PlanSyncKind.Restored"/>); 0 otherwise.</param>
/// <param name="Menus">Saved-menu rows hidden or restored; 0 otherwise.</param>
public sealed record PlanSyncResult(PlanSyncKind Kind, int Recipes, int Menus)
{
    /// <summary>Nothing changed.</summary>
    public static PlanSyncResult Unchanged { get; } = new(PlanSyncKind.Unchanged, 0, 0);
}

/// <summary>How many saves are hidden (see <see cref="ISavedItemsStore.HiddenCountAsync"/>).</summary>
/// <param name="Recipes">Hidden saved recipes.</param>
/// <param name="Menus">Hidden saved menus.</param>
public sealed record HiddenSavedCount(int Recipes, int Menus)
{
    /// <summary>Hidden recipes and menus together.</summary>
    public int Total => Recipes + Menus;
}

/// <summary>A menu to save (maps 1:1 onto a <c>SavedMenu</c> row; <c>SavedAt</c> is set by the store).</summary>
/// <param name="UserId">The owner (from the access token).</param>
/// <param name="MenuId">The deterministic menu key (<c>MenuKey.From(StarterId, MainId, DessertId)</c>).</param>
/// <param name="StarterId">Starter recipe id.</param>
/// <param name="MainId">Main course recipe id.</param>
/// <param name="DessertId">Dessert recipe id.</param>
/// <param name="Theme">The menu's theme (usually its cuisine code), at most 60 characters, or null.</param>
public sealed record SavedMenuEntry(Guid UserId, Guid MenuId, Guid StarterId, Guid MainId, Guid DessertId, string? Theme);

/// <summary>A visible saved-recipe row.</summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="SavedAt">When it was saved (UTC).</param>
/// <param name="IsOwn">
/// True when the user wrote the recipe (<c>Origin</c> = User and <c>AuthorId</c> = the user): it does not count toward the
/// recipe cap and is never hidden by a downgrade.
/// </param>
public sealed record SavedRecipeRecord(Guid RecipeId, DateTime SavedAt, bool IsOwn = false);

/// <summary>A visible saved-menu row.</summary>
/// <param name="MenuId">The menu key.</param>
/// <param name="StarterId">Starter recipe id.</param>
/// <param name="MainId">Main course recipe id.</param>
/// <param name="DessertId">Dessert recipe id.</param>
/// <param name="Theme">Theme, or null.</param>
/// <param name="SavedAt">When it was saved (UTC).</param>
/// <param name="Name">The user's own name for the menu (<c>SavedMenus.Name</c>), or null (the app falls back to the theme).</param>
public sealed record SavedMenuRecord(
    Guid MenuId,
    Guid StarterId,
    Guid MainId,
    Guid DessertId,
    string? Theme,
    DateTime SavedAt,
    string? Name = null);

/// <summary>Everything a user saved and can see (visible rows only).</summary>
/// <param name="Recipes">Visible saved recipes, newest first.</param>
/// <param name="Menus">Visible saved menus, newest first.</param>
public sealed record SavedItems(IReadOnlyList<SavedRecipeRecord> Recipes, IReadOnlyList<SavedMenuRecord> Menus);

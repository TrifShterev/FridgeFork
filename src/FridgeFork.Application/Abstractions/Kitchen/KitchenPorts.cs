using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Abstractions.Kitchen;

// My Kitchen: custom menus, cookbooks and the meal planner. Implemented by domain-data in
// Infrastructure/Persistence/Stores (KitchenMenuStore, CookbookStore, MealPlanStore, KitchenTargetReader), registered
// SCOPED by AddPersistence(). Shared rules for every port in this file:
//
// - Every method takes the owner's userId, which handlers take from the access token (ICurrentUser), never from the URL
//   or body. EVERY statement (read, insert, update, delete) is scoped to that user, so an id that belongs to another
//   user behaves exactly like an id that does not exist (NotFound / false / null), never as a 403.
// - Writes commit on their own (one unit of work per call, run through the execution strategy so a transient retry
//   repeats the whole unit). CreatedAt / UpdatedAt come from the injected TimeProvider (UTC), one "now" per call.
// - Reads are read-only (AsNoTracking) and return the plain records below, never EF types.
// - Errors are never EF Core or SqlClient exceptions. A foreign-key violation (SQL error 547) caused by a target that
//   was deleted between the handler's ownership check and the write is thrown as Persistence.EntityNotFoundException,
//   and nothing is written.
// - "Visible" means HiddenAt is null. Hidden custom menus and cookbooks (hidden by a plan downgrade in
//   ISavedItemsStore.SyncPlanAsync, which domain-data extends to KitchenMenus and Cookbooks) are never listed, never
//   returned by Get, never updated and never counted toward a cap; only Delete and the hidden counts see them.
// - Caps are enforced atomically per user, like ISavedItemsStore.SaveMenuAsync: one transaction that first locks the
//   user's AspNetUsers row (UPDLOCK) or takes UPDLOCK, HOLDLOCK range locks on the user's rows, then counts, then
//   inserts, so two concurrent creates of the same user can never go over the cap together.

/// <summary>The outcome of a kitchen write.</summary>
public enum KitchenWriteOutcome
{
    /// <summary>A new row was inserted.</summary>
    Created = 0,

    /// <summary>An existing visible row of the user was changed.</summary>
    Updated = 1,

    /// <summary>The user is at or over the cap; nothing was written.</summary>
    LimitReached = 2,

    /// <summary>The row does not exist, is hidden, or is another user's; nothing was written.</summary>
    NotFound = 3,
}

// ---------------------------------------------------------------- Custom menus

/// <summary>
/// The user's custom menus (<c>KitchenMenus</c> + <c>KitchenMenuItems</c>): named, ordered lists of recipes, each with
/// a course. See the shared rules at the top of this file.
/// </summary>
public interface IKitchenMenuStore
{
    /// <summary>
    /// Inserts a custom menu with <see cref="KitchenMenuWrite.Id"/> (a new id chosen by the handler),
    /// <c>Name</c>, <c>CreatedAt</c> = <c>UpdatedAt</c> = now, <c>HiddenAt</c> and <c>HiddenFromPlan</c> null, and one
    /// <c>KitchenMenuItems</c> row per item with <c>Position</c> = the item's 0-based index in
    /// <see cref="KitchenMenuWrite.Items"/>.
    /// <para>
    /// Cap: when <paramref name="limit"/> is set and the user already has <paramref name="limit"/> or more <b>visible</b>
    /// custom menus → <see cref="KitchenWriteOutcome.LimitReached"/>, nothing written. The count and the insert run in
    /// one transaction under the user lock (see the file header).
    /// </para>
    /// </summary>
    /// <param name="userId">The owner.</param>
    /// <param name="menu">The menu (name trimmed and validated; 1–12 items, recipes checked by the handler).</param>
    /// <param name="limit">The cap on visible custom menus, or null for no cap (Admin and above).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns><see cref="KitchenWriteOutcome.Created"/> or <see cref="KitchenWriteOutcome.LimitReached"/>.</returns>
    Task<KitchenWriteOutcome> CreateAsync(Guid userId, KitchenMenuWrite menu, int? limit, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the name and the whole ordered item list of the user's <b>visible</b> custom menu
    /// <see cref="KitchenMenuWrite.Id"/>: the old items are deleted and the new ones inserted with <c>Position</c> = the
    /// 0-based index; <c>UpdatedAt</c> = now (also when nothing changed); <c>CreatedAt</c> stays. One transaction.
    /// No cap applies. Cookbook and meal-plan entries that point at the menu are kept.
    /// </summary>
    /// <returns>
    /// <see cref="KitchenWriteOutcome.Updated"/>, or <see cref="KitchenWriteOutcome.NotFound"/> when the menu does not
    /// exist, is hidden, or is another user's (nothing written).
    /// </returns>
    Task<KitchenWriteOutcome> UpdateAsync(Guid userId, KitchenMenuWrite menu, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the user's custom menu, <b>visible or hidden</b>, in one transaction: first the cookbook entries and
    /// meal-plan entries that point at it (<c>KitchenDependents.DeleteForKitchenMenuAsync</c>), then the menu (its items
    /// cascade). Idempotent.
    /// </summary>
    /// <returns>True when the user had the menu; false otherwise (another user's id included; nothing deleted).</returns>
    Task<bool> DeleteAsync(Guid userId, Guid menuId, CancellationToken cancellationToken);

    /// <summary>The user's <b>visible</b> custom menu with its items ordered by <c>Position</c>, or null (missing, hidden or another user's).</summary>
    Task<KitchenMenuRecord?> GetAsync(Guid userId, Guid menuId, CancellationToken cancellationToken);

    /// <summary>
    /// Every <b>visible</b> custom menu of the user with its items (ordered by <c>Position</c>), newest first
    /// (<c>CreatedAt</c> descending, then <c>Id</c> ascending), plus the number of the user's hidden custom menus. Two
    /// round trips at most (menus with items, hidden count); no N+1.
    /// </summary>
    Task<KitchenMenuList> ListAsync(Guid userId, CancellationToken cancellationToken);
}

/// <summary>A custom menu to create or replace.</summary>
/// <param name="Id">The menu id (new for a create, the route id for a replace).</param>
/// <param name="Name">The name: trimmed one-line plain text, 1–80 characters.</param>
/// <param name="Items">The items in order (1–12, distinct recipes); <c>Position</c> = index.</param>
public sealed record KitchenMenuWrite(Guid Id, string Name, IReadOnlyList<KitchenMenuItemWrite> Items);

/// <summary>One item of a custom menu to write.</summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="Course">The course the user tagged it with.</param>
public sealed record KitchenMenuItemWrite(Guid RecipeId, Course Course);

/// <summary>A visible custom menu.</summary>
/// <param name="Id">The menu id.</param>
/// <param name="Name">The name.</param>
/// <param name="CreatedAt">When it was created (UTC).</param>
/// <param name="UpdatedAt">When it was last replaced (UTC).</param>
/// <param name="Items">Its items, ordered by <c>Position</c>.</param>
public sealed record KitchenMenuRecord(
    Guid Id,
    string Name,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    IReadOnlyList<KitchenMenuItemRecord> Items);

/// <summary>One stored item of a custom menu.</summary>
/// <param name="Position">0-based position.</param>
/// <param name="RecipeId">The recipe (may since have been unlisted from the catalogue; the caller decides what to show).</param>
/// <param name="Course">The course.</param>
public sealed record KitchenMenuItemRecord(int Position, Guid RecipeId, Course Course);

/// <summary>The user's visible custom menus and how many are hidden.</summary>
/// <param name="Menus">Visible custom menus, newest first.</param>
/// <param name="HiddenCount">Custom menus hidden by a downgrade (kept, restored on a matching upgrade).</param>
public sealed record KitchenMenuList(IReadOnlyList<KitchenMenuRecord> Menus, int HiddenCount);

// ---------------------------------------------------------------- Cookbooks

/// <summary>
/// The user's cookbooks (<c>Cookbooks</c> + <c>CookbookEntries</c>): named, ordered collections of recipes, saved menus
/// and custom menus. See the shared rules at the top of this file.
/// <para>
/// Entries map onto <c>CookbookEntries</c> as: <c>Kind</c> = <see cref="CookbookEntryWrite.Kind"/>; exactly the target
/// column of that kind is set to <see cref="CookbookEntryWrite.TargetId"/> (<c>RecipeId</c> for
/// <see cref="KitchenItemKind.Recipe"/>, <c>SavedMenuId</c> for <see cref="KitchenItemKind.SavedMenu"/>,
/// <c>KitchenMenuId</c> for <see cref="KitchenItemKind.KitchenMenu"/>), the other two are null; <c>UserId</c> = the owner
/// (it backs the composite FK to <c>SavedMenus</c>); <c>Position</c> = the entry's 0-based index.
/// </para>
/// </summary>
public interface ICookbookStore
{
    /// <summary>
    /// Inserts a cookbook with <see cref="CookbookWrite.Id"/> (new, chosen by the handler), <c>Name</c>,
    /// <c>Description</c>, <c>CreatedAt</c> = <c>UpdatedAt</c> = now, not hidden, and its entries (possibly none).
    /// <para>
    /// Cap: when <paramref name="limit"/> is set and the user already has <paramref name="limit"/> or more <b>visible</b>
    /// cookbooks → <see cref="KitchenWriteOutcome.LimitReached"/>, nothing written. Count and insert in one transaction
    /// under the user lock.
    /// </para>
    /// </summary>
    /// <returns><see cref="KitchenWriteOutcome.Created"/> or <see cref="KitchenWriteOutcome.LimitReached"/>.</returns>
    Task<KitchenWriteOutcome> CreateAsync(Guid userId, CookbookWrite cookbook, int? limit, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the name, the description and the whole ordered entry list of the user's <b>visible</b> cookbook
    /// <see cref="CookbookWrite.Id"/> (old entries deleted, new ones inserted; <c>UpdatedAt</c> = now; <c>CreatedAt</c>
    /// stays). One transaction. No cap applies.
    /// </summary>
    /// <returns><see cref="KitchenWriteOutcome.Updated"/>, or <see cref="KitchenWriteOutcome.NotFound"/> (missing, hidden or another user's; nothing written).</returns>
    Task<KitchenWriteOutcome> UpdateAsync(Guid userId, CookbookWrite cookbook, CancellationToken cancellationToken);

    /// <summary>Deletes the user's cookbook, <b>visible or hidden</b>, with its entries (cascade). Idempotent.</summary>
    /// <returns>True when the user had it; false otherwise (another user's id included; nothing deleted).</returns>
    Task<bool> DeleteAsync(Guid userId, Guid cookbookId, CancellationToken cancellationToken);

    /// <summary>The user's <b>visible</b> cookbook with its entries ordered by <c>Position</c>, or null (missing, hidden or another user's).</summary>
    Task<CookbookRecord?> GetAsync(Guid userId, Guid cookbookId, CancellationToken cancellationToken);

    /// <summary>
    /// Every <b>visible</b> cookbook of the user with its entries (each ordered by <c>Position</c>), most recently updated
    /// first (<c>UpdatedAt</c> descending, then <c>Id</c> ascending), plus the number of the user's hidden cookbooks. No N+1.
    /// </summary>
    Task<CookbookList> ListAsync(Guid userId, CancellationToken cancellationToken);
}

/// <summary>A cookbook to create or replace.</summary>
/// <param name="Id">The cookbook id (new for a create, the route id for a replace).</param>
/// <param name="Name">Trimmed one-line plain text, 1–80 characters.</param>
/// <param name="Description">Trimmed plain text (line feeds allowed), at most 300 characters, or null.</param>
/// <param name="Entries">The entries in order (0–200, distinct by kind and target); <c>Position</c> = index.</param>
public sealed record CookbookWrite(Guid Id, string Name, string? Description, IReadOnlyList<CookbookEntryWrite> Entries);

/// <summary>One cookbook entry to write.</summary>
/// <param name="Kind">What it points at.</param>
/// <param name="TargetId">The recipe id, saved-menu key or custom-menu id (owned by the user; checked by the handler).</param>
public sealed record CookbookEntryWrite(KitchenItemKind Kind, Guid TargetId);

/// <summary>A visible cookbook.</summary>
/// <param name="Id">The cookbook id.</param>
/// <param name="Name">The name.</param>
/// <param name="Description">The description, or null.</param>
/// <param name="CreatedAt">When it was created (UTC).</param>
/// <param name="UpdatedAt">When it was last replaced (UTC).</param>
/// <param name="Entries">Its entries, ordered by <c>Position</c>.</param>
public sealed record CookbookRecord(
    Guid Id,
    string Name,
    string? Description,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    IReadOnlyList<CookbookEntryRecord> Entries);

/// <summary>One stored cookbook entry.</summary>
/// <param name="Position">0-based position.</param>
/// <param name="Kind">What it points at.</param>
/// <param name="TargetId">The id in the target column of <paramref name="Kind"/>.</param>
public sealed record CookbookEntryRecord(int Position, KitchenItemKind Kind, Guid TargetId);

/// <summary>The user's visible cookbooks and how many are hidden.</summary>
/// <param name="Cookbooks">Visible cookbooks, most recently updated first.</param>
/// <param name="HiddenCount">Cookbooks hidden by a downgrade.</param>
public sealed record CookbookList(IReadOnlyList<CookbookRecord> Cookbooks, int HiddenCount);

// ---------------------------------------------------------------- Meal planner

/// <summary>
/// The user's meal plan (<c>MealPlanEntries</c>): one calendar per user, each entry a recipe, saved menu or custom menu on
/// a date and in a meal slot. Targets map onto the three target columns exactly as for <see cref="ICookbookStore"/>.
/// Entries are never hidden by a downgrade (the planner locks instead). See the shared rules at the top of this file.
/// <para>
/// <b>Order</b> everywhere: <c>Date</c> ascending, then <c>Slot</c> (Breakfast, Lunch, Dinner, Snack), then timed
/// entries before untimed ones, then <c>Time</c> ascending, then <c>Position</c> ascending, then <c>CreatedAt</c>
/// ascending, then <c>Id</c> ascending. <c>Position</c> is a sort key within (date, slot); it is not renumbered and need
/// not be contiguous. <c>Time</c> is an optional time of day (whole minutes) next to the slot.
/// </para>
/// </summary>
public interface IMealPlanStore
{
    /// <summary>
    /// The user's entries with <paramref name="from"/> ≤ <c>Date</c> ≤ <paramref name="to"/> (both inclusive; the caller
    /// guarantees <paramref name="from"/> ≤ <paramref name="to"/> and a span of at most 100 days), in the order above.
    /// One round trip on the <c>(UserId, Date)</c> index.
    /// </summary>
    Task<IReadOnlyList<MealPlanEntryRecord>> ListAsync(Guid userId, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <summary>The user's entry, or null (missing or another user's).</summary>
    Task<MealPlanEntryRecord?> GetAsync(Guid userId, Guid entryId, CancellationToken cancellationToken);

    /// <summary>
    /// Inserts an entry with <see cref="MealPlanEntryWrite.Id"/> (new, chosen by the handler), <c>CreatedAt</c> = now.
    /// <c>Position</c> = <see cref="MealPlanEntryWrite.Position"/> when given; when null, one more than the highest
    /// <c>Position</c> of the user's entries on that date and slot (0 when there are none).
    /// <para>
    /// Day cap: when the user already has <paramref name="maxPerDay"/> or more entries on
    /// <see cref="MealPlanEntryWrite.Date"/> (all slots together) → <see cref="KitchenWriteOutcome.LimitReached"/>,
    /// nothing written. The count, the position probe and the insert run in one transaction under the user lock.
    /// </para>
    /// </summary>
    /// <returns><see cref="KitchenWriteOutcome.Created"/> or <see cref="KitchenWriteOutcome.LimitReached"/>.</returns>
    Task<KitchenWriteOutcome> AddAsync(Guid userId, MealPlanEntryWrite entry, int maxPerDay, CancellationToken cancellationToken);

    /// <summary>
    /// Moves or edits the user's entry: sets <c>Date</c>, <c>Slot</c>, <c>Position</c>, <c>Servings</c> and <c>Time</c>
    /// from <paramref name="change"/> (a null <c>Time</c> clears it; the target and <c>CreatedAt</c> never change). When the date changes, the day cap of
    /// <see cref="AddAsync"/> applies to the new date (the entry itself not counted) → <see cref="KitchenWriteOutcome.LimitReached"/>,
    /// nothing written. One transaction under the user lock.
    /// </summary>
    /// <returns><see cref="KitchenWriteOutcome.Updated"/>, <see cref="KitchenWriteOutcome.NotFound"/> (missing or another user's) or <see cref="KitchenWriteOutcome.LimitReached"/>.</returns>
    Task<KitchenWriteOutcome> UpdateAsync(Guid userId, Guid entryId, MealPlanEntryChange change, int maxPerDay, CancellationToken cancellationToken);

    /// <summary>Deletes the user's entry. Idempotent.</summary>
    /// <returns>True when the user had it; false otherwise (another user's id included; nothing deleted).</returns>
    Task<bool> DeleteAsync(Guid userId, Guid entryId, CancellationToken cancellationToken);
}

/// <summary>A meal-plan entry to insert.</summary>
/// <param name="Id">The new entry id.</param>
/// <param name="Date">The calendar day.</param>
/// <param name="Slot">The meal slot.</param>
/// <param name="Position">The sort key within the date and slot, or null to append.</param>
/// <param name="Kind">What it points at.</param>
/// <param name="TargetId">The recipe id, saved-menu key or custom-menu id (owned by the user; checked by the handler).</param>
/// <param name="Servings">The servings to cook (1–24), or null for the recipe's own servings.</param>
/// <param name="Time">The optional time of day (whole minutes; stored as <c>time(0)</c>), or null for none.</param>
public sealed record MealPlanEntryWrite(
    Guid Id,
    DateOnly Date,
    MealSlot Slot,
    int? Position,
    KitchenItemKind Kind,
    Guid TargetId,
    int? Servings,
    TimeOnly? Time = null);

/// <summary>A move or edit of a meal-plan entry (every field is written, so a null <paramref name="Time"/> clears it).</summary>
/// <param name="Date">The new calendar day.</param>
/// <param name="Slot">The new meal slot.</param>
/// <param name="Position">The new sort key within the date and slot.</param>
/// <param name="Servings">The new servings (1–24), or null for the recipe's own servings.</param>
/// <param name="Time">The new time of day (whole minutes), or null for none.</param>
public sealed record MealPlanEntryChange(DateOnly Date, MealSlot Slot, int Position, int? Servings, TimeOnly? Time = null);

/// <summary>A stored meal-plan entry.</summary>
/// <param name="Id">The entry id.</param>
/// <param name="Date">The calendar day.</param>
/// <param name="Slot">The meal slot.</param>
/// <param name="Position">The sort key within the date and slot.</param>
/// <param name="Kind">What it points at.</param>
/// <param name="TargetId">The id in the target column of <paramref name="Kind"/>.</param>
/// <param name="Servings">The servings, or null.</param>
/// <param name="CreatedAt">When it was added (UTC).</param>
/// <param name="Time">The time of day, or null for none.</param>
public sealed record MealPlanEntryRecord(
    Guid Id,
    DateOnly Date,
    MealSlot Slot,
    int Position,
    KitchenItemKind Kind,
    Guid TargetId,
    int? Servings,
    DateTime CreatedAt,
    TimeOnly? Time = null);

// ---------------------------------------------------------------- Ownership of targets

/// <summary>
/// What the user may put in a custom menu, a cookbook or the meal plan: the ids the handlers check every written target
/// against (a target that is not here is answered 404, so another user's id looks like an unknown one).
/// </summary>
public interface IKitchenTargetReader
{
    /// <summary>
    /// The user's targets, in one read-only call (a few small id-only queries, no tracking):
    /// <list type="bullet">
    /// <item><see cref="KitchenTargets.SavedRecipeIds"/>: <c>RecipeId</c> of the user's <b>visible</b> <c>SavedRecipes</c>
    /// rows.</item>
    /// <item><see cref="KitchenTargets.AuthoredRecipeIds"/>: <c>Id</c> of the recipes with <c>Origin</c> = User,
    /// <c>AuthorId</c> = the user and <c>DeletedAt</c> null, whatever their visibility.</item>
    /// <item><see cref="KitchenTargets.SavedMenuIds"/>: <c>MenuId</c> of the user's <b>visible</b> <c>SavedMenus</c>
    /// rows.</item>
    /// <item><see cref="KitchenTargets.KitchenMenuIds"/>: <c>Id</c> of the user's <b>visible</b> <c>KitchenMenus</c>.</item>
    /// </list>
    /// </summary>
    Task<KitchenTargets> ReadAsync(Guid userId, CancellationToken cancellationToken);
}

/// <summary>The ids a user's kitchen entries may point at (see <see cref="IKitchenTargetReader.ReadAsync"/>).</summary>
/// <param name="SavedRecipeIds">Visible saved recipes.</param>
/// <param name="AuthoredRecipeIds">The user's own, not deleted, recipes.</param>
/// <param name="SavedMenuIds">Visible saved menus.</param>
/// <param name="KitchenMenuIds">Visible custom menus.</param>
public sealed record KitchenTargets(
    IReadOnlySet<Guid> SavedRecipeIds,
    IReadOnlySet<Guid> AuthoredRecipeIds,
    IReadOnlySet<Guid> SavedMenuIds,
    IReadOnlySet<Guid> KitchenMenuIds)
{
    /// <summary>True when the recipe is saved by or authored by the user.</summary>
    public bool OwnsRecipe(Guid recipeId) => SavedRecipeIds.Contains(recipeId) || AuthoredRecipeIds.Contains(recipeId);

    /// <summary>True when the user may point an entry of <paramref name="kind"/> at <paramref name="targetId"/>.</summary>
    public bool Owns(KitchenItemKind kind, Guid targetId) => kind switch
    {
        KitchenItemKind.Recipe => OwnsRecipe(targetId),
        KitchenItemKind.SavedMenu => SavedMenuIds.Contains(targetId),
        KitchenItemKind.KitchenMenu => KitchenMenuIds.Contains(targetId),
        _ => false,
    };
}

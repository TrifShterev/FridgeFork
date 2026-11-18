using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Abstractions.ShoppingList;

/// <summary>
/// A user's shopping list: one combined list per user, one item per product (<c>ShoppingListItem</c> rows keyed by
/// (<c>UserId</c>, <c>ProductId</c>)), each with the recipe ingredient lines it was added for
/// (<c>ShoppingListItemSource</c> rows keyed by (<c>UserId</c>, <c>ProductId</c>, <c>RecipeId</c>, <c>Position</c>),
/// holding the line's <see cref="Quantity"/> as copied when it was added). Implemented by domain-data in
/// <c>Infrastructure/Persistence/Stores</c>, registered <b>scoped</b> by <c>AddPersistence()</c>.
/// <para>
/// Every method takes the owner's <c>userId</c>, which handlers take from the access token (<c>ICurrentUser</c>), never
/// from the URL or body: an implementation must scope <b>every</b> statement (read, insert, update, delete) to that
/// user, so a product id only ever names an item on the caller's own list. Each write commits on its own (its own
/// unit of work). <c>AddedAt</c> and <c>UpdatedAt</c> are set from the injected <see cref="TimeProvider"/> (UTC), one
/// "now" per call.
/// </para>
/// <para>
/// The callers have already checked the recipes and products against the <c>CatalogueIndex</c>; a foreign-key
/// violation that still happens (SQL error 547: a product or recipe deleted meanwhile) is thrown as
/// <see cref="Persistence.EntityNotFoundException"/>, never as an EF Core or SqlClient exception, and nothing is
/// written.
/// </para>
/// </summary>
public interface IShoppingListStore
{
    /// <summary>
    /// Every item on the user's list with all its source lines and its fridge snapshot
    /// (<see cref="ShoppingListItemRecord.FridgeQuantity"/>): items ordered by <c>AddedAt</c> ascending, then
    /// <c>ProductId</c>; each item's lines ordered by <c>RecipeId</c>, then <c>Position</c>. Lines of recipes that were
    /// hidden or soft-deleted since are included (the caller decides what to show). Read-only, no tracking. Empty when
    /// the user has no list.
    /// </summary>
    /// <param name="userId">The owner.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyList<ShoppingListItemRecord>> ListAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Adds products to the user's list, merging with the items already there, atomically per user.
    /// <para>
    /// The caller guarantees that the <see cref="ShoppingListAddition.ProductId"/>s are distinct and that each addition's
    /// lines are distinct by (<c>RecipeId</c>, <c>Position</c>). Let <c>E</c> be the number of items the user has and
    /// <c>N</c> the number of additions whose product is not on the list yet:
    /// </para>
    /// <list type="bullet">
    /// <item><b>Cap:</b> when <c>N</c> &gt; 0 and <c>E + N</c> &gt; <paramref name="limit"/>, returns
    /// <see cref="AddShoppingListOutcome.LimitReached"/> = true (all other counts 0, <c>TotalCount</c> = <c>E</c>) and
    /// writes <b>nothing</b>, not even the merges of the other additions. An add that only touches existing items
    /// (<c>N</c> = 0) never hits the cap.</item>
    /// <item><b>New item</b> (product not on the list): inserts the item with <c>IsManual</c> from the addition,
    /// <c>IsChecked</c> = false, <c>AddedAt</c> = <c>UpdatedAt</c> = now, plus every line of the addition. Counts as
    /// <c>Added</c>.</item>
    /// <item><b>Existing item:</b> the addition's lines whose <c>RecipeId</c> the item has <b>no</b> source line for yet
    /// are inserted (lines of a recipe it already has are ignored: amounts are copied once, never refreshed). When the
    /// addition is manual and the item is not, <c>IsManual</c> becomes true (it never goes back to false). If either
    /// happened, the item also gets <c>IsChecked</c> = false and <c>UpdatedAt</c> = now (there is something new to buy)
    /// and counts as <c>Updated</c>; otherwise nothing changes (<c>AddedAt</c> and <c>IsChecked</c> stay) and it
    /// counts as <c>Unchanged</c>.</item>
    /// <item><b>Fridge snapshot</b> (<see cref="ShoppingListAddition.FridgeQuantity"/>): a new item stores it; an
    /// existing item with none stores it only when this addition inserted at least one line for it; an existing
    /// snapshot is never overwritten or cleared. Storing it does not change the counts above.</item>
    /// </list>
    /// <para>
    /// Without the cap, <c>Added + Updated + Unchanged</c> equals the number of additions. The count, the merge and the
    /// inserts run in one transaction that first locks the user's rows (e.g. <c>WITH (UPDLOCK, HOLDLOCK)</c> on the
    /// user's key range, so it also serializes a user who has no rows yet): two concurrent adds of the same user never
    /// go over <paramref name="limit"/> together and never fail with a primary-key violation (on items or on source
    /// lines). Run it through the execution strategy, so a transient retry repeats the whole unit.
    /// </para>
    /// <para>
    /// <b>Servings</b> (<c>ShoppingListRecipe</c> rows keyed by (<c>UserId</c>, <c>RecipeId</c>)), in the same
    /// transaction: for every recipe named by a line of the additions, an entry in <paramref name="servingsByRecipe"/>
    /// creates the row at that value or overwrites an existing one; without an entry a missing row is created at the
    /// recipe's base servings and an existing row keeps its value. Nothing is written when the cap is hit.
    /// </para>
    /// </summary>
    /// <param name="userId">The owner.</param>
    /// <param name="additions">The products to add, each with its source lines (empty for a manual add).</param>
    /// <param name="limit">The most items the list may hold (the configured <c>ShoppingList:MaxItems</c>, at least 0).</param>
    /// <param name="servingsByRecipe">The servings the user chose per recipe (1–50, validated by the caller), or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<AddShoppingListOutcome> AddAsync(
        Guid userId,
        IReadOnlyList<ShoppingListAddition> additions,
        int limit,
        IReadOnlyDictionary<Guid, int>? servingsByRecipe,
        CancellationToken cancellationToken);

    /// <summary>
    /// Sets the servings the user wants of a recipe on the list (and its <c>UpdatedAt</c> = now when the value changes).
    /// Returns true when the recipe is on the user's list (also when it already had that value), false when it is not
    /// (including a recipe that is only on another user's list); nothing changes then. The caller validates the range.
    /// </summary>
    Task<bool> SetServingsAsync(Guid userId, Guid recipeId, int servings, CancellationToken cancellationToken);

    /// <summary>
    /// The servings the user wants and the recipe's base servings, for every recipe on the user's list (one row per
    /// recipe, no order). Read-only, no tracking. Empty when the user has no list.
    /// </summary>
    Task<IReadOnlyList<(Guid RecipeId, int Servings, int BaseServings)>> ListRecipeServingsAsync(
        Guid userId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Sets <c>IsChecked</c> on the user's item for <paramref name="productId"/> (and <c>UpdatedAt</c> = now when the
    /// value changes). Returns true when the item is on the user's list (also when it already had that value), false
    /// when it is not (including a product that is only on another user's list); nothing changes then.
    /// </summary>
    Task<bool> SetCheckedAsync(Guid userId, Guid productId, bool isChecked, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the user's item for <paramref name="productId"/> with its source lines (and the servings rows of recipes
    /// no item is on the list for any more). Idempotent: returns false when it was not on the list.
    /// </summary>
    Task<bool> RemoveAsync(Guid userId, Guid productId, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the user's items for <paramref name="productIds"/> with their source lines; ids that are not on the
    /// user's list are ignored. Returns the number of items removed. One statement (or one transaction).
    /// </summary>
    Task<int> RemoveManyAsync(Guid userId, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken);

    /// <summary>Removes every item on the user's list with its source lines. Returns the number of items removed (0 when empty).</summary>
    Task<int> ClearAsync(Guid userId, CancellationToken cancellationToken);
}

/// <summary>One product to add (see <see cref="IShoppingListStore.AddAsync"/>).</summary>
/// <param name="ProductId">The product.</param>
/// <param name="IsManual">True when the user added the product by hand (no recipe); then <paramref name="Lines"/> is empty.</param>
/// <param name="Lines">The ingredient lines of the given recipes that use the product (one per recipe line).</param>
public sealed record ShoppingListAddition(Guid ProductId, bool IsManual, IReadOnlyList<ShoppingListSourceLine> Lines)
{
    /// <summary>
    /// The amount the caller had of the product in the fridge when "add missing" ran (a single amount with a unit,
    /// never a range, never "to taste" or unspecified), to be subtracted from the item's total when the list is read;
    /// null when the fridge is not subtracted. Stored as the item's <c>FridgeQuantity</c>:
    /// <list type="bullet">
    /// <item>a <b>new</b> item takes it as given (null stays null);</item>
    /// <item>an <b>existing</b> item whose <c>FridgeQuantity</c> is null takes it only when at least one of the
    /// addition's lines is inserted for it (a new recipe source);</item>
    /// <item>an existing <c>FridgeQuantity</c> is never overwritten or cleared by an add (the fridge is subtracted at
    /// most once per item); it goes away with the item.</item>
    /// </list>
    /// </summary>
    public Quantity? FridgeQuantity { get; init; }
}

/// <summary>A recipe ingredient line an item is on the list for (maps 1:1 onto a <c>ShoppingListItemSource</c> row).</summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="Position"><c>RecipeIngredient.Position</c> (a recipe may list the same product twice).</param>
/// <param name="Quantity">The line's quantity at the recipe's base servings, as it was when added.</param>
public sealed record ShoppingListSourceLine(Guid RecipeId, int Position, Quantity Quantity);

/// <summary>An item on a user's shopping list.</summary>
/// <param name="ProductId">The product.</param>
/// <param name="IsManual">Added by hand at least once.</param>
/// <param name="IsChecked">Ticked off as bought.</param>
/// <param name="AddedAt">When it was first added (UTC).</param>
/// <param name="Lines">Its source lines (empty for an item that was only added by hand, or whose recipes were hard-deleted).</param>
public sealed record ShoppingListItemRecord(
    Guid ProductId,
    bool IsManual,
    bool IsChecked,
    DateTime AddedAt,
    IReadOnlyList<ShoppingListSourceLine> Lines)
{
    /// <summary>
    /// The item's <c>FridgeQuantity</c>: the fridge amount snapshot subtracted from its total (see
    /// <see cref="ShoppingListAddition.FridgeQuantity"/>), or null when none was subtracted.
    /// </summary>
    public Quantity? FridgeQuantity { get; init; }
}

/// <summary>The outcome of <see cref="IShoppingListStore.AddAsync"/>.</summary>
/// <param name="LimitReached">True when the add would have gone over the cap; nothing was written.</param>
/// <param name="Added">New items inserted.</param>
/// <param name="Updated">Existing items that gained a recipe source or the manual flag (and were un-checked).</param>
/// <param name="Unchanged">Existing items the add did not change.</param>
/// <param name="TotalCount">The number of items on the user's list after the call (before it, when <paramref name="LimitReached"/>).</param>
public sealed record AddShoppingListOutcome(bool LimitReached, int Added, int Updated, int Unchanged, int TotalCount);

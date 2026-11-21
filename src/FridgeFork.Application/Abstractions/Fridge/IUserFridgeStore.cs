using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Abstractions.Fridge;

/// <summary>
/// The items of a signed-in user's <b>active fridge</b>: one row per product (<see cref="UserFridgeItem"/>, keyed by
/// (<c>FridgeId</c>, <c>ProductId</c>)). Guests keep their fridge in the browser. Implemented by domain-data in
/// <c>Infrastructure/Persistence/Stores</c>, registered <b>scoped</b> by <c>AddPersistence()</c>.
/// <para>
/// <b>Every operation targets the user's ACTIVE fridge</b>, resolved by the store itself on each call: the user's
/// <b>visible</b> fridge flagged <c>IsActive</c>, else the main fridge, which is created lazily (under the per-user
/// lock) on the first write when the user has none yet; a read for a user without fridges returns empty and writes
/// nothing. A write resolves the active fridge <b>inside</b> its transaction, after taking the per-user lock (the
/// <c>UPDLOCK, HOLDLOCK</c> on the user's <c>AspNetUsers</c> row that <see cref="IFridgeStore"/> also takes), so a
/// concurrent switch, delete or plan-downgrade hide never lets a write land in a fridge that is no longer active or
/// visible. Callers never pass a fridge id: every current consumer (the <c>/me/fridge</c> handlers, the shopping
/// list's missing mode and preview, the meal plan, the scan flags and confirm, the guest merge at sign-in) follows the
/// active fridge without change. The fridges themselves are managed through <see cref="IFridgeStore"/>.
/// </para>
/// <para>
/// Every method takes the owner's <c>userId</c>, which handlers take from the access token (<c>ICurrentUser</c>), never
/// from the URL or body: an implementation must scope <b>every</b> statement (read, insert, update, delete) to that
/// user's active fridge, so a product id only ever names an item in the caller's own active fridge. Each write commits
/// on its own (its own unit of work). <c>AddedAt</c> and <c>UpdatedAt</c> are set from the injected
/// <see cref="TimeProvider"/> (UTC), one "now" per call.
/// </para>
/// <para>
/// The callers have already checked the products against the <c>CatalogueIndex</c>; a foreign-key violation that still
/// happens (SQL error 547: a product deleted meanwhile) is thrown as <see cref="Persistence.EntityNotFoundException"/>,
/// never as an EF Core or SqlClient exception, and nothing is written.
/// </para>
/// <para>
/// <b>Nothing but an explicit user action removes or lowers an item:</b> <see cref="AddAsync"/> never deletes a row and
/// never decrements or clears a quantity or expiry (a scan or a guest merge only ever adds or fills in). Only
/// <see cref="UpdateAsync"/>, <see cref="RemoveAsync"/> and <see cref="ClearAsync"/>, each called for a user's own
/// request, change or remove what is there.
/// </para>
/// </summary>
public interface IUserFridgeStore
{
    /// <summary>
    /// Every item in the user's active fridge, ordered by <c>AddedAt</c> ascending, then <c>ProductId</c>. Read-only, no
    /// tracking. Empty when the user has none.
    /// </summary>
    /// <param name="userId">The owner.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyList<FridgeItemRecord>> ListAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Adds products to the user's active fridge, merging with the items already there, atomically per user.
    /// <para>
    /// The caller guarantees that the <see cref="FridgeAddition.ProductId"/>s are distinct. Let <c>E</c> be the number
    /// of items in the active fridge (the cap applies to each fridge on its own) and <c>N</c> the number of additions whose product is not in the fridge yet:
    /// </para>
    /// <list type="bullet">
    /// <item><b>Cap:</b> when <c>N</c> &gt; 0 and <c>E + N</c> &gt; <paramref name="limit"/>, returns
    /// <see cref="AddFridgeOutcome.LimitReached"/> = true (all other counts 0, <c>TotalCount</c> = <c>E</c>) and writes
    /// <b>nothing</b>, not even the merges of the other additions. An add that only touches existing items
    /// (<c>N</c> = 0) never hits the cap.</item>
    /// <item><b>New item</b> (product not in the fridge): inserts it with <c>Quantity</c> = the addition's quantity or
    /// <see cref="Quantity.Unspecified"/> when it has none, <c>ExpiresOn</c> = the addition's (or null), <c>Source</c> =
    /// the addition's, <c>AddedAt</c> = <c>UpdatedAt</c> = now. Counts as <c>Added</c>. Same in both modes.</item>
    /// <item><b>Existing item, <see cref="FridgeMergeMode.Replace"/></b>: a <b>provided</b> (non-null)
    /// <see cref="FridgeAddition.Quantity"/> replaces the stored quantity and a provided
    /// <see cref="FridgeAddition.ExpiresOn"/> replaces the stored expiry; a null value leaves the stored value as it is
    /// (never clears it). If a stored value actually changed (value equality), <c>UpdatedAt</c> = now and it counts as
    /// <c>Updated</c>; otherwise nothing is written and it counts as <c>Unchanged</c>.</item>
    /// <item><b>Existing item, <see cref="FridgeMergeMode.KeepExisting"/></b> (the guest merge at sign-in): left
    /// completely untouched; counts as <c>Unchanged</c>.</item>
    /// <item>The <c>Source</c> and <c>AddedAt</c> of an existing item never change.</item>
    /// </list>
    /// <para>
    /// Without the cap, <c>Added + Updated + Unchanged</c> equals the number of additions. The active-fridge resolution
    /// (creating the main fridge when the user has none), the count, the merge and the inserts run in one transaction
    /// that first takes the per-user lock (so it also serializes a user who has no rows yet): two concurrent adds of
    /// the same user never
    /// go over <paramref name="limit"/> together and never fail with a primary-key violation. Run it through the
    /// execution strategy, so a transient retry repeats the whole unit. An empty <paramref name="additions"/> writes
    /// nothing and returns zero counts with the current <c>TotalCount</c>.
    /// </para>
    /// </summary>
    /// <param name="userId">The owner.</param>
    /// <param name="additions">The products to add (distinct product ids).</param>
    /// <param name="limit">The most items the fridge may hold (the configured <c>Fridge:MaxItems</c>, at least 0).</param>
    /// <param name="mode">How an addition merges into an item that is already there.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<AddFridgeOutcome> AddAsync(
        Guid userId,
        IReadOnlyList<FridgeAddition> additions,
        int limit,
        FridgeMergeMode mode,
        CancellationToken cancellationToken);

    /// <summary>
    /// Changes the quantity and/or expiry of the user's item for <paramref name="productId"/> in the active fridge as
    /// described by <paramref name="patch"/>. <c>UpdatedAt</c> = now when a value actually changes; <c>Source</c> and
    /// <c>AddedAt</c> never change. Returns true when the item is in the active fridge (also when nothing changed),
    /// false when it is not (including a product that is only in another of the user's fridges or in another user's
    /// fridge); nothing is written then.
    /// </summary>
    Task<bool> UpdateAsync(Guid userId, Guid productId, FridgeItemPatch patch, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the user's item for <paramref name="productId"/> from the active fridge (never from another fridge).
    /// Idempotent: returns false when it was not there.
    /// </summary>
    Task<bool> RemoveAsync(Guid userId, Guid productId, CancellationToken cancellationToken);

    /// <summary>
    /// Removes every item in the user's active fridge (the other fridges keep theirs). Returns the number removed (0
    /// when empty).
    /// </summary>
    Task<int> ClearAsync(Guid userId, CancellationToken cancellationToken);
}

/// <summary>How <see cref="IUserFridgeStore.AddAsync"/> treats an addition whose product is already in the fridge.</summary>
public enum FridgeMergeMode
{
    /// <summary>A provided quantity or expiry replaces the stored one; absent (null) values keep the stored ones.</summary>
    Replace = 0,

    /// <summary>The existing item is left untouched (the guest fridge merged in at sign-in).</summary>
    KeepExisting = 1,
}

/// <summary>One product to add (see <see cref="IUserFridgeStore.AddAsync"/>).</summary>
/// <param name="ProductId">The product (an active catalogue product, checked by the caller).</param>
/// <param name="Quantity">The quantity, or null when none was given.</param>
/// <param name="ExpiresOn">The best-before date, or null when none was given.</param>
/// <param name="Source">How the product reaches the fridge (stored on a new item only).</param>
public sealed record FridgeAddition(Guid ProductId, Quantity? Quantity, DateOnly? ExpiresOn, FridgeItemSource Source);

/// <summary>
/// A change to one fridge item (see <see cref="IUserFridgeStore.UpdateAsync"/>). Quantity and expiry are independent.
/// </summary>
/// <param name="Quantity">
/// Null: keep the stored quantity. A value: store it (<see cref="Domain.Common.Quantity.Unspecified"/> clears the
/// amount; the column is required, so "no quantity" is stored as Unspecified).
/// </param>
/// <param name="SetExpiresOn">False: keep the stored expiry (<paramref name="ExpiresOn"/> is ignored). True: store <paramref name="ExpiresOn"/>.</param>
/// <param name="ExpiresOn">The new expiry when <paramref name="SetExpiresOn"/> is true; null clears it.</param>
public sealed record FridgeItemPatch(Quantity? Quantity, bool SetExpiresOn, DateOnly? ExpiresOn);

/// <summary>An item in a user's fridge.</summary>
/// <param name="ProductId">The product.</param>
/// <param name="Quantity">The quantity (<see cref="Domain.Common.Quantity.Unspecified"/> when none was given).</param>
/// <param name="ExpiresOn">The best-before date, or null.</param>
/// <param name="Source">How the item first reached the fridge.</param>
/// <param name="AddedAt">When it was first added (UTC).</param>
/// <param name="UpdatedAt">When its quantity or expiry last changed (UTC; equal to <paramref name="AddedAt"/> until then).</param>
public sealed record FridgeItemRecord(
    Guid ProductId,
    Quantity Quantity,
    DateOnly? ExpiresOn,
    FridgeItemSource Source,
    DateTime AddedAt,
    DateTime UpdatedAt);

/// <summary>The outcome of <see cref="IUserFridgeStore.AddAsync"/>.</summary>
/// <param name="LimitReached">True when the add would have gone over the cap; nothing was written.</param>
/// <param name="Added">New items inserted.</param>
/// <param name="Updated">Existing items whose quantity or expiry changed (Replace mode only).</param>
/// <param name="Unchanged">Existing items the add did not change.</param>
/// <param name="TotalCount">The number of items in the fridge after the call (before it, when <paramref name="LimitReached"/>).</param>
public sealed record AddFridgeOutcome(bool LimitReached, int Added, int Updated, int Unchanged, int TotalCount);

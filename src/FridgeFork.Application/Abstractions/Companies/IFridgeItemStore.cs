using FridgeFork.Application.Abstractions.Fridge;

namespace FridgeFork.Application.Abstractions.Companies;

/// <summary>
/// The items of <b>one named fridge</b> of a user, for a company admin who views and edits a member's fridges
/// (<c>/api/v1/company/users/{userId}/fridges/{fridgeId}/items</c>). Unlike <see cref="IUserFridgeStore"/>, which always
/// follows the user's active fridge, every method here targets the fridge given by <c>fridgeId</c>. Implemented by
/// domain-data (<c>Infrastructure/Persistence/Stores/FridgeItemStore</c>), registered <b>scoped</b> by
/// <c>AddPersistence()</c>. Never EF types.
/// <para><b>Invariants</b> (every implementation must keep all of them):</para>
/// <list type="bullet">
/// <item><b>Fridge scope.</b> Every statement is scoped to <c>Fridge.Id == fridgeId &amp;&amp; Fridge.UserId == userId
/// &amp;&amp; Fridge.HiddenAt == null</c>. Another user's fridge, a hidden fridge (plan downgrade) and an unknown id
/// are indistinguishable (<see cref="FridgeItemWriteOutcome.FridgeNotFound"/>, or null) and nothing is written. The
/// main fridge is a valid target like any visible fridge. Membership of <c>userId</c> in the caller's organization is
/// checked by the handler before the call; <c>fridgeId</c> comes from the URL and is never trusted.</item>
/// <item><b>Never creates or changes fridges.</b> No method creates a fridge (not even the main one: the handler lists
/// the fridges through <see cref="IFridgeStore.ListAsync"/> first), and none changes <c>IsActive</c>,
/// <c>Name</c>, <c>HiddenAt</c> or any other fridge column: the user's active fridge stays what it was.</item>
/// <item><b>Same per-user lock.</b> Every write runs in one transaction that first takes the per-user lock (the
/// <c>UPDLOCK, HOLDLOCK</c> on the user's <c>AspNetUsers</c> row that <see cref="IFridgeStore"/> and
/// <see cref="IUserFridgeStore"/> take, always before any other lock), then checks the fridge scope <b>under</b> that
/// lock, through the execution strategy so a transient retry repeats the whole unit. A company admin and the user
/// editing the same fridge are serialized; the last write wins.</item>
/// <item><b>Same item semantics as <see cref="IUserFridgeStore"/></b> (cap, merge, patch, foreign-key handling: a
/// product deleted meanwhile throws <see cref="Persistence.EntityNotFoundException"/> and nothing is written).
/// <c>AddedAt</c> and <c>UpdatedAt</c> come from the injected <see cref="TimeProvider"/> (UTC), one "now" per call.</item>
/// </list>
/// Auditing (<c>company.fridge.*</c>) is the handler's job, after a write that changed something.
/// </summary>
public interface IFridgeItemStore
{
    /// <summary>
    /// Every item in the fridge, ordered by <c>AddedAt</c> ascending, then <c>ProductId</c>; empty for an empty fridge.
    /// Null when the fridge is not a visible fridge of <paramref name="userId"/> (404). Read-only, no tracking, no lock.
    /// </summary>
    /// <param name="userId">The fridge's owner (a member of the caller's organization).</param>
    /// <param name="fridgeId">The fridge (from the URL).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyList<FridgeItemRecord>?> ListAsync(Guid userId, Guid fridgeId, CancellationToken cancellationToken);

    /// <summary>
    /// Adds products to the fridge exactly like <see cref="IUserFridgeStore.AddAsync"/> in
    /// <see cref="FridgeMergeMode.Replace"/> mode (the cap counts the items of <b>this</b> fridge; over the cap →
    /// <see cref="AddFridgeOutcome.LimitReached"/> and nothing is written; a provided quantity or expiry replaces the
    /// stored one, a null one keeps it; <c>Source</c> and <c>AddedAt</c> of an existing item never change). Returns null
    /// when the fridge is not a visible fridge of <paramref name="userId"/> (checked under the lock); nothing is written
    /// then. An empty <paramref name="additions"/> on a valid fridge writes nothing and returns zero counts with the
    /// current <c>TotalCount</c>.
    /// </summary>
    /// <param name="userId">The fridge's owner.</param>
    /// <param name="fridgeId">The fridge (from the URL).</param>
    /// <param name="additions">The products to add (distinct product ids, checked against the catalogue by the caller).</param>
    /// <param name="limit">The most items the fridge may hold (the configured <c>Fridge:MaxItems</c>, at least 0).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<AddFridgeOutcome?> AddAsync(
        Guid userId,
        Guid fridgeId,
        IReadOnlyList<FridgeAddition> additions,
        int limit,
        CancellationToken cancellationToken);

    /// <summary>
    /// Changes the quantity and/or expiry of the item for <paramref name="productId"/> in the fridge, exactly like
    /// <see cref="IUserFridgeStore.UpdateAsync"/> (<c>UpdatedAt</c> = now only when a value actually changes).
    /// <see cref="FridgeItemWriteOutcome.FridgeNotFound"/> when the fridge is not a visible fridge of
    /// <paramref name="userId"/>; <see cref="FridgeItemWriteOutcome.ItemNotFound"/> when the product is not in this
    /// fridge (also when it is only in another fridge); otherwise <see cref="FridgeItemWriteOutcome.Done"/>, also when
    /// nothing changed.
    /// </summary>
    /// <param name="userId">The fridge's owner.</param>
    /// <param name="fridgeId">The fridge (from the URL).</param>
    /// <param name="productId">The product (from the URL).</param>
    /// <param name="patch">The change.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<FridgeItemWriteOutcome> UpdateAsync(
        Guid userId,
        Guid fridgeId,
        Guid productId,
        FridgeItemPatch patch,
        CancellationToken cancellationToken);

    /// <summary>
    /// Removes the item for <paramref name="productId"/> from this fridge only.
    /// <see cref="FridgeItemWriteOutcome.FridgeNotFound"/> when the fridge is not a visible fridge of
    /// <paramref name="userId"/>; <see cref="FridgeItemWriteOutcome.ItemNotFound"/> when the product was not in it
    /// (idempotent: the caller may still answer 204); otherwise <see cref="FridgeItemWriteOutcome.Done"/>.
    /// </summary>
    /// <param name="userId">The fridge's owner.</param>
    /// <param name="fridgeId">The fridge (from the URL).</param>
    /// <param name="productId">The product (from the URL).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<FridgeItemWriteOutcome> RemoveAsync(
        Guid userId,
        Guid fridgeId,
        Guid productId,
        CancellationToken cancellationToken);
}

/// <summary>How an item write of <see cref="IFridgeItemStore"/> ended. Nothing is written unless it is <see cref="Done"/>.</summary>
public enum FridgeItemWriteOutcome
{
    /// <summary>The write happened (or there was nothing to change).</summary>
    Done = 0,

    /// <summary>The fridge is not a visible fridge of the user (another user's, hidden or unknown). Maps to 404.</summary>
    FridgeNotFound = 1,

    /// <summary>The product is not in this fridge. Maps to 404 for an update; a remove may answer 204.</summary>
    ItemNotFound = 2,
}

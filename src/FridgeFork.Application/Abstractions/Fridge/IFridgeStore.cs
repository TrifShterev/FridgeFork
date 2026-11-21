namespace FridgeFork.Application.Abstractions.Fridge;

/// <summary>
/// A signed-in user's fridges: the <b>main</b> fridge plus the named <b>extra</b> fridges of a paid plan, and which of
/// them is <b>active</b>. The items of the active fridge are read and written through <see cref="IUserFridgeStore"/>;
/// this port manages the fridges themselves. Implemented by domain-data in <c>Infrastructure/Persistence/Stores</c>,
/// registered <b>scoped</b> by <c>AddPersistence()</c>.
/// <para><b>Invariants</b> (every implementation must keep all of them):</para>
/// <list type="bullet">
/// <item><b>User-scoped.</b> Every method takes the owner's <c>userId</c>, which handlers take from the access token
/// (<c>ICurrentUser</c>), never from the URL or body. Every statement is scoped to that user: a <c>fridgeId</c> that is
/// another user's, a <b>hidden</b> fridge (hidden by a plan downgrade, <c>HiddenAt</c> set) or an unknown id all give
/// <see cref="FridgeWriteOutcome.NotFound"/>, indistinguishably, and nothing is written.</item>
/// <item><b>One main fridge.</b> Each user has exactly one main fridge (<c>IsMain</c>, <c>Name</c> null; the app shows
/// it as "My fridge"). It is created lazily, under the per-user lock, by the first call that needs it
/// (<see cref="ListAsync"/>, every write here, and every write of <see cref="IUserFridgeStore"/>). It is never hidden,
/// does not count toward the limit, and can't be renamed or deleted
/// (<see cref="FridgeWriteOutcome.MainFridge"/>).</item>
/// <item><b>One active fridge.</b> The active fridge is the <b>visible</b> fridge flagged <c>IsActive</c>, or else
/// the main fridge. At most one fridge per user is flagged active.</item>
/// <item><b>Per-user lock.</b> Every write runs in one transaction that first takes the per-user lock (the
/// <c>UPDLOCK, HOLDLOCK</c> on the user's <c>AspNetUsers</c> row, the same lock <see cref="IUserFridgeStore"/> and the
/// scan confirm take, always before any other lock), through the execution strategy so a transient retry repeats the
/// whole unit. The limit check and the name-uniqueness check run <b>under</b> that lock: two concurrent creates never
/// go over the limit together and never create two fridges with the same name.</item>
/// <item><b>Names.</b> The caller passes a trimmed, validated name (1–40 characters of one-line plain text). Names are
/// compared case-insensitively (the database collation) against the user's <b>visible</b> extra fridges only; a
/// hidden fridge never blocks a name (after an upgrade restores it, two fridges may share a name, which is allowed).
/// Renaming a fridge to its own name (also in another case) is not a clash.</item>
/// <item><b>Time.</b> <c>CreatedAt</c> and <c>UpdatedAt</c> are set from the injected <see cref="TimeProvider"/> (UTC),
/// one "now" per call.</item>
/// </list>
/// </summary>
public interface IFridgeStore
{
    /// <summary>
    /// The user's visible fridges, creating the main fridge first when the user has none (under the per-user lock).
    /// Ordered: the main fridge first, then extra fridges by <c>CreatedAt</c> ascending, then <c>Id</c>. Exactly one
    /// record has <see cref="FridgeRecord.IsActive"/> = true (the resolved active fridge, see the invariants), and
    /// <see cref="FridgeRecord.ItemCount"/> is the number of items in each fridge. Hidden fridges are not listed; they
    /// are only counted in <see cref="FridgeOverview.HiddenCount"/>.
    /// </summary>
    /// <param name="userId">The owner.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<FridgeOverview> ListAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Saves a copy of the user's <b>active</b> fridge as a new extra fridge named <paramref name="name"/>, with the id
    /// <paramref name="newId"/> (chosen by the caller, so it can answer 201 with a Location). Every item is copied with
    /// its <c>ProductId</c>, <c>Quantity</c>, <c>ExpiresOn</c>, <c>Source</c> and <c>AddedAt</c> unchanged
    /// (<c>UpdatedAt</c> = now); an empty active fridge gives an empty new fridge. The new fridge is <b>not</b>
    /// activated: the active fridge stays the same.
    /// <para>In order, under the per-user lock:</para>
    /// <list type="number">
    /// <item><see cref="FridgeWriteOutcome.LimitReached"/> when <paramref name="limit"/> is not null and the user's
    /// <b>visible extra</b> fridges (the main fridge and hidden fridges are not counted) are already
    /// ≥ <paramref name="limit"/> (so a limit of 0 always gives LimitReached);</item>
    /// <item><see cref="FridgeWriteOutcome.NameTaken"/> when a visible extra fridge already has the name;</item>
    /// <item>otherwise <see cref="FridgeWriteOutcome.Done"/>, and the fridge and its items are written in one
    /// transaction.</item>
    /// </list>
    /// Nothing is written unless the outcome is Done.
    /// </summary>
    /// <param name="userId">The owner.</param>
    /// <param name="newId">The new fridge's id (a fresh <see cref="Guid"/> from the caller).</param>
    /// <param name="name">The new fridge's name (trimmed and validated by the caller).</param>
    /// <param name="limit">The most visible extra fridges the user may have (the plan's <c>ExtraFridges</c>); null for no limit.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<FridgeWriteOutcome> CreateCopyAsync(Guid userId, Guid newId, string name, int? limit, CancellationToken cancellationToken);

    /// <summary>
    /// Renames one of the user's visible extra fridges. <see cref="FridgeWriteOutcome.NotFound"/> for another user's,
    /// a hidden or an unknown fridge; <see cref="FridgeWriteOutcome.MainFridge"/> for the main fridge;
    /// <see cref="FridgeWriteOutcome.NameTaken"/> when <b>another</b> visible extra fridge has the name; otherwise
    /// <see cref="FridgeWriteOutcome.Done"/> (also when the name did not change; <c>UpdatedAt</c> = now only when it did).
    /// </summary>
    /// <param name="userId">The owner.</param>
    /// <param name="fridgeId">The fridge (from the URL: never trusted, always checked against <paramref name="userId"/>).</param>
    /// <param name="name">The new name (trimmed and validated by the caller).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<FridgeWriteOutcome> RenameAsync(Guid userId, Guid fridgeId, string name, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes one of the user's visible extra fridges and all its items. When it was the active fridge, the main
    /// fridge becomes active in the same transaction. <see cref="FridgeWriteOutcome.NotFound"/> for another user's, a
    /// hidden or an unknown fridge; <see cref="FridgeWriteOutcome.MainFridge"/> for the main fridge; otherwise
    /// <see cref="FridgeWriteOutcome.Done"/>.
    /// </summary>
    /// <param name="userId">The owner.</param>
    /// <param name="fridgeId">The fridge (from the URL: never trusted, always checked against <paramref name="userId"/>).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<FridgeWriteOutcome> DeleteAsync(Guid userId, Guid fridgeId, CancellationToken cancellationToken);

    /// <summary>
    /// Makes one of the user's <b>visible</b> fridges (the main one included) the active fridge: it gets
    /// <c>IsActive</c> and every other fridge of the user loses it, in one transaction. Idempotent: activating the
    /// fridge that is already active is <see cref="FridgeWriteOutcome.Done"/>. <see cref="FridgeWriteOutcome.NotFound"/>
    /// for another user's, a hidden or an unknown fridge. Never returns MainFridge, LimitReached or NameTaken.
    /// </summary>
    /// <param name="userId">The owner.</param>
    /// <param name="fridgeId">The fridge (from the body: never trusted, always checked against <paramref name="userId"/>).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<FridgeWriteOutcome> ActivateAsync(Guid userId, Guid fridgeId, CancellationToken cancellationToken);
}

/// <summary>How a write of <see cref="IFridgeStore"/> ended. Nothing is written unless it is <see cref="Done"/>.</summary>
public enum FridgeWriteOutcome
{
    /// <summary>The write happened (or there was nothing to change).</summary>
    Done = 0,

    /// <summary>No visible fridge of the user has that id (another user's, hidden or unknown). Maps to 404.</summary>
    NotFound = 1,

    /// <summary>The user already has as many visible extra fridges as the plan allows. Maps to 409 <c>saved-limit-reached</c> (kind <c>fridge</c>).</summary>
    LimitReached = 2,

    /// <summary>Another visible extra fridge of the user has the name (case-insensitive). Maps to 409 <c>fridge-name-taken</c>.</summary>
    NameTaken = 3,

    /// <summary>The main fridge can't be renamed or deleted. Maps to 409 <c>main-fridge</c>.</summary>
    MainFridge = 4,
}

/// <summary>The user's visible fridges (see <see cref="IFridgeStore.ListAsync"/>).</summary>
/// <param name="Fridges">The visible fridges: the main one first, then extra fridges oldest first. Never empty.</param>
/// <param name="HiddenCount">Extra fridges hidden by a plan downgrade (kept, restored on an upgrade, not listed).</param>
public sealed record FridgeOverview(IReadOnlyList<FridgeRecord> Fridges, int HiddenCount);

/// <summary>One visible fridge.</summary>
/// <param name="Id">The fridge id.</param>
/// <param name="Name">The name of an extra fridge; null for the main fridge (shown as "My fridge").</param>
/// <param name="IsMain">True for the main fridge.</param>
/// <param name="IsActive">True for the resolved active fridge (exactly one per list).</param>
/// <param name="ItemCount">The number of items in the fridge.</param>
/// <param name="CreatedAt">When it was created (UTC).</param>
public sealed record FridgeRecord(Guid Id, string? Name, bool IsMain, bool IsActive, int ItemCount, DateTime CreatedAt);

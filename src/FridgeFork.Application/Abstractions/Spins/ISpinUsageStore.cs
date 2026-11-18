namespace FridgeFork.Application.Abstractions.Spins;

/// <summary>
/// The spin ledger (<c>SpinUses</c> rows): one row per charged "Spin the fork!" of a signed-in user, so the recipe and
/// menu spin limits of each plan (<c>PlanLimitsOptions</c>) can be enforced over a rolling 24-hour window. Implemented by
/// domain-data in <c>Infrastructure/Persistence/Stores</c>, registered <b>scoped</b> by <c>AddPersistence()</c>.
/// <para>
/// <b>Ownership.</b> Every per-user method takes the owner's <c>userId</c>, which handlers take from the access token
/// (<c>ICurrentUser</c>), never from the URL or body; every statement is scoped to it. <see cref="PurgeOlderThanAsync"/> is
/// the only whole-table method.
/// </para>
/// <para>
/// <b>Times</b> are UTC <see cref="DateTime"/>s supplied by the caller (the handler computes "now" and the window once),
/// never read from a clock inside the store.
/// </para>
/// <para>
/// <b>What is charged.</b> Round 0 (the first set of fridge results) is never charged and never reaches the store. A spin
/// is identified by (<c>UserId</c>, <see cref="SpinKind"/>, query key, round): the same fridge search and round inside the
/// window is charged once, so rewind, reload and a language switch cost nothing extra.
/// </para>
/// </summary>
public interface ISpinUsageStore
{
    /// <summary>
    /// Charges one spin of <paramref name="kind"/>, atomically per user and kind, or refuses it. Runs in one transaction
    /// that first locks the user's rows of that kind (<c>WITH (UPDLOCK, HOLDLOCK)</c> on the <c>(UserId, Kind, At)</c> key
    /// range, the pattern of <c>SavedItemsStore</c>, so it also serializes a user with no rows yet): two parallel requests
    /// of one user can never both pass a limit of N when N − 1 are used. Let <c>windowStart</c> =
    /// <paramref name="nowUtc"/> − <paramref name="window"/>.
    /// <list type="number">
    /// <item><b>Already charged.</b> When the user has a row of this kind with the same <paramref name="queryKey"/> and
    /// <paramref name="round"/> and <c>At</c> &gt;= <c>windowStart</c>: write nothing and return
    /// <see cref="SpinReserveOutcome.AlreadyCharged"/>. The limit is not checked, so a user at the limit can repeat a spin
    /// they already paid for.</item>
    /// <item><b>Quota.</b> Let <c>used</c> be the user's rows of this kind with <c>At</c> &gt;= <c>windowStart</c>. When
    /// <paramref name="limit"/> is not null and <c>used</c> &gt;= <paramref name="limit"/>: write nothing and return
    /// <see cref="SpinReserveOutcome.QuotaExceeded"/>.</item>
    /// <item><b>Charge.</b> Insert a row (<c>UserId</c>, <c>Kind</c>, <c>QueryKey</c>, <c>Round</c>, <c>At</c> =
    /// <paramref name="nowUtc"/>) and return <see cref="SpinReserveOutcome.Charged"/>. A null
    /// <paramref name="limit"/> (no cap) still records the row.</item>
    /// </list>
    /// In every case <see cref="SpinReservation.Used"/> is the number of the user's rows of this kind in the window
    /// <b>after</b> the call, and <see cref="SpinReservation.OldestInWindow"/> the smallest <c>At</c> among them (null when
    /// there are none), so the caller can compute <c>resetsAt</c> = oldest + window.
    /// </summary>
    /// <param name="userId">The owner (from the access token).</param>
    /// <param name="kind">Recipe or menu spin.</param>
    /// <param name="queryKey">SHA-256 of the normalised fridge search (products with quantities, time filter, diets), exactly 32 bytes; otherwise <see cref="ArgumentException"/>.</param>
    /// <param name="round">The spin round, 1–255 (round 0 is never charged); otherwise <see cref="ArgumentOutOfRangeException"/>.</param>
    /// <param name="limit">Spins of this kind allowed per window, or null for no limit (Premium and above).</param>
    /// <param name="nowUtc">The request's "now": the new row's <c>At</c>.</param>
    /// <param name="window">The rolling window (24 hours).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<SpinReservation> ReserveAsync(
        Guid userId,
        SpinKind kind,
        byte[] queryKey,
        int round,
        int? limit,
        DateTime nowUtc,
        TimeSpan window,
        CancellationToken cancellationToken);

    /// <summary>
    /// The user's spin usage since <paramref name="sinceUtc"/> (now − 24 h), per kind: the number of rows with <c>At</c>
    /// &gt;= <paramref name="sinceUtc"/> and the smallest such <c>At</c> (null when none). Counts exactly as step 2 of
    /// <see cref="ReserveAsync"/>. Read-only, no lock.
    /// </summary>
    /// <param name="userId">The owner (from the access token).</param>
    /// <param name="sinceUtc">Start of the window.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<SpinUsage> GetUsageAsync(Guid userId, DateTime sinceUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes every spin row (of all users) with <c>At</c> before <paramref name="cutoffUtc"/>, in batches (e.g. 5,000 rows
    /// per statement) so the log and locks stay small. Called by the existing scan purge job. Returns the number of rows
    /// deleted.
    /// </summary>
    /// <param name="cutoffUtc">Rows older than this go (at most now − 24 h; the job uses a few days of slack).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<int> PurgeOlderThanAsync(DateTime cutoffUtc, CancellationToken cancellationToken);
}

/// <summary>
/// Which "Spin the fork!" a spin row belongs to. Stored as the lower-case name (<c>varchar(8)</c>: <c>recipe</c>,
/// <c>menu</c>), never as the number.
/// </summary>
public enum SpinKind
{
    /// <summary>A recipe spin (<c>recipeRound</c> &gt; 0).</summary>
    Recipe = 0,

    /// <summary>A menu spin (<c>menuRound</c> &gt; 0).</summary>
    Menu = 1,
}

/// <summary>What <see cref="ISpinUsageStore.ReserveAsync"/> did.</summary>
public enum SpinReserveOutcome
{
    /// <summary>A new spin row was inserted.</summary>
    Charged = 0,

    /// <summary>The same search and round was already charged inside the window; nothing was written.</summary>
    AlreadyCharged = 1,

    /// <summary>The limit is used up; nothing was written.</summary>
    QuotaExceeded = 2,
}

/// <summary>The outcome of <see cref="ISpinUsageStore.ReserveAsync"/>.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="Used">The user's spins of this kind in the window after the call.</param>
/// <param name="OldestInWindow">The oldest of those spins (UTC), or null when there are none.</param>
public sealed record SpinReservation(SpinReserveOutcome Outcome, int Used, DateTime? OldestInWindow);

/// <summary>A user's usage of one spin kind in the window.</summary>
/// <param name="Used">Spins in the window.</param>
/// <param name="OldestInWindow">The oldest of them (UTC), or null when <paramref name="Used"/> is 0.</param>
public sealed record SpinKindUsage(int Used, DateTime? OldestInWindow)
{
    /// <summary>No spins in the window.</summary>
    public static SpinKindUsage None { get; } = new(0, null);
}

/// <summary>A user's spin usage (see <see cref="ISpinUsageStore.GetUsageAsync"/>).</summary>
/// <param name="Recipes">Recipe spins.</param>
/// <param name="Menus">Menu spins.</param>
public sealed record SpinUsage(SpinKindUsage Recipes, SpinKindUsage Menus)
{
    /// <summary>The usage of <paramref name="kind"/>.</summary>
    public SpinKindUsage For(SpinKind kind) => kind == SpinKind.Menu ? Menus : Recipes;
}

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Spins;
using FridgeFork.Application.Common;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Spins;

/// <summary>Problem codes of the spin limits.</summary>
public static class SpinProblemCodes
{
    /// <summary>The plan's recipe or menu spins of the rolling 24-hour window are used up (429).</summary>
    public const string SpinQuotaExceeded = "spin-quota-exceeded";
}

/// <summary>The spin rules shared by the suggestions handler and the quota endpoint.</summary>
public static class SpinRules
{
    /// <summary>The rolling window the spin limits count over.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    /// <summary>How long spin rows are kept before the daily purge removes them (the window plus slack).</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(3);

    /// <summary>The wire name of a section: <c>recipe</c> or <c>menu</c>.</summary>
    public static string WireName(SpinKind kind) => kind == SpinKind.Menu ? "menu" : "recipe";

    /// <summary>The spin limit of <paramref name="level"/> for <paramref name="kind"/> (null = unlimited).</summary>
    public static int? LimitFor(RoleLevel level, SpinKind kind, PlanLimitsOptions limits) => LimitFor(EffectivePlan.Of(level), kind, limits);

    /// <summary>The spin limit of an account's effective plan for <paramref name="kind"/> (null = unlimited; Business: unlimited).</summary>
    public static int? LimitFor(EffectivePlan plan, SpinKind kind, PlanLimitsOptions limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var tier = limits.For(plan);
        return kind == SpinKind.Menu ? tier.MenuSpins : tier.RecipeSpins;
    }

    /// <summary>
    /// When the oldest counted spin leaves the window: <paramref name="oldestInWindow"/> + 24 h, or
    /// <paramref name="nowUtc"/> + 24 h when nothing is counted (a limit of 0).
    /// </summary>
    public static DateTime ResetsAt(DateTime? oldestInWindow, DateTime nowUtc) => (oldestInWindow ?? nowUtc) + Window;

    /// <summary>
    /// The spin ledger key of a fridge search: SHA-256 (32 bytes) of a canonical text of the products with their
    /// quantities (sorted), the time filter and the diets (sorted, distinct). The language and the rounds are left out,
    /// so the same search in another language, a rewind or a reload maps to the same key.
    /// </summary>
    public static byte[] QueryKey(IReadOnlyList<FridgeItemDto> items, int? minMinutes, int? maxMinutes, IReadOnlyList<string>? diets)
    {
        ArgumentNullException.ThrowIfNull(items);
        var products = items
            .Select(i => i.ProductId.ToString("N", CultureInfo.InvariantCulture) + "=" + QuantityText(i.Quantity))
            .Order(StringComparer.Ordinal);
        var dietCodes = (diets ?? [])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        var text = new StringBuilder("spin-v1|p:")
            .AppendJoin(',', products)
            .Append("|t:")
            .Append(minMinutes?.ToString(CultureInfo.InvariantCulture) ?? "-")
            .Append('-')
            .Append(maxMinutes?.ToString(CultureInfo.InvariantCulture) ?? "-")
            .Append("|d:")
            .AppendJoin(',', dietCodes)
            .ToString();
        return SHA256.HashData(Encoding.UTF8.GetBytes(text));
    }

    private static string QuantityText(QuantityDto? quantity) => quantity is null
        ? "-"
        : string.Create(
            CultureInfo.InvariantCulture,
            $"{quantity.Unit}:{Number(quantity.Amount)}:{Number(quantity.AmountMax)}");

    /// <summary>A decimal without trailing zeros (1.50 and 1.5 give the same text).</summary>
    private static string Number(decimal? value) =>
        value is { } v ? v.ToString("0.############################", CultureInfo.InvariantCulture) : "-";
}

/// <summary>
/// The caller's recipe or menu spins of the rolling 24-hour window are used up. Maps to <b>429</b>
/// <c>spin-quota-exceeded</c> with <c>Retry-After</c> and the extensions <c>code</c>, <c>section</c>
/// (<c>recipe</c> | <c>menu</c>), <c>limit</c>, <c>used</c>, <c>resetsAt</c> and <c>retryAfterSeconds</c>.
/// </summary>
public sealed class SpinQuotaExceededException : Exception
{
    public SpinQuotaExceededException(SpinKind section, int limit, int used, DateTimeOffset resetsAt, TimeSpan retryAfter)
        : base($"The {SpinRules.WireName(section)} spin limit ({limit}) of the last 24 hours is used up.")
    {
        Section = section;
        Limit = limit;
        Used = used;
        ResetsAt = resetsAt;
        RetryAfter = retryAfter < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : retryAfter;
    }

    public SpinQuotaExceededException()
        : base("The spin limit is used up.")
    {
    }

    public SpinQuotaExceededException(string message)
        : base(message)
    {
    }

    public SpinQuotaExceededException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public SpinKind Section { get; }

    public int Limit { get; }

    public int Used { get; }

    public DateTimeOffset ResetsAt { get; }

    public TimeSpan RetryAfter { get; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Charges the spinning sections of a suggestions request (see <c>GetSuggestionsHandler</c>). Round 0 is never charged.
/// Each section with a round above 0 is reserved in the spin ledger with the caller's tier limit; the same search and
/// round inside the window is charged once.
/// <para>
/// A replay of a round already charged (rewind, reload, a language switch, a client that starts over from round 1) is
/// free and returns the same deterministic answer. Every round not charged before counts, also one that comes back empty:
/// the charge is taken before matching, so the 429 never depends on the catalogue, and clients only ask for the next
/// round while the previous answer's <c>hasMoreRecipes</c> / <c>hasMoreMenus</c> is true.
/// </para>
/// <para>
/// The spin store is resolved lazily, only when a section actually spins: a round-0 search stays database-free
/// (matching is in memory), so the free first results work even without a configured database.
/// </para>
/// </summary>
public sealed class SpinCharger(
    Lazy<ISpinUsageStore> store,
    ICurrentUser caller,
    PlanLimitsOptions limits,
    TimeProvider timeProvider,
    Lazy<PlanAccessResolver>? plans = null)
{
    /// <summary>
    /// Charges a recipe spin when <paramref name="recipeRound"/> &gt; 0 and a menu spin when
    /// <paramref name="menuRound"/> &gt; 0. Guests: 401. Over the limit: <see cref="SpinQuotaExceededException"/>. When
    /// both sections spin in one request the recipe spin is reserved first (the web app sends them separately).
    /// </summary>
    public async Task ChargeAsync(
        byte[] queryKey,
        int recipeRound,
        int menuRound,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queryKey);
        if (recipeRound <= 0 && menuRound <= 0)
        {
            return;
        }

        var userId = caller.RequireLevel(RoleLevel.User);
        var level = plans is null ? EffectivePlan.Of(caller.Level()) : await plans.Value.ResolveAsync(cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (recipeRound > 0)
        {
            await ReserveAsync(userId, level, SpinKind.Recipe, queryKey, recipeRound, now, cancellationToken);
        }

        if (menuRound > 0)
        {
            await ReserveAsync(userId, level, SpinKind.Menu, queryKey, menuRound, now, cancellationToken);
        }
    }

    private async Task ReserveAsync(
        Guid userId,
        EffectivePlan level,
        SpinKind kind,
        byte[] queryKey,
        int round,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var limit = SpinRules.LimitFor(level, kind, limits);
        var reservation = await store.Value.ReserveAsync(userId, kind, queryKey, round, limit, now, SpinRules.Window, cancellationToken);
        if (reservation.Outcome == SpinReserveOutcome.QuotaExceeded)
        {
            var resetsAt = SpinRules.ResetsAt(reservation.OldestInWindow, now);
            throw new SpinQuotaExceededException(kind, limit ?? 0, reservation.Used, Utc.From(resetsAt), resetsAt - now);
        }
    }
}

/// <summary>The usage of one spin section in the rolling 24-hour window.</summary>
/// <param name="Limit">Spins allowed per 24 hours, or null for unlimited.</param>
/// <param name="Used">Spins counted in the last 24 hours.</param>
/// <param name="Remaining">Spins left (<c>limit − used</c>, at least 0), or null when unlimited.</param>
/// <param name="ResetsAt">When the oldest counted spin leaves the window (it + 24 h), so one more spin is free; null when nothing is counted.</param>
public sealed record SpinSectionQuotaDto(int? Limit, int Used, int? Remaining, DateTimeOffset? ResetsAt);

/// <summary>The caller's spin quota (<c>GET /api/v1/me/spins/quota</c>).</summary>
/// <param name="Recipes">Recipe spins ("Spin the fork!" on recipes).</param>
/// <param name="Menus">Menu spins.</param>
public sealed record SpinQuotaDto(SpinSectionQuotaDto Recipes, SpinSectionQuotaDto Menus);

/// <summary>Use case: the caller's spin usage and limits. Signed-in users (401 for guests).</summary>
public sealed class GetSpinQuotaHandler(
    ISpinUsageStore store,
    ICurrentUser caller,
    PlanLimitsOptions limits,
    TimeProvider timeProvider,
    PlanAccessResolver plans)
{
    public async Task<SpinQuotaDto> HandleAsync(CancellationToken cancellationToken)
    {
        var userId = caller.RequireLevel(RoleLevel.User);
        var level = await plans.ResolveAsync(cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var usage = await store.GetUsageAsync(userId, now - SpinRules.Window, cancellationToken);
        return new SpinQuotaDto(
            Section(SpinRules.LimitFor(level, SpinKind.Recipe, limits), usage.Recipes),
            Section(SpinRules.LimitFor(level, SpinKind.Menu, limits), usage.Menus));
    }

    private static SpinSectionQuotaDto Section(int? limit, SpinKindUsage usage) => new(
        limit,
        usage.Used,
        limit is { } l ? Math.Max(0, l - usage.Used) : null,
        usage.OldestInWindow is { } oldest ? Utc.From(oldest + SpinRules.Window) : null);
}

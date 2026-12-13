using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.MyFridge.Scans;

/// <summary>
/// The <c>SnapFridge</c> configuration section (SnapMyFridge: fridge photo → AI detections → user review → My Fridge).
/// Registered as a singleton by the API (bound from configuration, read lazily so test hosts can override it), with these
/// defaults when the section is missing.
/// </summary>
public sealed record SnapFridgeOptions
{
    public const string SectionName = "SnapFridge";

    /// <summary>The feature switch (<c>SnapFridge:Enabled</c>, default true). Off: nobody may scan (403 <c>feature-disabled</c>).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// The lowest level that may scan (<c>SnapFridge:MinLevel</c>, default <c>Pro</c>; the beta can raise it to <c>Admin</c>).
    /// Values below Pro count as Pro.
    /// </summary>
    public RoleLevel MinLevel { get; init; } = RoleLevel.Pro;

    /// <summary>Scans a Pro account may make per rolling 24 hours (<c>SnapFridge:ProDailyLimit</c>, default 9). Premium, Business and above have no limit.</summary>
    public int ProDailyLimit { get; init; } = 9;

    /// <summary>
    /// Poor photos (no items found and a photo problem reported) per rolling 24 hours that do not use quota
    /// (<c>SnapFridge:PoorPhotoAllowance</c>, default 3).
    /// </summary>
    public int PoorPhotoAllowance { get; init; } = 3;

    /// <summary>Scans of all users per UTC month (<c>SnapFridge:MonthlyCap</c>, default 20,000); above it scans answer 503 <c>scan-unavailable</c>.</summary>
    public int MonthlyCap { get; init; } = 20_000;

    /// <summary>The longest edge in px the photo is scaled down to before it is sent (<c>SnapFridge:MaxImageEdge</c>, default 1,280; 256–4,096).</summary>
    public int MaxImageEdge { get; init; } = 1280;

    /// <summary>Days scan history is kept (<c>SnapFridge:HistoryRetentionDays</c>, default 90; at least 1).</summary>
    public int HistoryRetentionDays { get; init; } = 90;

    /// <summary>The level the handlers require: <see cref="MinLevel"/>, at least Pro.</summary>
    public RoleLevel RequiredLevel => MinLevel > RoleLevel.Pro ? MinLevel : RoleLevel.Pro;
}

/// <summary>The SnapMyFridge rules shared by the handlers and the capability matrix.</summary>
public static class SnapFridgeRules
{
    /// <summary>The same photo of the same user within this window returns the earlier scan.</summary>
    public static readonly TimeSpan DuplicateWindow = TimeSpan.FromHours(24);

    /// <summary>A scan still Processing after this long is treated as abandoned (it neither counts nor matches).</summary>
    public static readonly TimeSpan StaleProcessingAfter = TimeSpan.FromMinutes(5);

    /// <summary>The longest accepted <c>Idempotency-Key</c>.</summary>
    public const int MaxClientKeyLength = 64;

    /// <summary>Monthly-cap warning threshold (fraction of <see cref="SnapFridgeOptions.MonthlyCap"/>).</summary>
    public const double CapWarningFraction = 0.8;

    /// <summary>Largest page of the history list.</summary>
    public const int MaxPageSize = 50;

    /// <summary>Default page size of the history list.</summary>
    public const int DefaultPageSize = 20;

    /// <summary>A visible count is offered as a one-tap suggestion only within this range (and with high confidence).</summary>
    public const int MaxSuggestedCount = 12;

    /// <summary>True when <paramref name="level"/> may scan.</summary>
    public static bool CanSnap(RoleLevel level, SnapFridgeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Enabled && level >= options.RequiredLevel;
    }

    /// <summary>
    /// True when SnapMyFridge is on but held back for a beta: <paramref name="level"/> is Pro or above (the plan includes
    /// the feature) yet below <see cref="SnapFridgeOptions.RequiredLevel"/> (e.g. <c>SnapFridge:MinLevel</c> = Admin).
    /// </summary>
    public static bool InBeta(RoleLevel level, SnapFridgeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Enabled && level >= RoleLevel.Pro && level < options.RequiredLevel;
    }

    /// <summary>True when the Pro plan includes SnapMyFridge today: the feature is on and its required level is Pro.</summary>
    public static bool AvailableToPro(SnapFridgeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Enabled && options.RequiredLevel <= RoleLevel.Pro;
    }

    /// <summary>The limit per rolling 24 hours of <paramref name="level"/>: 0 when it may not scan, null (none) from Premium up, else the Pro limit.</summary>
    public static int? DailyLimitFor(RoleLevel level, SnapFridgeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!CanSnap(level, options))
        {
            return 0;
        }

        return level >= RoleLevel.Premium ? null : Math.Max(0, options.ProDailyLimit);
    }

    /// <summary>The scan limit of an account's plan: <see cref="DailyLimitFor(RoleLevel, SnapFridgeOptions)"/> of its feature level (Business = Premium: unlimited).</summary>
    public static int? DailyLimitFor(EffectivePlan plan, SnapFridgeOptions options)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return DailyLimitFor(plan.FeatureLevel, options);
    }

    /// <summary>The rolling window the scan quota counts over: a scan counts for 24 hours after it was made.</summary>
    public static readonly TimeSpan QuotaWindow = TimeSpan.FromHours(24);

    /// <summary>Start of the rolling quota window: <paramref name="nowUtc"/> − 24 h.</summary>
    public static DateTime WindowStart(DateTime nowUtc) => nowUtc - QuotaWindow;

    /// <summary>
    /// When one more scan is free: the oldest counted scan in the window + 24 h, or <paramref name="nowUtc"/> + 24 h when
    /// nothing is counted.
    /// </summary>
    public static DateTime ResetsAt(DateTime? oldestCountedInWindow, DateTime nowUtc) => (oldestCountedInWindow ?? nowUtc) + QuotaWindow;

    /// <summary>00:00 UTC of <paramref name="nowUtc"/>'s day (the day buckets of the admin statistics).</summary>
    public static DateTime DayStart(DateTime nowUtc) => DateTime.SpecifyKind(nowUtc.Date, DateTimeKind.Utc);

    /// <summary>The first day of <paramref name="nowUtc"/>'s month, 00:00 UTC.</summary>
    public static DateTime MonthStart(DateTime nowUtc) => new(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
}

/// <summary>The access check every SnapMyFridge handler runs first.</summary>
public static class SnapFridgeAccess
{
    /// <summary>
    /// The caller's id and plan when they may scan. Guests: 401. Feature off: 403 <c>feature-disabled</c>. Below the
    /// required level: 403 <c>feature-in-beta</c> for Pro and above while a beta raises <see cref="SnapFridgeOptions.MinLevel"/>
    /// (<see cref="SnapFridgeRules.InBeta"/>), otherwise 403 <c>feature-requires-pro</c>. The level checked is the plan's
    /// <see cref="EffectivePlan.FeatureLevel"/>, so a Business account scans like Premium.
    /// </summary>
    public static async Task<(Guid UserId, EffectivePlan Plan)> RequireAsync(
        ICurrentUser caller,
        PlanAccessResolver plans,
        SnapFridgeOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(plans);
        ArgumentNullException.ThrowIfNull(options);
        var userId = caller.RequireSignedIn();
        if (!options.Enabled)
        {
            throw new ActionForbiddenException(ForbiddenCodes.FeatureDisabled, "SnapMyFridge is switched off.");
        }

        var plan = await plans.ResolveAsync(cancellationToken);
        var level = plan.FeatureLevel;
        if (SnapFridgeRules.InBeta(level, options))
        {
            throw new ActionForbiddenException(ForbiddenCodes.FeatureInBeta, "SnapMyFridge is in a limited beta and not open to this plan yet.");
        }

        if (level < options.RequiredLevel)
        {
            throw new ActionForbiddenException(ForbiddenCodes.FeatureRequiresPro, "SnapMyFridge needs a Pro or Premium plan.");
        }

        return (userId, plan);
    }
}

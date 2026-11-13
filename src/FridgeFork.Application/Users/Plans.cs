using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Users;

/// <summary>
/// The <c>Plans</c> configuration section: Pro and Premium prices. Registered as a singleton by the API (bound from
/// configuration), with these defaults when the section is missing. The web app never hard-codes a price: it reads
/// <c>GET /plans</c>.
/// </summary>
public sealed record PlansOptions
{
    public const string SectionName = "Plans";

    /// <summary>Pro monthly price (<c>Plans:MonthlyPrice</c>, default 4.99).</summary>
    public decimal MonthlyPrice { get; init; } = 4.99m;

    /// <summary>
    /// Premium monthly price (<c>Plans:PremiumMonthlyPrice</c>, default 99). The yearly Premium plan keeps the yearly
    /// discount; its full yearly amount is meant to be shown only at checkout (the app shows the monthly equivalent).
    /// </summary>
    public decimal PremiumMonthlyPrice { get; init; } = 99m;

    /// <summary>
    /// The yearly plans' discount on 12 months, in percent (<c>Plans:YearlyDiscountPercent</c>, default 10). Applies to
    /// Pro and Premium alike.
    /// </summary>
    public decimal YearlyDiscountPercent { get; init; } = 10m;

    /// <summary>ISO 4217 currency (<c>Plans:Currency</c>, default EUR).</summary>
    public string Currency { get; init; } = "EUR";
}

/// <summary>
/// The plan chosen at sign-up or in the account. On the wire: <c>free</c>, <c>proMonthly</c>, <c>proYearly</c>,
/// <c>premiumMonthly</c>, <c>premiumYearly</c>.
/// </summary>
public enum PlanChoice
{
    /// <summary>Free (no plan request; cancels a pending one).</summary>
    Free = 0,
    ProMonthly = 1,
    ProYearly = 2,
    PremiumMonthly = 3,
    PremiumYearly = 4,
}

/// <summary>The paid levels of the role ladder (Pro, Premium): the only ones with a plan expiry (<c>ProExpiresAt</c>).</summary>
public static class PlanLevels
{
    /// <summary>
    /// True for Pro and Premium. Admin and SuperAdmin hold every paid feature through the ladder and never expire;
    /// User and None have nothing to expire.
    /// </summary>
    public static bool HasPlanExpiry(RoleLevel level) => level is >= RoleLevel.Pro and < RoleLevel.Admin;
}

/// <summary>Mapping between the wire choice and the stored request.</summary>
public static class PlanChoices
{
    /// <summary>
    /// The stored request for a choice: <see cref="RequestedPlan.None"/> for <see cref="PlanChoice.Free"/>, otherwise the
    /// <see cref="RequestedPlan"/> of the same name (the two enums share their names). A choice the stored enum does not
    /// know yet also gives None; <see cref="IsRequestable"/> rejects it before it gets here.
    /// </summary>
    public static RequestedPlan ToRequestedPlan(this PlanChoice plan) =>
        plan != PlanChoice.Free
        && Enum.TryParse<RequestedPlan>(plan.ToString(), ignoreCase: false, out var requested)
        && Enum.IsDefined(requested)
            ? requested
            : RequestedPlan.None;

    /// <summary>True when the choice can be stored: <c>free</c>, or a plan the stored request enum knows.</summary>
    public static bool IsRequestable(this PlanChoice plan) =>
        Enum.IsDefined(plan) && (plan == PlanChoice.Free || plan.ToRequestedPlan() != RequestedPlan.None);

    /// <summary>The plan period a request asks for: +1 month or +1 year from <paramref name="from"/>; null for None.</summary>
    public static DateTimeOffset? DefaultProExpiry(this RequestedPlan plan, DateTimeOffset from)
    {
        if (plan == RequestedPlan.None || !Enum.IsDefined(plan))
        {
            return null;
        }

        var name = plan.ToString();
        if (name.EndsWith("Yearly", StringComparison.Ordinal))
        {
            return from.AddYears(1);
        }

        return name.EndsWith("Monthly", StringComparison.Ordinal) ? from.AddMonths(1) : null;
    }
}

/// <summary>One plan price.</summary>
/// <param name="Plan">proMonthly, proYearly, premiumMonthly or premiumYearly.</param>
/// <param name="Price">What is charged per period (2 decimals).</param>
/// <param name="Period">The billing period: <c>month</c> or <c>year</c>.</param>
/// <param name="MonthlyEquivalent">The price per month (2 decimals): the yearly price ÷ 12 for the yearly plan.</param>
/// <param name="DiscountPercent">The discount on 12 monthly payments, in percent (0 for monthly).</param>
public sealed record PlanPriceDto(PlanChoice Plan, decimal Price, string Period, decimal MonthlyEquivalent, decimal DiscountPercent);

/// <summary>The Pro and Premium prices (<c>GET /api/v1/plans</c>).</summary>
/// <param name="Currency">ISO 4217 currency, e.g. <c>EUR</c>. Format the amounts with <c>Intl.NumberFormat</c>.</param>
/// <param name="ProMonthly">The monthly Pro plan.</param>
/// <param name="ProYearly">The yearly Pro plan.</param>
/// <param name="PremiumMonthly">The monthly Premium plan.</param>
/// <param name="PremiumYearly">The yearly Premium plan.</param>
/// <param name="SnapFridgeAvailable">
/// True when Pro (and so Premium) includes SnapMyFridge today: the feature is on and open from Pro. False while it is off
/// or in a limited beta (<c>SnapFridge:MinLevel</c> above Pro): then do not list it as a plan benefit.
/// </param>
public sealed record PlansResponse(
    string Currency,
    PlanPriceDto ProMonthly,
    PlanPriceDto ProYearly,
    PlanPriceDto PremiumMonthly,
    PlanPriceDto PremiumYearly,
    bool SnapFridgeAvailable);

/// <summary>
/// Use case: the Pro and Premium prices. For each tier, yearly = round(monthly × 12 × (1 − discount ÷ 100), 2) and its
/// monthly equivalent = round(yearly ÷ 12, 2), both rounded half away from zero on <see cref="decimal"/> (no binary
/// floating point): with the defaults Pro 4.99 → 53.89 a year, 4.49 a month; Premium 99 → 1069.20 a year, 89.10 a month.
/// Also whether the plans include SnapMyFridge today (<see cref="SnapFridgeRules.AvailableToPro"/>; the defaults when
/// <paramref name="snapFridge"/> is null).
/// </summary>
public sealed class GetPlansHandler(PlansOptions options, SnapFridgeOptions? snapFridge = null)
{
    public PlansResponse Handle() => Compute(options, snapFridge);

    public static PlansResponse Compute(PlansOptions options, SnapFridgeOptions? snapFridge = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var discount = Math.Clamp(options.YearlyDiscountPercent, 0m, 100m);
        var (proMonthly, proYearly) = Tier(options.MonthlyPrice, discount, PlanChoice.ProMonthly, PlanChoice.ProYearly);
        var (premiumMonthly, premiumYearly) = Tier(
            options.PremiumMonthlyPrice, discount, PlanChoice.PremiumMonthly, PlanChoice.PremiumYearly);
        return new PlansResponse(
            options.Currency,
            proMonthly,
            proYearly,
            premiumMonthly,
            premiumYearly,
            SnapFridgeRules.AvailableToPro(snapFridge ?? new SnapFridgeOptions()));
    }

    private static (PlanPriceDto Monthly, PlanPriceDto Yearly) Tier(
        decimal monthlyPrice,
        decimal discount,
        PlanChoice monthlyPlan,
        PlanChoice yearlyPlan)
    {
        var monthly = Round(monthlyPrice);
        var yearly = Round(monthlyPrice * 12m * (100m - discount) / 100m);
        return (
            new PlanPriceDto(monthlyPlan, monthly, "month", monthly, 0m),
            new PlanPriceDto(yearlyPlan, yearly, "year", Round(yearly / 12m), discount));
    }

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}

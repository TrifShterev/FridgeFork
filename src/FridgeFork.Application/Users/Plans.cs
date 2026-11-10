using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Users;

/// <summary>
/// The <c>Plans</c> configuration section: Pro prices. Registered as a singleton by the API (bound from configuration),
/// with these defaults when the section is missing. The web app never hard-codes a price: it reads <c>GET /plans</c>.
/// </summary>
public sealed record PlansOptions
{
    public const string SectionName = "Plans";

    /// <summary>Pro monthly price (<c>Plans:MonthlyPrice</c>, default 4.99).</summary>
    public decimal MonthlyPrice { get; init; } = 4.99m;

    /// <summary>The yearly plan's discount on 12 months, in percent (<c>Plans:YearlyDiscountPercent</c>, default 10).</summary>
    public decimal YearlyDiscountPercent { get; init; } = 10m;

    /// <summary>ISO 4217 currency (<c>Plans:Currency</c>, default EUR).</summary>
    public string Currency { get; init; } = "EUR";
}

/// <summary>The plan chosen at sign-up or in the account. On the wire: <c>free</c>, <c>proMonthly</c>, <c>proYearly</c>.</summary>
public enum PlanChoice
{
    /// <summary>Free (no Pro request; cancels a pending one).</summary>
    Free = 0,
    ProMonthly = 1,
    ProYearly = 2,
}

/// <summary>Mapping between the wire choice and the stored request.</summary>
public static class PlanChoices
{
    public static RequestedPlan ToRequestedPlan(this PlanChoice plan) => plan switch
    {
        PlanChoice.ProMonthly => RequestedPlan.ProMonthly,
        PlanChoice.ProYearly => RequestedPlan.ProYearly,
        _ => RequestedPlan.None,
    };

    /// <summary>The Pro period a request asks for: +1 month or +1 year from <paramref name="from"/>; null for None.</summary>
    public static DateTimeOffset? DefaultProExpiry(this RequestedPlan plan, DateTimeOffset from) => plan switch
    {
        RequestedPlan.ProMonthly => from.AddMonths(1),
        RequestedPlan.ProYearly => from.AddYears(1),
        _ => null,
    };
}

/// <summary>One Pro price.</summary>
/// <param name="Plan">proMonthly or proYearly.</param>
/// <param name="Price">What is charged per period (2 decimals).</param>
/// <param name="Period">The billing period: <c>month</c> or <c>year</c>.</param>
/// <param name="MonthlyEquivalent">The price per month (2 decimals): the yearly price ÷ 12 for the yearly plan.</param>
/// <param name="DiscountPercent">The discount on 12 monthly payments, in percent (0 for monthly).</param>
public sealed record PlanPriceDto(PlanChoice Plan, decimal Price, string Period, decimal MonthlyEquivalent, decimal DiscountPercent);

/// <summary>The Pro prices (<c>GET /api/v1/plans</c>).</summary>
/// <param name="Currency">ISO 4217 currency, e.g. <c>EUR</c>. Format the amounts with <c>Intl.NumberFormat</c>.</param>
/// <param name="ProMonthly">The monthly plan.</param>
/// <param name="ProYearly">The yearly plan.</param>
public sealed record PlansResponse(string Currency, PlanPriceDto ProMonthly, PlanPriceDto ProYearly);

/// <summary>
/// Use case: the Pro prices. Yearly = round(monthly × 12 × (1 − discount ÷ 100), 2) and its monthly equivalent =
/// round(yearly ÷ 12, 2), both rounded half away from zero on <see cref="decimal"/> (no binary floating point): with the
/// defaults 4.99 → 53.89 a year, 4.49 a month.
/// </summary>
public sealed class GetPlansHandler(PlansOptions options)
{
    public PlansResponse Handle() => Compute(options);

    public static PlansResponse Compute(PlansOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var monthly = Round(options.MonthlyPrice);
        var discount = Math.Clamp(options.YearlyDiscountPercent, 0m, 100m);
        var yearly = Round(options.MonthlyPrice * 12m * (100m - discount) / 100m);
        return new PlansResponse(
            options.Currency,
            new PlanPriceDto(PlanChoice.ProMonthly, monthly, "month", monthly, 0m),
            new PlanPriceDto(PlanChoice.ProYearly, yearly, "year", Round(yearly / 12m), discount));
    }

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}

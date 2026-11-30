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

    /// <summary>
    /// The yearly Premium plan's price per month (<c>Plans:PremiumYearlyMonthlyPrice</c>, default 89): when set, Premium
    /// yearly costs exactly this × 12 (1,068 with the default) and its discount percent is computed from it (rounded to a
    /// whole percent) instead of <see cref="YearlyDiscountPercent"/>. Null: Premium yearly uses the yearly discount like Pro.
    /// </summary>
    public decimal? PremiumYearlyMonthlyPrice { get; init; } = 89m;

    /// <summary>ISO 4217 currency (<c>Plans:Currency</c>, default EUR).</summary>
    public string Currency { get; init; } = "EUR";

    /// <summary>
    /// The VAT rate of the "incl. VAT" estimates on <c>GET /plans</c> (<c>Plans:DisplayVatRatePercent</c>, default 25.5, the
    /// Finnish rate). The prices above are without VAT (the Stripe prices are tax-exclusive); the exact VAT for the buyer's
    /// country comes from the checkout quote.
    /// </summary>
    public decimal DisplayVatRatePercent { get; init; } = 25.5m;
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
/// <param name="PriceInclVat">
/// <paramref name="Price"/> with VAT at <c>displayVatRatePercent</c> (2 decimals): an estimate for the plans page ("incl. VAT"); the
/// exact VAT for the buyer's country comes from the checkout quote.
/// </param>
/// <param name="MonthlyEquivalentInclVat"><paramref name="MonthlyEquivalent"/> with the same VAT estimate (2 decimals).</param>
public sealed record PlanPriceDto(
    PlanChoice Plan,
    decimal Price,
    string Period,
    decimal MonthlyEquivalent,
    decimal DiscountPercent,
    decimal PriceInclVat,
    decimal MonthlyEquivalentInclVat);

/// <summary>The Pro and Premium prices (<c>GET /api/v1/plans</c>).</summary>
/// <param name="Currency">ISO 4217 currency, e.g. <c>EUR</c>. Format the amounts with <c>Intl.NumberFormat</c>.</param>
/// <param name="ProMonthly">The monthly Pro plan.</param>
/// <param name="ProYearly">The yearly Pro plan.</param>
/// <param name="PremiumMonthly">The monthly Premium plan.</param>
/// <param name="PremiumYearly">The yearly Premium plan.</param>
/// <param name="Limits">The limits of each plan (spins and SnapMyFridge photos per rolling 24 hours, saved items, extra fridges), so every benefit text reads its numbers from here.</param>
/// <param name="DisplayVatRatePercent">The VAT rate of the "incl. VAT" estimates (<c>Plans:DisplayVatRatePercent</c>, default 25.5, Finland): say "final VAT at checkout".</param>
/// <param name="CheckoutEnabled">True when plans can be bought online (Subscribe → checkout); false keeps the "request a plan" flow.</param>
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
    bool SnapFridgeAvailable,
    PlansLimitsDto Limits,
    decimal DisplayVatRatePercent,
    bool CheckoutEnabled);

/// <summary>The limits of one plan. Every number is per account; <b>null</b> means unlimited and <b>0</b> not included.</summary>
/// <param name="RecipeSpins">Recipe spins ("Spin the fork!") per rolling 24 hours.</param>
/// <param name="MenuSpins">Menu spins per rolling 24 hours.</param>
/// <param name="SavedRecipes">Saved recipes the account may keep.</param>
/// <param name="SavedMenus">Saved menus the account may keep.</param>
/// <param name="SnapPhotos">SnapMyFridge photos per rolling 24 hours (0 when the plan does not include it today).</param>
/// <param name="CustomMenus">Custom (named, user-built) menus the account may keep.</param>
/// <param name="Cookbooks">Cookbooks the account may keep.</param>
/// <param name="PlannerDaysAhead">How many days after today the meal planner accepts (0 = no planner).</param>
/// <param name="ExtraFridges">Extra (named) fridges the account may keep besides the main fridge (0 = a single fridge).</param>
public sealed record PlanLimitsDto(
    int? RecipeSpins,
    int? MenuSpins,
    int? SavedRecipes,
    int? SavedMenus,
    int? SnapPhotos,
    int? CustomMenus,
    int? Cookbooks,
    int? PlannerDaysAhead,
    int? ExtraFridges);

/// <summary>The limits of the Free, Pro and Premium plans (Admin and above are unlimited and not listed).</summary>
/// <param name="Free">A free account.</param>
/// <param name="Pro">Pro.</param>
/// <param name="Premium">Premium.</param>
public sealed record PlansLimitsDto(PlanLimitsDto Free, PlanLimitsDto Pro, PlanLimitsDto Premium);

/// <summary>
/// Use case: the Pro and Premium prices and every plan's limits. Pro: yearly = round(monthly × 12 × (1 − discount ÷ 100),
/// 2) and its monthly equivalent = round(yearly ÷ 12, 2), both rounded half away from zero on <see cref="decimal"/> (no
/// binary floating point): with the defaults Pro 4.99 → 53.89 a year, 4.49 a month. Premium monthly is
/// <see cref="PlansOptions.PremiumMonthlyPrice"/> (99); Premium yearly is <see cref="PlansOptions.PremiumYearlyMonthlyPrice"/>
/// × 12 when that is set (89 → 1,068 a year, 89 a month, a discount of round((1 − 89 ÷ 99) × 100) = 10 %), otherwise it
/// uses the yearly discount like Pro. Also whether the plans include SnapMyFridge today
/// (<see cref="SnapFridgeRules.AvailableToPro"/>) and the limits of each plan (<see cref="PlanLimitsOptions"/>; the
/// defaults when an option is null).
/// </summary>
public sealed class GetPlansHandler(
    PlansOptions options,
    SnapFridgeOptions? snapFridge = null,
    PlanLimitsOptions? limits = null,
    Billing.BillingOptions? billing = null)
{
    public PlansResponse Handle() => Compute(options, snapFridge, limits, billing);

    public static PlansResponse Compute(
        PlansOptions options,
        SnapFridgeOptions? snapFridge = null,
        PlanLimitsOptions? limits = null,
        Billing.BillingOptions? billing = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var snap = snapFridge ?? new SnapFridgeOptions();
        var planLimits = limits ?? new PlanLimitsOptions();
        var discount = Math.Clamp(options.YearlyDiscountPercent, 0m, 100m);
        var (proMonthly, proYearly) = Tier(options.MonthlyPrice, discount, PlanChoice.ProMonthly, PlanChoice.ProYearly);
        var (premiumMonthly, premiumYearly) = Tier(
            options.PremiumMonthlyPrice, discount, PlanChoice.PremiumMonthly, PlanChoice.PremiumYearly);
        if (options.PremiumYearlyMonthlyPrice is { } yearlyMonthly and > 0m)
        {
            premiumYearly = FixedYearly(options.PremiumMonthlyPrice, yearlyMonthly, PlanChoice.PremiumYearly);
        }

        var vat = Math.Clamp(options.DisplayVatRatePercent, 0m, 100m);
        return new PlansResponse(
            options.Currency,
            WithVat(proMonthly, vat),
            WithVat(proYearly, vat),
            WithVat(premiumMonthly, vat),
            WithVat(premiumYearly, vat),
            SnapFridgeRules.AvailableToPro(snap),
            new PlansLimitsDto(
                LimitsOf(RoleLevel.User, planLimits, snap),
                LimitsOf(RoleLevel.Pro, planLimits, snap),
                LimitsOf(RoleLevel.Premium, planLimits, snap)),
            vat,
            billing?.CheckoutEnabled ?? false);
    }

    /// <summary>The price with the display VAT estimate: round(net × (1 + rate ÷ 100), 2), half away from zero.</summary>
    private static PlanPriceDto WithVat(PlanPriceDto price, decimal ratePercent) => price with
    {
        PriceInclVat = Round(price.Price * (100m + ratePercent) / 100m),
        MonthlyEquivalentInclVat = Round(price.MonthlyEquivalent * (100m + ratePercent) / 100m),
    };

    private static PlanLimitsDto LimitsOf(RoleLevel level, PlanLimitsOptions limits, SnapFridgeOptions snap)
    {
        var tier = limits.For(level);
        return new PlanLimitsDto(
            tier.RecipeSpins,
            tier.MenuSpins,
            tier.SavedRecipes,
            tier.SavedMenus,
            SnapFridgeRules.DailyLimitFor(level, snap),
            tier.CustomMenus,
            tier.Cookbooks,
            tier.PlannerDaysAhead,
            tier.ExtraFridges);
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
            new PlanPriceDto(monthlyPlan, monthly, "month", monthly, 0m, 0m, 0m),
            new PlanPriceDto(yearlyPlan, yearly, "year", Round(yearly / 12m), discount, 0m, 0m));
    }

    /// <summary>A yearly plan at a fixed price per month: × 12, with the discount on 12 monthly payments as a whole percent.</summary>
    private static PlanPriceDto FixedYearly(decimal monthlyPrice, decimal yearlyMonthlyPrice, PlanChoice yearlyPlan)
    {
        var perMonth = Round(yearlyMonthlyPrice);
        var discount = monthlyPrice > 0m
            ? Math.Clamp(Math.Round((1m - (perMonth / monthlyPrice)) * 100m, 0, MidpointRounding.AwayFromZero), 0m, 100m)
            : 0m;
        return new PlanPriceDto(yearlyPlan, Round(perMonth * 12m), "year", perMonth, discount, 0m, 0m);
    }

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}

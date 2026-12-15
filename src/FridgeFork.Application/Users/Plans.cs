using FluentValidation;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Common;
using FridgeFork.Application.Features;
using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Application.ShoppingBasket;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Features;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Users;

/// <summary>
/// The <c>Plans</c> configuration section: the regional list prices of Pro and Premium (<b>VAT-inclusive</b>, gross) and of
/// Business (per kitchen, <b>VAT-exclusive</b>, net: decision L of 2026-12-15),
/// the free-trial length and the region rules. Registered as a singleton by the API (read lazily from configuration), with
/// these defaults when the section or a value is missing; the defaults equal <c>appsettings.json</c> and the Stripe prices
/// made by <c>docs/billing/stripe-setup.ps1</c>. The web app never hard-codes a price: it reads <c>GET /plans</c>.
/// </summary>
public sealed record PlansOptions
{
    public const string SectionName = "Plans";

    /// <summary>ISO 4217 currency (<c>Plans:Currency</c>, default EUR).</summary>
    public string Currency { get; init; } = "EUR";

    /// <summary>The free trial of every paid plan, in days (<c>Plans:TrialDays</c>, default 7).</summary>
    public int TrialDays { get; init; } = 7;

    /// <summary>The region of everyone no rule below matches (<c>Plans:DefaultRegion</c>, default Europe).</summary>
    public PriceRegion DefaultRegion { get; init; } = PriceRegion.Europe;

    /// <summary>
    /// Registration country (ISO 3166-1 alpha-2) → region (<c>Plans:RegionByCountry</c>, default <c>{ "BG": "Bulgaria" }</c>).
    /// Used when an account is created (and for a guest's <c>?country=</c>); a later profile edit never changes an account's region.
    /// </summary>
    public Dictionary<string, PriceRegion> RegionByCountry { get; init; } =
        new(StringComparer.OrdinalIgnoreCase) { ["BG"] = PriceRegion.Bulgaria };

    /// <summary>Request language → region, for guests only (<c>Plans:RegionByLanguage</c>, default <c>{ "bg": "Bulgaria" }</c>).</summary>
    public Dictionary<string, PriceRegion> RegionByLanguage { get; init; } =
        new(StringComparer.OrdinalIgnoreCase) { ["bg"] = PriceRegion.Bulgaria };

    /// <summary>The list prices per region (Pro / Premium gross, Business net) (<c>Plans:Regions:{Europe,Bulgaria}:{Pro,Premium,Business}:{Monthly,Yearly}</c>).</summary>
    public RegionalPlanPrices Regions { get; init; } = new();

    /// <summary>The region of a country; <see cref="DefaultRegion"/> when the country is null or unmapped.</summary>
    public PriceRegion RegionForCountry(string? countryCode) =>
        !string.IsNullOrWhiteSpace(countryCode)
        && RegionByCountry is not null
        && RegionByCountry.TryGetValue(countryCode.Trim(), out var region)
        && Enum.IsDefined(region)
            ? region
            : DefaultRegion;

    /// <summary>The region of a guest's request language; <see cref="DefaultRegion"/> when no language was named or it is unmapped.</summary>
    public PriceRegion RegionForLanguage(Language? language) =>
        language is { } lang
        && RegionByLanguage is not null
        && RegionByLanguage.TryGetValue(lang.ToCode(), out var region)
        && Enum.IsDefined(region)
            ? region
            : DefaultRegion;

    /// <summary>The price list of <paramref name="region"/> (Europe for any other value).</summary>
    public PlanPriceList PricesFor(PriceRegion region) =>
        (region == PriceRegion.Bulgaria ? Regions?.Bulgaria : Regions?.Europe) ?? new PlanPriceList();
}

/// <summary>The price lists of the two regions. Each default is that region's real price list.</summary>
public sealed record RegionalPlanPrices
{
    /// <summary><c>Plans:Regions:Europe</c>: Pro 4.99 / 49.99, Premium 8.99 / 89.99, Business 99.99 / 999 (per kitchen).</summary>
    public PlanPriceList Europe { get; init; } = new()
    {
        Pro = new TierPrices { Monthly = 4.99m, Yearly = 49.99m },
        Premium = new TierPrices { Monthly = 8.99m, Yearly = 89.99m },
        Business = new TierPrices { Monthly = 99.99m, Yearly = 999m },
    };

    /// <summary><c>Plans:Regions:Bulgaria</c>: Pro 2.99 / 29.99, Premium 5.99 / 59.99, Business 59.99 / 599 (per kitchen).</summary>
    public PlanPriceList Bulgaria { get; init; } = new()
    {
        Pro = new TierPrices { Monthly = 2.99m, Yearly = 29.99m },
        Premium = new TierPrices { Monthly = 5.99m, Yearly = 59.99m },
        Business = new TierPrices { Monthly = 59.99m, Yearly = 599m },
    };
}

/// <summary>One region's list prices: Pro and Premium gross (VAT included), Business net (VAT excluded).</summary>
public sealed record PlanPriceList
{
    /// <summary>Pro (default: the Europe prices).</summary>
    public TierPrices Pro { get; init; } = new() { Monthly = 4.99m, Yearly = 49.99m };

    /// <summary>Premium (default: the Europe prices).</summary>
    public TierPrices Premium { get; init; } = new() { Monthly = 8.99m, Yearly = 89.99m };

    /// <summary>Business, per kitchen (default: the Europe prices).</summary>
    public TierPrices Business { get; init; } = new() { Monthly = 99.99m, Yearly = 999m };

    /// <summary>The list price of one unit (gross for Pro / Premium, net for Business) of a tier for a period.</summary>
    public decimal For(BillingTier tier, BillingPeriod period)
    {
        var prices = tier switch
        {
            BillingTier.Premium => Premium,
            BillingTier.Business => Business,
            _ => Pro,
        } ?? new TierPrices();
        return period == BillingPeriod.Yearly ? prices.Yearly : prices.Monthly;
    }
}

/// <summary>The monthly and yearly list price of one tier (fixed amounts; the yearly one is not computed from a discount).</summary>
public sealed record TierPrices
{
    /// <summary>The price of one month.</summary>
    public decimal Monthly { get; init; }

    /// <summary>The price of one year.</summary>
    public decimal Yearly { get; init; }
}

/// <summary>
/// The plan chosen at sign-up or in the account. On the wire: <c>free</c>, <c>proMonthly</c>, <c>proYearly</c>,
/// <c>premiumMonthly</c>, <c>premiumYearly</c>, <c>businessMonthly</c>, <c>businessYearly</c>. The Business choices only name
/// prices (<c>GET /plans</c>): Business is sold to organizations, so they are never requestable and never a consumer
/// checkout plan.
/// </summary>
public enum PlanChoice
{
    /// <summary>Free (no plan request; cancels a pending one).</summary>
    Free = 0,
    ProMonthly = 1,
    ProYearly = 2,
    PremiumMonthly = 3,
    PremiumYearly = 4,

    /// <summary>Business, monthly, per kitchen (organizations only).</summary>
    BusinessMonthly = 5,

    /// <summary>Business, yearly, per kitchen (organizations only).</summary>
    BusinessYearly = 6,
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
    /// know (Business) also gives None; <see cref="IsRequestable"/> rejects it before it gets here.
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

/// <summary>
/// One plan price. Pro and Premium amounts <b>include VAT</b> (the buyer pays exactly this, whatever the country); Business
/// amounts <b>exclude VAT</b> (B2B: VAT is added where it applies). <see cref="TaxInclusive"/> says which.
/// </summary>
/// <param name="Plan">proMonthly, proYearly, premiumMonthly, premiumYearly, businessMonthly or businessYearly.</param>
/// <param name="Price">
/// The list price per period (2 decimals): VAT included when <paramref name="TaxInclusive"/>, else net. Business: per kitchen.
/// </param>
/// <param name="Period">The billing period: <c>month</c> or <c>year</c>.</param>
/// <param name="MonthlyEquivalent">The price per month (2 decimals): the yearly price ÷ 12 for a yearly plan.</param>
/// <param name="SavePercent">
/// The saving of the yearly plan against 12 monthly payments, a whole percent: round((1 − yearly ÷ (12 × monthly)) × 100),
/// half away from zero (Pro Europe 17, Pro Bulgaria 16). 0 for monthly plans.
/// </param>
/// <param name="TaxInclusive">
/// True (Pro, Premium): <paramref name="Price"/> includes VAT: show "incl. VAT". False (Business): it is net: show
/// "excl. VAT"; VAT is added where it applies (e.g. Finland 25.5 %; an EU company with a valid VAT id pays none, reverse charge).
/// </param>
public sealed record PlanPriceDto(
    PlanChoice Plan,
    decimal Price,
    string Period,
    decimal MonthlyEquivalent,
    int SavePercent,
    bool TaxInclusive = true);

/// <summary>The plan prices of one region and every plan's limits (<c>GET /api/v1/plans</c>).</summary>
/// <param name="Currency">ISO 4217 currency, e.g. <c>EUR</c>. Format the amounts with <c>Intl.NumberFormat</c>.</param>
/// <param name="Region">
/// The price list used: <c>bulgaria</c> or <c>europe</c>. A signed-in caller always gets their account's region (set at
/// registration); a guest gets the region of <c>country</c> when given, else of the request language (<c>bg</c> →
/// Bulgaria), else Europe.
/// </param>
/// <param name="PricesIncludeVat">
/// Always true: the <b>Pro and Premium</b> prices include VAT (show "incl. VAT"; the checkout charges exactly these amounts).
/// Business prices exclude VAT: read each price's <c>taxInclusive</c>.
/// </param>
/// <param name="TrialDays">The free trial of every paid plan, in days ("7 days free, then …").</param>
/// <param name="ProMonthly">The monthly Pro plan.</param>
/// <param name="ProYearly">The yearly Pro plan.</param>
/// <param name="PremiumMonthly">The monthly Premium plan.</param>
/// <param name="PremiumYearly">The yearly Premium plan.</param>
/// <param name="BusinessMonthly">The monthly Business plan, per kitchen (an onboarding fee is agreed and invoiced separately).</param>
/// <param name="BusinessYearly">The yearly Business plan, per kitchen.</param>
/// <param name="SnapFridgeAvailable">
/// True when Pro (and so Premium) includes SnapMyFridge today: the feature is on and open from Pro. False while it is off
/// or in a limited beta (<c>SnapFridge:MinLevel</c> above Pro): then do not list it as a plan benefit.
/// </param>
/// <param name="Limits">The limits of each plan (spins and SnapMyFridge photos per rolling 24 hours, saved items, extra fridges), so every benefit text reads its numbers from here.</param>
/// <param name="CheckoutEnabled">True when plans can be bought online (Subscribe → checkout); false keeps the "request a plan" flow.</param>
/// <param name="ShopTheForkEnabled">
/// True while "Shop the Fork" (the Smart Shopping Basket) is switched on for the caller: show its comparison row only then.
/// A signed-in caller gets their effective switch (the same value as <c>capabilities.smartBasketEnabled</c> on
/// <c>GET /me</c>: their company's override while active, else the global switch); a guest gets the global switch (the
/// Admin-saved switch, else <c>ShoppingBasket:Enabled</c>). Plan rules (Pro and above) apply on top.
/// </param>
public sealed record PlansResponse(
    string Currency,
    PriceRegion Region,
    bool PricesIncludeVat,
    int TrialDays,
    PlanPriceDto ProMonthly,
    PlanPriceDto ProYearly,
    PlanPriceDto PremiumMonthly,
    PlanPriceDto PremiumYearly,
    PlanPriceDto BusinessMonthly,
    PlanPriceDto BusinessYearly,
    bool SnapFridgeAvailable,
    PlansLimitsDto Limits,
    bool CheckoutEnabled,
    bool ShopTheForkEnabled);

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

/// <summary>The limits of the Free, Pro, Premium and Business plans (Admin and above are unlimited and not listed).</summary>
/// <param name="Free">A free account.</param>
/// <param name="Pro">Pro.</param>
/// <param name="Premium">Premium.</param>
/// <param name="Business">Business: each account (kitchen) of a Business organization, its company admin included.</param>
public sealed record PlansLimitsDto(PlanLimitsDto Free, PlanLimitsDto Pro, PlanLimitsDto Premium, PlanLimitsDto Business);

/// <summary>The input of <c>GET /api/v1/plans</c>.</summary>
/// <param name="Language">The language the request named (<c>?lang=</c>, then <c>Accept-Language</c>), or null when it named none.</param>
/// <param name="Country">
/// <c>?country=</c>: a two-letter country (the sign-up wizard's chosen country), or null. Honoured for guests only; a
/// signed-in caller always gets their account's region.
/// </param>
public sealed record GetPlansQuery(Language? Language, string? Country);

/// <summary>Rules for <see cref="GetPlansQuery"/>: <c>country</c> is null or two letters.</summary>
public sealed class GetPlansQueryValidator : AbstractValidator<GetPlansQuery>
{
    public GetPlansQueryValidator()
    {
        RuleFor(q => q.Country)
            .Matches(@"\A[A-Za-z]{2}\z")
            .WithMessage("'country' must be two letters (ISO 3166-1 alpha-2).")
            .When(q => q.Country is not null);
    }
}

/// <summary>Which price region a caller sees (the strict user rule of 2026-12-13, plan §3.3).</summary>
public static class PriceRegions
{
    /// <summary>
    /// The region of a <b>guest</b>: the region of <paramref name="country"/> when given (the sign-up wizard), else of the
    /// request <paramref name="language"/> (<c>bg</c> → Bulgaria), else <see cref="PlansOptions.DefaultRegion"/>. Never an
    /// IP lookup.
    /// </summary>
    public static PriceRegion ForGuest(PlansOptions options, Language? language, string? country)
    {
        ArgumentNullException.ThrowIfNull(options);
        return string.IsNullOrWhiteSpace(country) ? options.RegionForLanguage(language) : options.RegionForCountry(country);
    }

    /// <summary>A country entered for an account, trimmed and upper case; null when blank.</summary>
    public static string? NormalizeCountry(string? countryCode) =>
        string.IsNullOrWhiteSpace(countryCode) ? null : countryCode.Trim().ToUpperInvariant();

    /// <summary>The wire name of a region (<c>europe</c>, <c>bulgaria</c>), as in audit details.</summary>
    public static string WireName(this PriceRegion region) => region == PriceRegion.Bulgaria ? "bulgaria" : "europe";
}

/// <summary>
/// Use case: the plan prices of the caller's region and every plan's limits. The region: a signed-in caller's account
/// region (<c>ApplicationUser.PriceRegion</c>, set once at registration; <c>country</c> is then ignored), a guest's
/// <see cref="PriceRegions.ForGuest"/>. Prices are the configured list amounts (Pro / Premium gross, Business net) (<see cref="PlansOptions"/>); the yearly
/// saving is computed (<see cref="SavePercent"/>). Also whether the plans include SnapMyFridge today
/// (<see cref="SnapFridgeRules.AvailableToPro"/>), whether "Shop the Fork" is switched on for the caller
/// (<see cref="ShopTheForkForAsync"/>) and the limits of each plan (<see cref="PlanLimitsOptions"/>).
/// </summary>
public sealed class GetPlansHandler(
    PlansOptions options,
    ICurrentUser caller,
    IUserAccounts accounts,
    SnapFridgeOptions? snapFridge = null,
    PlanLimitsOptions? limits = null,
    Billing.BillingOptions? billing = null,
    IFeatureAvailability? features = null,
    ShoppingBasketOptions? shoppingBasket = null)
{
    public async Task<PlansResponse> HandleAsync(GetPlansQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var account = await CallerAccountAsync(cancellationToken);
        var region = RegionOf(query, account);
        var shopTheFork = await ShopTheForkForAsync(account, cancellationToken);
        return Compute(options, region, snapFridge, limits, billing, shopTheFork);
    }

    /// <summary>The region <see cref="HandleAsync"/> uses for the caller.</summary>
    public async Task<PriceRegion> RegionOfAsync(GetPlansQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return RegionOf(query, await CallerAccountAsync(cancellationToken));
    }

    /// <summary>
    /// Whether "Shop the Fork" (the Smart Shopping Basket) is switched on for the caller: a signed-in
    /// <paramref name="account"/> gets its effective switch (as <c>capabilities.smartBasketEnabled</c>), a guest (null)
    /// the global switch (Admin-saved, else <c>ShoppingBasket:Enabled</c>). Without <see cref="IFeatureAvailability"/>
    /// (unit hosts) the configuration value.
    /// </summary>
    private async Task<bool> ShopTheForkForAsync(UserAccount? account, CancellationToken cancellationToken)
    {
        if (features is null)
        {
            return shoppingBasket?.Enabled ?? false;
        }

        return account is not null
            ? await features.IsEnabledForAsync(FeatureKeys.SmartBasket, account.OrganizationId, account.OrganizationActive, cancellationToken)
            : (await features.GetGlobalAsync(FeatureKeys.SmartBasket, cancellationToken)).Enabled;
    }

    /// <summary>The signed-in caller's account, or null for a guest (or an account that no longer exists).</summary>
    private async Task<UserAccount?> CallerAccountAsync(CancellationToken cancellationToken) =>
        caller.IsAuthenticated && caller.UserId is { } userId
            ? await accounts.FindByIdAsync(userId, cancellationToken)
            : null;

    private PriceRegion RegionOf(GetPlansQuery query, UserAccount? account)
    {
        if (caller.IsAuthenticated && caller.UserId is not null)
        {
            return account?.PriceRegion ?? options.DefaultRegion;
        }

        return PriceRegions.ForGuest(options, query.Language, query.Country);
    }

    /// <summary>The response for <paramref name="region"/> (no caller involved).</summary>
    public static PlansResponse Compute(
        PlansOptions options,
        PriceRegion region,
        SnapFridgeOptions? snapFridge = null,
        PlanLimitsOptions? limits = null,
        Billing.BillingOptions? billing = null,
        bool shopTheForkEnabled = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        var snap = snapFridge ?? new SnapFridgeOptions();
        var planLimits = limits ?? new PlanLimitsOptions();
        var used = Enum.IsDefined(region) ? region : options.DefaultRegion;
        var prices = options.PricesFor(used);
        var (proMonthly, proYearly) = Tier(prices.Pro, PlanChoice.ProMonthly, PlanChoice.ProYearly);
        var (premiumMonthly, premiumYearly) = Tier(prices.Premium, PlanChoice.PremiumMonthly, PlanChoice.PremiumYearly);
        var (businessMonthly, businessYearly) = Tier(prices.Business, PlanChoice.BusinessMonthly, PlanChoice.BusinessYearly, taxInclusive: false);
        return new PlansResponse(
            options.Currency,
            used,
            PricesIncludeVat: true,
            Math.Max(0, options.TrialDays),
            proMonthly,
            proYearly,
            premiumMonthly,
            premiumYearly,
            businessMonthly,
            businessYearly,
            SnapFridgeRules.AvailableToPro(snap),
            new PlansLimitsDto(
                LimitsOf(EffectivePlan.Of(RoleLevel.User), planLimits, snap),
                LimitsOf(EffectivePlan.Of(RoleLevel.Pro), planLimits, snap),
                LimitsOf(EffectivePlan.Of(RoleLevel.Premium), planLimits, snap),
                LimitsOf(new EffectivePlan(RoleLevel.User, Business: true), planLimits, snap)),
            billing?.CheckoutEnabled ?? false,
            shopTheForkEnabled);
    }

    /// <summary>
    /// The yearly saving in whole percent: round((1 − yearly ÷ (12 × monthly)) × 100), half away from zero, on
    /// <see cref="decimal"/>, clamped to 0..100; 0 when the monthly price is not positive.
    /// </summary>
    public static int SavePercent(decimal monthly, decimal yearly)
    {
        if (monthly <= 0m)
        {
            return 0;
        }

        var percent = Math.Round((1m - (yearly / (12m * monthly))) * 100m, 0, MidpointRounding.AwayFromZero);
        return (int)Math.Clamp(percent, 0m, 100m);
    }

    private static PlanLimitsDto LimitsOf(EffectivePlan plan, PlanLimitsOptions limits, SnapFridgeOptions snap)
    {
        var tier = limits.For(plan);
        return new PlanLimitsDto(
            tier.RecipeSpins,
            tier.MenuSpins,
            tier.SavedRecipes,
            tier.SavedMenus,
            SnapFridgeRules.DailyLimitFor(plan, snap),
            tier.CustomMenus,
            tier.Cookbooks,
            tier.PlannerDaysAhead,
            tier.ExtraFridges);
    }

    private static (PlanPriceDto Monthly, PlanPriceDto Yearly) Tier(
        TierPrices? prices, PlanChoice monthlyPlan, PlanChoice yearlyPlan, bool taxInclusive = true)
    {
        var monthly = Round(prices?.Monthly ?? 0m);
        var yearly = Round(prices?.Yearly ?? 0m);
        return (
            new PlanPriceDto(monthlyPlan, monthly, "month", monthly, 0, taxInclusive),
            new PlanPriceDto(yearlyPlan, yearly, "year", Round(yearly / 12m), SavePercent(monthly, yearly), taxInclusive));
    }

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}

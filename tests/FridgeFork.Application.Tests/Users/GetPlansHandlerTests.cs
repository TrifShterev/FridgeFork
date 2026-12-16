using FridgeFork.Application.Billing;
using FridgeFork.Application.Common;
using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Users;

/// <summary>
/// <c>GET /plans</c> (plans + pricing round, 2026-12-13): the regional, VAT-inclusive prices, the computed yearly saving, the
/// region rules for guests and signed-in callers, the Business tier limits and the "Shop the Fork" switch.
/// </summary>
public sealed class GetPlansHandlerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static GetPlansHandler Guest(PlansOptions? options = null) =>
        new(options ?? new PlansOptions(), TestCaller.Guest, new FindOnlyAccounts());

    // ---------------------------------------------------------------- prices

    [Fact]
    public void TheEuropeDefaults_AreTheDocumentedGrossPrices()
    {
        var plans = GetPlansHandler.Compute(new PlansOptions(), PriceRegion.Europe);

        plans.Currency.ShouldBe("EUR");
        plans.Region.ShouldBe(PriceRegion.Europe);
        plans.PricesIncludeVat.ShouldBeTrue();
        plans.TrialDays.ShouldBe(7);
        plans.ProMonthly.ShouldBe(new PlanPriceDto(PlanChoice.ProMonthly, 4.99m, "month", 4.99m, 0));
        plans.ProYearly.ShouldBe(new PlanPriceDto(PlanChoice.ProYearly, 49.99m, "year", 4.17m, 17));
        plans.PremiumMonthly.ShouldBe(new PlanPriceDto(PlanChoice.PremiumMonthly, 8.99m, "month", 8.99m, 0));
        plans.PremiumYearly.ShouldBe(new PlanPriceDto(PlanChoice.PremiumYearly, 89.99m, "year", 7.50m, 17));
        plans.BusinessMonthly.ShouldBe(new PlanPriceDto(PlanChoice.BusinessMonthly, 99.99m, "month", 99.99m, 0, TaxInclusive: false));
        plans.BusinessYearly.ShouldBe(new PlanPriceDto(PlanChoice.BusinessYearly, 999m, "year", 83.25m, 17, TaxInclusive: false));
    }

    [Fact]
    public void OnlyBusiness_IsListedExcludingVat()
    {
        foreach (var region in new[] { PriceRegion.Europe, PriceRegion.Bulgaria })
        {
            var plans = GetPlansHandler.Compute(new PlansOptions(), region);

            new[] { plans.ProMonthly, plans.ProYearly, plans.PremiumMonthly, plans.PremiumYearly }.ShouldAllBe(p => p.TaxInclusive);
            new[] { plans.BusinessMonthly, plans.BusinessYearly }.ShouldAllBe(p => !p.TaxInclusive);
        }
    }

    [Fact]
    public void TheBulgariaDefaults_AreTheDocumentedGrossPrices()
    {
        var plans = GetPlansHandler.Compute(new PlansOptions(), PriceRegion.Bulgaria);

        plans.Region.ShouldBe(PriceRegion.Bulgaria);
        plans.ProMonthly.Price.ShouldBe(2.99m);
        plans.ProYearly.ShouldBe(new PlanPriceDto(PlanChoice.ProYearly, 29.99m, "year", 2.50m, 16));
        plans.PremiumMonthly.Price.ShouldBe(5.99m);
        plans.PremiumYearly.ShouldBe(new PlanPriceDto(PlanChoice.PremiumYearly, 59.99m, "year", 5.00m, 17));
        plans.BusinessMonthly.Price.ShouldBe(59.99m);
        plans.BusinessMonthly.TaxInclusive.ShouldBeFalse();
        plans.BusinessYearly.ShouldBe(new PlanPriceDto(PlanChoice.BusinessYearly, 599m, "year", 49.92m, 17, TaxInclusive: false));
    }

    [Theory]
    [InlineData(4.99, 49.99, 17)]
    [InlineData(2.99, 29.99, 16)]
    [InlineData(8.99, 89.99, 17)]
    [InlineData(99.99, 999, 17)]
    [InlineData(10, 120, 0)]      // twelve monthly payments: no saving
    [InlineData(10, 60, 50)]
    [InlineData(10, 130, 0)]      // dearer than 12 months: clamped to 0, never negative
    [InlineData(0, 49.99, 0)]     // no monthly price: 0, not a division by zero
    public void SavePercent_IsTheWholePercentOfTheYearlyAgainstTwelveMonths(double monthly, double yearly, int expected) =>
        GetPlansHandler.SavePercent((decimal)monthly, (decimal)yearly).ShouldBe(expected);

    [Fact]
    public void AConfiguredPriceList_IsFollowed_AndAmountsAreRoundedToCents()
    {
        var options = new PlansOptions
        {
            Regions = new RegionalPlanPrices
            {
                Europe = new PlanPriceList { Pro = new TierPrices { Monthly = 1.005m, Yearly = 10m } },
            },
        };

        var plans = GetPlansHandler.Compute(options, PriceRegion.Europe);

        plans.ProMonthly.Price.ShouldBe(1.01m);
        plans.ProYearly.Price.ShouldBe(10m);
        plans.ProYearly.MonthlyEquivalent.ShouldBe(0.83m);
    }

    [Fact]
    public void ACustomCurrencyAndTrialLength_ArePassedThrough_AndANegativeTrialIsZero()
    {
        GetPlansHandler.Compute(new PlansOptions { Currency = "BGN", TrialDays = 14 }, PriceRegion.Europe).ShouldSatisfyAllConditions(
            p => p.Currency.ShouldBe("BGN"),
            p => p.TrialDays.ShouldBe(14));
        GetPlansHandler.Compute(new PlansOptions { TrialDays = -3 }, PriceRegion.Europe).TrialDays.ShouldBe(0);
    }

    [Fact]
    public void AnUndefinedRegion_FallsBackToTheDefaultRegion() =>
        GetPlansHandler.Compute(new PlansOptions(), (PriceRegion)42).Region.ShouldBe(PriceRegion.Europe);

    [Fact]
    public void CheckoutEnabled_FollowsTheBillingOption()
    {
        GetPlansHandler.Compute(new PlansOptions(), PriceRegion.Europe).CheckoutEnabled.ShouldBeFalse();
        GetPlansHandler.Compute(new PlansOptions(), PriceRegion.Europe, billing: new BillingOptions { CheckoutEnabled = true }).CheckoutEnabled.ShouldBeTrue();
    }

    // ---------------------------------------------------------------- limits

    [Fact]
    public void TheBusinessLimits_AreUnlimited_WithAPlannerOf366Days()
    {
        var business = GetPlansHandler.Compute(new PlansOptions(), PriceRegion.Europe).Limits.Business;

        business.ShouldBe(new PlanLimitsDto(null, null, null, null, null, null, null, 366, null));
    }

    [Fact]
    public void TheProLimits_AreNineNineFortyNineFortyNineNineteenNineteenFourteenOne()
    {
        var pro = GetPlansHandler.Compute(new PlansOptions(), PriceRegion.Europe).Limits.Pro;

        pro.ShouldBe(new PlanLimitsDto(9, 9, 49, 49, 9, 19, 19, 14, 1));
    }

    // ---------------------------------------------------------------- Shop the Fork

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShopTheFork_PassesTheSwitchThrough(bool enabled) =>
        GetPlansHandler.Compute(new PlansOptions(), PriceRegion.Europe, shopTheForkEnabled: enabled).ShopTheForkEnabled.ShouldBe(enabled);

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task AGuest_GetsTheGlobalShopTheForkSwitch(bool global, bool expected)
    {
        var handler = new GetPlansHandler(new PlansOptions(), TestCaller.Guest, new FindOnlyAccounts(), features: new FakeFeatureAvailability(global));

        (await handler.HandleAsync(new GetPlansQuery(Language.En, null), Token)).ShopTheForkEnabled.ShouldBe(expected);
    }

    [Fact]
    public async Task ASignedInMemberOfAnActiveCompany_GetsTheCompanyOverride()
    {
        var org = Guid.NewGuid();
        var account = FindOnlyAccounts.Account(TestCaller.DefaultUserId, PriceRegion.Europe) with { OrganizationId = org, OrganizationActive = true };
        var handler = new GetPlansHandler(
            new PlansOptions(), TestCaller.At(RoleLevel.User), new FindOnlyAccounts(account), features: new FakeFeatureAvailability(global: false, companyOverride: true));

        (await handler.HandleAsync(new GetPlansQuery(Language.En, null), Token)).ShopTheForkEnabled.ShouldBeTrue();
    }

    [Fact]
    public async Task ADeactivatedCompanysOverride_IsIgnored()
    {
        var account = FindOnlyAccounts.Account(TestCaller.DefaultUserId, PriceRegion.Europe) with { OrganizationId = Guid.NewGuid(), OrganizationActive = false };
        var handler = new GetPlansHandler(
            new PlansOptions(), TestCaller.At(RoleLevel.User), new FindOnlyAccounts(account), features: new FakeFeatureAvailability(global: false, companyOverride: true));

        (await handler.HandleAsync(new GetPlansQuery(Language.En, null), Token)).ShopTheForkEnabled.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- the region rules (plan 3.3)

    [Theory]
    [InlineData("bg", null, PriceRegion.Bulgaria)]    // a guest in /bg
    [InlineData("en", null, PriceRegion.Europe)]
    [InlineData("fi", null, PriceRegion.Europe)]
    [InlineData(null, null, PriceRegion.Europe)]      // no language named: Europe
    [InlineData("en", "BG", PriceRegion.Bulgaria)]    // the sign-up wizard's country wins for a guest
    [InlineData("bg", "FI", PriceRegion.Europe)]
    [InlineData("bg", "bg", PriceRegion.Bulgaria)]    // the country is case-insensitive
    [InlineData(null, "DE", PriceRegion.Europe)]
    public async Task AGuest_GetsTheRegionOfTheCountry_ElseOfTheLanguage_ElseEurope(string? lang, string? country, PriceRegion expected)
    {
        Language? language = lang is null ? null : LanguageCodes.TryParse(lang, out var parsed) ? parsed : null;

        var plans = await Guest().HandleAsync(new GetPlansQuery(language, country), Token);

        plans.Region.ShouldBe(expected);
    }

    [Theory]
    [InlineData(PriceRegion.Bulgaria, "en", "FI", PriceRegion.Bulgaria)]   // a BG account: even with ?country=FI and lang en
    [InlineData(PriceRegion.Bulgaria, "fi", null, PriceRegion.Bulgaria)]
    [InlineData(PriceRegion.Europe, "bg", null, PriceRegion.Europe)]      // a Europe account browsing in /bg
    [InlineData(PriceRegion.Europe, "bg", "BG", PriceRegion.Europe)]
    public async Task ASignedInCaller_AlwaysGetsTheRegionOfTheirAccount(PriceRegion account, string lang, string? country, PriceRegion expected)
    {
        LanguageCodes.TryParse(lang, out var language);
        var handler = new GetPlansHandler(
            new PlansOptions(), TestCaller.At(RoleLevel.User), new FindOnlyAccounts(FindOnlyAccounts.Account(TestCaller.DefaultUserId, account)));

        var plans = await handler.HandleAsync(new GetPlansQuery(language, country), Token);

        plans.Region.ShouldBe(expected);
        plans.ProMonthly.Price.ShouldBe(expected == PriceRegion.Bulgaria ? 2.99m : 4.99m);
    }

    [Fact]
    public async Task ASignedInCaller_WhoseAccountIsGone_GetsTheDefaultRegion()
    {
        var handler = new GetPlansHandler(new PlansOptions(), TestCaller.At(RoleLevel.User), new FindOnlyAccounts());

        (await handler.HandleAsync(new GetPlansQuery(Language.Bg, null), Token)).Region.ShouldBe(PriceRegion.Europe);
    }

    [Theory]
    [InlineData("BG")]
    [InlineData("fi")]
    public void TheCountryQuery_AcceptsTwoLetters(string country) =>
        new GetPlansQueryValidator().Validate(new GetPlansQuery(null, country)).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData("")]
    [InlineData("B")]
    [InlineData("BGR")]
    [InlineData("B1")]
    [InlineData("zz-")]
    public void TheCountryQuery_RejectsAnythingElse(string country) =>
        new GetPlansQueryValidator().Validate(new GetPlansQuery(null, country)).IsValid.ShouldBeFalse();

    [Fact]
    public void NoCountry_IsValid() => new GetPlansQueryValidator().Validate(new GetPlansQuery(null, null)).IsValid.ShouldBeTrue();

    // ---------------------------------------------------------------- the country -> region mapping stored at registration

    [Theory]
    [InlineData("BG", PriceRegion.Bulgaria)]
    [InlineData("bg", PriceRegion.Bulgaria)]
    [InlineData(" BG ", PriceRegion.Bulgaria)]
    [InlineData("FI", PriceRegion.Europe)]
    [InlineData("RO", PriceRegion.Europe)]
    [InlineData("", PriceRegion.Europe)]
    [InlineData(null, PriceRegion.Europe)]
    public void RegionForCountry_OnlyBulgariaIsBulgaria(string? country, PriceRegion expected) =>
        new PlansOptions().RegionForCountry(country).ShouldBe(expected);

    [Fact]
    public void ACustomMapping_IsFollowed()
    {
        var options = new PlansOptions { RegionByCountry = new(StringComparer.OrdinalIgnoreCase) { ["RO"] = PriceRegion.Bulgaria }, DefaultRegion = PriceRegion.Europe };

        options.RegionForCountry("RO").ShouldBe(PriceRegion.Bulgaria);
        options.RegionForCountry("BG").ShouldBe(PriceRegion.Europe);
    }

    [Theory]
    [InlineData("bg", " BG ")]
    [InlineData("fi", "FI")]
    public void NormalizeCountry_TrimsAndUpperCases(string input, string expected) =>
        PriceRegions.NormalizeCountry(" " + input + " ").ShouldBe(expected.Trim());

    [Fact]
    public void NormalizeCountry_BlankIsNull()
    {
        PriceRegions.NormalizeCountry(null).ShouldBeNull();
        PriceRegions.NormalizeCountry("  ").ShouldBeNull();
    }

    [Fact]
    public void TheWireNameOfARegion_IsLowerCase()
    {
        PriceRegion.Bulgaria.WireName().ShouldBe("bulgaria");
        PriceRegion.Europe.WireName().ShouldBe("europe");
    }

}

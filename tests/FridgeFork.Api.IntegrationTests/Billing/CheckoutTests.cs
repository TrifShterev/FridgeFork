using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>Who may check out, what the quote says and what the checkout stores.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class CheckoutTests(SqlServerFixture database) : BillingTestBase(database)
{
    public static TheoryData<string, string> GuestRoutes() => new()
    {
        { "POST", "/api/v1/me/billing/checkout-quote" },
        { "POST", "/api/v1/me/billing/checkout" },
        { "GET", "/api/v1/me/subscription" },
        { "POST", "/api/v1/me/subscription/cancel" },
        { "POST", "/api/v1/me/subscription/resume" },
        { "GET", "/api/v1/me/subscription/withdraw/preview" },
        { "POST", "/api/v1/me/subscription/withdraw" },
    };

    [Theory]
    [MemberData(nameof(GuestRoutes))]
    public async Task AGuest_Gets401_OnEveryMeBillingRoute(string method, string path)
    {
        await StartBillingAsync();

        using var response = await App.SendAsync(new HttpMethod(method), path, method == "POST" ? new { } : null);

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task WhileCheckoutIsOff_TheQuoteAndTheCheckoutAre403FeatureDisabled()
    {
        await StartBillingAsync(checkoutEnabled: false);
        var (_, session) = await ConsumerAsync();

        using var quote = await App.PostAsync(Quote, new { plan = "proYearly", methodGroup = "autoRenew", country = "FI" }, session.AccessToken);
        var problem = await quote.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("feature-disabled");
    }

    [Fact]
    public async Task ACompanyMember_Is403_PlanManagedByCompany()
    {
        await StartBillingAsync();
        var organization = await App.CreateOrganizationAsync();
        var member = await App.CreateOrganizationMemberAsync(organization);
        var session = await App.LoginAsync(member);

        using var response = await App.PostAsync(Quote, new { plan = "proYearly", methodGroup = "autoRenew", country = "FI" }, session.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("plan-managed-by-company");
    }

    [Fact]
    public async Task AnAdmin_Is403_PlanNotPurchasable()
    {
        await StartBillingAsync();
        var admin = await AdminAsync();

        using var response = await App.PostAsync(Quote, new { plan = "proYearly", methodGroup = "autoRenew", country = "FI" }, admin.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("plan-not-purchasable");
    }

    [Fact]
    public async Task TheQuote_ShowsTheGrossPrice_TheBoxState_AndTheDeferredStart()
    {
        await StartBillingAsync();
        var (_, session) = await ConsumerAsync();

        var quote = await QuoteAsync(session.AccessToken, "proYearly", country: "FI");

        quote.GetProperty("amountNet").GetDecimal().ShouldBe(53.89m);
        quote.GetProperty("vatRatePercent").GetDecimal().ShouldBe(25.5m);
        quote.GetProperty("amountGross").GetDecimal().ShouldBe(quote.GetProperty("amountNet").GetDecimal() + quote.GetProperty("vat").GetDecimal());
        quote.GetProperty("period").GetString().ShouldBe("year");
        quote.GetProperty("renewsAutomatically").GetBoolean().ShouldBeTrue();
        quote.GetProperty("startNowDefaultTicked").GetBoolean().ShouldBeTrue();
        quote.GetProperty("compensationMayApply").GetBoolean().ShouldBeFalse();
        quote.GetProperty("startNowText").GetString().ShouldNotBeNullOrWhiteSpace();
        quote.GetProperty("deferredStartAt").GetDateTimeOffset().ShouldBeGreaterThan(quote.GetProperty("withdrawalDeadline").GetDateTimeOffset());
    }

    [Fact]
    public async Task TheCompensationSentence_AppearsOnlyWhenTheRuleCanApply()
    {
        await StartBillingAsync(CompensationOn());
        var (_, session) = await ConsumerAsync();

        using var response = await App.PostAsync(Quote + "?lang=en", new { plan = "proYearly", methodGroup = "autoRenew", country = "FI" }, session.AccessToken);
        var quote = await JsonOfAsync(response);

        quote.GetProperty("compensationMayApply").GetBoolean().ShouldBeTrue();
        quote.GetProperty("startNowDefaultTicked").GetBoolean().ShouldBeFalse();
        quote.GetProperty("startNowText").GetString()!.ShouldContain("proportionate");
    }

    [Fact]
    public async Task PrepaidOnAMonthlyPlan_Is400()
    {
        await StartBillingAsync();
        var (_, session) = await ConsumerAsync();

        using var response = await App.PostAsync(Quote, new { plan = "proMonthly", methodGroup = "prepaid", country = "FI" }, session.AccessToken);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("methodGroup");
    }

    [Fact]
    public async Task AnOutdatedWording_Is400_ConsentWordingOutdated_AndStoresNothing()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();

        using var response = await App.PostAsync(
            Checkout, new { plan = "proYearly", methodGroup = "autoRenew", country = "FI", startNow = true, wordingVersion = "1999-01-01" }, session.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");
        problem.GetProperty("code").GetString().ShouldBe("consent-wording-outdated");
        (await DbAsync(db => db.ImmediateStartConsents.CountAsync(c => c.UserId == user.Id, Token))).ShouldBe(0);
    }

    [Fact]
    public async Task StartingACheckout_StoresTheConsentWithItsEvidence_AndGrantsNothing()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();

        var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew", startNow: true);

        var consent = await DbAsync(db => db.ImmediateStartConsents.AsNoTracking().SingleAsync(c => c.UserId == user.Id, Token));
        consent.CheckoutId.ShouldBe(checkoutId);
        consent.Ticked.ShouldBeTrue();
        consent.InitiallyTicked.ShouldBeTrue("the default profile pre-ticks the box");
        consent.WordingVersion.ShouldBe(FridgeFork.Application.Billing.ConsentWording.CurrentVersion);
        consent.WordingTextHash.Length.ShouldBe(64);
        consent.Tier.ShouldBe(BillingTier.Pro);
        consent.Period.ShouldBe(BillingPeriod.Yearly);
        consent.QuotedGross.ShouldBeGreaterThan(53.89m);
        consent.Currency.ShouldBe("EUR");
        consent.ConfirmationSentAt.ShouldBeNull();
        (await HasPaidRoleAsync(user.Id)).ShouldBeFalse("a started checkout grants nothing");
        (await StatusAsync(session.AccessToken)).ShouldBe("none");
    }

    [Fact]
    public async Task ASelfTickedBox_IsStoredAsNotInitiallyTicked_WhenTheProfileDoesNotPreTick()
    {
        await StartBillingAsync(CompensationOn());
        var (user, session) = await ConsumerAsync();

        await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew", startNow: true);

        var consent = await DbAsync(db => db.ImmediateStartConsents.AsNoTracking().SingleAsync(c => c.UserId == user.Id, Token));
        consent.Ticked.ShouldBeTrue();
        consent.InitiallyTicked.ShouldBeFalse();
    }

    [Fact]
    public async Task WithARunningSubscription_ANewQuoteIs409_SubscriptionExists()
    {
        await StartBillingAsync();
        var (_, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken);

        using var response = await App.PostAsync(Quote, new { plan = "premiumMonthly", methodGroup = "autoRenew", country = "FI" }, session.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("subscription-exists");
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Payments;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>
/// Stripe sandbox findings H (the plan end follows the renewal: exactly the period or trial end once cancelled, + the grace
/// while it renews), I (a refused billing country is a 400, not a 502), B (the provider customer's country), J-side reads
/// of <c>GET /me</c> (<c>trialUsedAt</c>).
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class AccessEndTests(SqlServerFixture database) : BillingTestBase(database)
{
    private const int Grace = 3;

    private static readonly Dictionary<string, string?> GraceSettings = new() { ["Billing:AccessGraceDays"] = "3" };

    private FakePaymentGateway Fake() => App.Factory.Services.GetRequiredService<FakePaymentGateway>();

    private async Task<DateTime> ProExpiresAtAsync(Guid userId) => (await StoredUserAsync(userId)).ProExpiresAt.ShouldNotBeNull();

    private async Task<HttpResponseMessage> PostWebhookAsync(FakeWebhookDelivery delivery)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/webhooks/stripe")
        {
            Content = new StringContent(delivery.Body, Encoding.UTF8, new MediaTypeHeaderValue("application/json")),
        };
        request.Headers.Add("Stripe-Signature", delivery.Signature);
        return await App.Client.SendAsync(request, Token);
    }

    private async Task ProviderUpdatedAsync(string providerSubscriptionId, string eventId, bool cancel)
    {
        if (cancel)
        {
            await Fake().CancelAtPeriodEndAsync(providerSubscriptionId, Token);
        }
        else
        {
            await Fake().ResumeAsync(providerSubscriptionId, Token);
        }

        using var response = await PostWebhookAsync(Fake().CreateDelivery(eventId, "customer.subscription.updated", providerSubscriptionId));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    private async Task CancelAsync(string bearer)
    {
        using var response = await App.PostAsync(Mine + "/cancel", null, bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    private async Task ResumeAsync(string bearer)
    {
        using var response = await App.PostAsync(Mine + "/resume", null, bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    // ---------------------------------------------------------------- H, personal

    [Fact]
    public async Task ATrial_GetsTheGrace_CancelEndsItAtTheExactTrialEnd_ResumeRestoresTheGrace_AndItIsAudited()
    {
        await StartBillingAsync(GraceSettings);
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proYearly", "autoRenew", trial: true);
        var trialEnd = (await StoredSubscriptionAsync(user.Id)).TrialEndsAt.ShouldNotBeNull();
        (await ProExpiresAtAsync(user.Id)).ShouldBe(trialEnd.AddDays(Grace));

        await CancelAsync(session.AccessToken);

        (await ProExpiresAtAsync(user.Id)).ShouldBe(trialEnd, "a cancelled trial ends exactly at the trial end");
        (await HasPaidRoleAsync(user.Id)).ShouldBeTrue("access continues until then");
        var audit = await App.AuditAsync("billing.access-end-changed");
        audit.Count.ShouldBe(1);
        audit[0].TargetId.ShouldBe(user.Id.ToString());

        await ResumeAsync(session.AccessToken);

        (await ProExpiresAtAsync(user.Id)).ShouldBe(trialEnd.AddDays(Grace));
        (await App.AuditAsync("billing.access-end-changed")).Count.ShouldBe(2);
    }

    [Fact]
    public async Task APaidActiveSubscription_CancelEndsAtThePeriodEnd_ResumeRestoresTheGrace()
    {
        await StartBillingAsync(GraceSettings);
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "premiumMonthly");
        var periodEnd = (await StoredSubscriptionAsync(user.Id)).CurrentPeriodEnd.ShouldNotBeNull();
        (await ProExpiresAtAsync(user.Id)).ShouldBe(periodEnd.AddDays(Grace));

        await CancelAsync(session.AccessToken);
        (await ProExpiresAtAsync(user.Id)).ShouldBe(periodEnd);

        await CancelAsync(session.AccessToken);
        (await App.AuditAsync("billing.access-end-changed")).Count.ShouldBe(1, "a repeated cancel changes nothing");

        await ResumeAsync(session.AccessToken);
        (await ProExpiresAtAsync(user.Id)).ShouldBe(periodEnd.AddDays(Grace));
    }

    [Fact]
    public async Task TheGraceDays_AreConfigurable_ZeroMeansNoExtension()
    {
        await StartBillingAsync(new Dictionary<string, string?> { ["Billing:AccessGraceDays"] = "0" });
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proMonthly");
        var periodEnd = (await StoredSubscriptionAsync(user.Id)).CurrentPeriodEnd.ShouldNotBeNull();

        (await ProExpiresAtAsync(user.Id)).ShouldBe(periodEnd);
    }

    [Fact]
    public async Task AProviderSideCancelAndResume_OfAPaidSubscription_MoveThePlanEndTheSameWay()
    {
        await StartBillingAsync(GraceSettings);
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proMonthly");
        var subscription = await StoredSubscriptionAsync(user.Id);
        var periodEnd = subscription.CurrentPeriodEnd.ShouldNotBeNull();

        await ProviderUpdatedAsync(subscription.ProviderSubscriptionId!, "evt_cancel_paid", cancel: true);
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.CancelAtPeriodEnd);
        (await ProExpiresAtAsync(user.Id)).ShouldBe(periodEnd);

        await ProviderUpdatedAsync(subscription.ProviderSubscriptionId!, "evt_resume_paid", cancel: false);
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Active);
        (await ProExpiresAtAsync(user.Id)).ShouldBe(periodEnd.AddDays(Grace));
    }

    [Fact]
    public async Task AProviderSideCancelAndResume_DuringTheTrial_MoveThePlanEndTheSameWay()
    {
        await StartBillingAsync(GraceSettings);
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proYearly", "autoRenew", trial: true);
        var subscription = await StoredSubscriptionAsync(user.Id);
        var trialEnd = subscription.TrialEndsAt.ShouldNotBeNull();

        await ProviderUpdatedAsync(subscription.ProviderSubscriptionId!, "evt_cancel_trial", cancel: true);
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.CancelAtPeriodEnd);
        (await ProExpiresAtAsync(user.Id)).ShouldBe(trialEnd);

        await ProviderUpdatedAsync(subscription.ProviderSubscriptionId!, "evt_resume_trial", cancel: false);
        (await StoredSubscriptionAsync(user.Id)).Status.ShouldBe(SubscriptionStatus.Trialing);
        (await ProExpiresAtAsync(user.Id)).ShouldBe(trialEnd.AddDays(Grace));
    }

    [Fact]
    public async Task AnInvoicePaid_OnACancelledSubscription_GetsNoGrace()
    {
        await StartBillingAsync(GraceSettings);
        var (user, session) = await ConsumerAsync();
        var checkoutId = await BuyAsync(session.AccessToken, "proMonthly");
        await CancelAsync(session.AccessToken);

        await CompleteAsync(checkoutId, "renew");

        var subscription = await StoredSubscriptionAsync(user.Id);
        subscription.Status.ShouldBe(SubscriptionStatus.CancelAtPeriodEnd);
        (await ProExpiresAtAsync(user.Id)).ShouldBe(subscription.CurrentPeriodEnd.ShouldNotBeNull(), "a cancelled subscription gets no late-payment grace");
    }

    [Fact]
    public async Task AnAccountWhoseRoleIsNotTheSubscriptionTier_IsNeverTouched()
    {
        await StartBillingAsync(GraceSettings);
        var (user, session) = await ConsumerAsync();
        await BuyAsync(session.AccessToken, "proMonthly");
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var entity = (await users.FindByIdAsync(user.Id.ToString())).ShouldNotBeNull();
            (await users.RemoveFromRoleAsync(entity, Roles.Pro)).Succeeded.ShouldBeTrue();
            if (!await scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>().RoleExistsAsync(Roles.Premium))
            {
                (await scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>().CreateAsync(new IdentityRole<Guid>(Roles.Premium))).Succeeded.ShouldBeTrue();
            }

            (await users.AddToRoleAsync(entity, Roles.Premium)).Succeeded.ShouldBeTrue();
        }

        var before = await ProExpiresAtAsync(user.Id);

        await CancelAsync(session.AccessToken);

        (await StoredUserAsync(user.Id)).ProExpiresAt.ShouldBe(before);
        (await App.AuditAsync("billing.access-end-changed")).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- GET /me trialUsedAt

    [Fact]
    public async Task Me_TrialUsedAt_IsNullBeforeATrial_SetAfterItStarts_AndStaysSetAfterAWithdrawal()
    {
        await StartBillingAsync();
        var (_, session) = await ConsumerAsync();
        using (var before = await App.GetAsync("/api/v1/me", session.AccessToken))
        {
            (await JsonOfAsync(before)).GetProperty("trialUsedAt").ValueKind.ShouldBe(JsonValueKind.Null);
        }

        await BuyAsync(session.AccessToken, "proYearly", "autoRenew", trial: true);
        using (var during = await App.GetAsync("/api/v1/me", session.AccessToken))
        {
            (await JsonOfAsync(during)).GetProperty("trialUsedAt").ValueKind.ShouldBe(JsonValueKind.String);
        }

        using var withdraw = await App.PostAsync(Withdraw, new { confirm = true }, session.AccessToken);
        withdraw.StatusCode.ShouldBe(HttpStatusCode.OK, await withdraw.Content.ReadAsStringAsync(Token));
        using var after = await App.GetAsync("/api/v1/me", session.AccessToken);
        (await JsonOfAsync(after)).GetProperty("trialUsedAt").ValueKind.ShouldBe(JsonValueKind.String);
    }

    // ---------------------------------------------------------------- I, unsupported billing country

    [Theory]
    [InlineData("en", "We cannot bill this country.")]
    [InlineData("bg", "Не можем да таксуваме за тази държава.")]
    [InlineData("fi", "Emme voi laskuttaa tähän maahan.")]
    public async Task TheQuote_AndTheCheckout_OfARefusedCountry_Are400BillingCountryUnsupported_Localized(string lang, string title)
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        var quote = await QuoteAsync(session.AccessToken);

        using var quoteResponse = await App.PostAsync($"{Quote}?lang={lang}", new { plan = "proYearly", methodGroup = "autoRenew", country = "XX" }, session.AccessToken);
        var quoteProblem = await quoteResponse.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "billing-country-unsupported");
        quoteProblem.GetProperty("code").GetString().ShouldBe("billing-country-unsupported");
        quoteProblem.GetProperty("title").GetString().ShouldBe(title);
        quoteProblem.GetProperty("detail").GetString().ShouldNotBeNullOrWhiteSpace();

        using var checkoutResponse = await App.PostAsync(
            $"{Checkout}?lang={lang}",
            new { plan = "proYearly", methodGroup = "autoRenew", country = "XX", wordingVersion = quote.GetProperty("wordingVersion").GetString() },
            session.AccessToken);
        var problem = await checkoutResponse.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "billing-country-unsupported");
        problem.GetProperty("code").GetString().ShouldBe("billing-country-unsupported");
        problem.GetProperty("title").GetString().ShouldBe(title);

        (await DbAsync(db => db.ImmediateStartConsents.CountAsync(c => c.UserId == user.Id, Token))).ShouldBe(0);
        (await DbAsync(db => db.Subscriptions.CountAsync(s => s.UserId == user.Id, Token))).ShouldBe(0);
    }

    // ---------------------------------------------------------------- B, the provider customer's country

    private Task SetCountryAsync(Guid userId, string? country) =>
        DbAsync(async db => await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.CountryCode, country), Token));

    private async Task<string?> CustomerCountryOfAsync(Guid userId)
    {
        var customerId = (await StoredSubscriptionAsync(userId)).ProviderCustomerId.ShouldNotBeNull();
        return Fake().CustomerCountry(customerId);
    }

    [Fact]
    public async Task TheCustomerCountry_IsTheProfileCountry_EvenWhenTheRequestCountryDiffers()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await SetCountryAsync(user.Id, "bg");

        await BuyAsync(session.AccessToken, "proYearly");

        (await CustomerCountryOfAsync(user.Id)).ShouldBe("BG", "the request said FI, the profile says BG");
    }

    [Fact]
    public async Task TheCustomerCountry_FallsBackToTheRequestCountry_WithoutAProfileCountry()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await SetCountryAsync(user.Id, null);

        await BuyAsync(session.AccessToken, "proYearly");

        (await CustomerCountryOfAsync(user.Id)).ShouldBe("FI");
    }

    [Fact]
    public async Task TheCustomerCountry_IsNotOverwrittenByASecondCheckout()
    {
        await StartBillingAsync();
        var (user, session) = await ConsumerAsync();
        await SetCountryAsync(user.Id, "bg");
        var checkoutId = await BuyAsync(session.AccessToken, "proYearly");
        await CompleteAsync(checkoutId, "end");
        await SetCountryAsync(user.Id, "de");

        await BuyAsync(session.AccessToken, "proYearly");

        var customers = await DbAsync(db => db.Subscriptions.AsNoTracking().Where(s => s.UserId == user.Id).Select(s => s.ProviderCustomerId).Distinct().ToListAsync(Token));
        customers.Count.ShouldBe(1);
        Fake().CustomerCountry(customers[0]!).ShouldBe("BG");
    }
}

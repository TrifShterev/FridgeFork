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

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// Stripe sandbox findings for the per-kitchen Business plan: H (the access end follows the renewal), B (the organization
/// customer's country) and J (<c>trialEndsAt</c> only while the trial runs, <c>reverseCharge</c> after a VAT-free invoice).
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class BusinessBillingDetailsTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    private const int Grace = 3;

    private static readonly Dictionary<string, string?> Billing = new()
    {
        ["App:PublicWebBaseUrl"] = "https://fridgefork.test",
        ["Billing:CheckoutEnabled"] = "true",
        ["Billing:AccessGraceDays"] = "3",
    };

    private static string Business(Guid id, string suffix = "") => $"{OrganizationsUrl}/{id}/business{suffix}";

    private FakePaymentGateway Fake() => App.Factory.Services.GetRequiredService<FakePaymentGateway>();

    private async Task<string> SuperAdminTokenAsync()
    {
        var user = await App.CreateUserAsync(Roles.Admin);
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
            {
                (await roles.CreateAsync(new IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
            }

            (await users.AddToRoleAsync((await users.FindByIdAsync(user.Id.ToString())).ShouldNotBeNull(), Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        }

        return (await App.LoginAdminAsync(user)).AccessToken;
    }

    private async Task<(Tenant Tenant, string SuperAdmin)> StartAsync()
    {
        var tenant = await StartTenantAsync(Billing);
        return (tenant, await SuperAdminTokenAsync());
    }

    private async Task<string> SubscribeAsync(Tenant tenant, string superAdmin, string outcome = "paid")
    {
        using var send = await SendAsync(HttpMethod.Post, Business(tenant.OrganizationId, "-checkout"), superAdmin, new { kitchens = 3, period = "monthly" });
        var url = (await JsonOkAsync(send)).GetProperty("checkoutUrl").GetString()!;
        using var follow = await App.SendAsync(HttpMethod.Get, new Uri(url).PathAndQuery);
        follow.StatusCode.ShouldBe(HttpStatusCode.Redirect, await follow.Content.ReadAsStringAsync(Token));
        var sessionId = System.Web.HttpUtility.ParseQueryString(new Uri(follow.Headers.Location!.ToString()).Query)["session_id"]!;
        await CompleteAsync(sessionId, outcome);
        return sessionId;
    }

    private async Task CompleteAsync(string sessionId, string outcome)
    {
        using var complete = await App.PostAsync($"/api/v1/billing/fake/checkout/{sessionId}/complete", new { outcome });
        await JsonOkAsync(complete);
    }

    private Task<Subscription> StoredAsync(Guid organizationId) =>
        WithDbAsync(db => db.Subscriptions.AsNoTracking().SingleAsync(s => s.OrganizationId == organizationId, Token));

    private Task<DateTime> ExpiresAsync(Guid organizationId) =>
        WithDbAsync(async db => (await db.Organizations.AsNoTracking().Where(o => o.Id == organizationId).Select(o => o.BusinessExpiresAt).SingleAsync(Token)).ShouldNotBeNull());

    private async Task CancelAsync(Tenant tenant, string superAdmin)
    {
        using var cancel = await SendAsync(HttpMethod.Post, Business(tenant.OrganizationId, "-cancel"), superAdmin, new { });
        await JsonOkAsync(cancel);
    }

    private async Task ProviderResumeAsync(string providerSubscriptionId, string eventId)
    {
        await Fake().ResumeAsync(providerSubscriptionId, Token);
        var delivery = Fake().CreateDelivery(eventId, "customer.subscription.updated", providerSubscriptionId);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/webhooks/stripe")
        {
            Content = new StringContent(delivery.Body, Encoding.UTF8, new MediaTypeHeaderValue("application/json")),
        };
        request.Headers.Add("Stripe-Signature", delivery.Signature);
        using var response = await App.Client.SendAsync(request, Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    // ---------------------------------------------------------------- H

    [Fact]
    public async Task CancelDuringTheTrial_EndsBusinessAccessAtTheExactTrialEnd_AndAProviderResumeRestoresTheGrace()
    {
        var (tenant, superAdmin) = await StartAsync();
        await SubscribeAsync(tenant, superAdmin);
        var subscription = await StoredAsync(tenant.OrganizationId);
        var trialEnd = subscription.TrialEndsAt.ShouldNotBeNull();
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(trialEnd.AddDays(Grace));

        await CancelAsync(tenant, superAdmin);
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(trialEnd);

        await ProviderResumeAsync(subscription.ProviderSubscriptionId!, "evt_biz_resume_trial");
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(trialEnd.AddDays(Grace));
    }

    [Fact]
    public async Task CancelWhileActive_EndsBusinessAccessAtTheExactPeriodEnd_AndAProviderResumeRestoresTheGrace()
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = await SubscribeAsync(tenant, superAdmin);
        await CompleteAsync(sessionId, "trialEnd");
        var subscription = await StoredAsync(tenant.OrganizationId);
        subscription.Status.ShouldBe(SubscriptionStatus.Active);
        var periodEnd = subscription.CurrentPeriodEnd.ShouldNotBeNull();
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(periodEnd.AddDays(Grace));

        await CancelAsync(tenant, superAdmin);
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(periodEnd);

        await ProviderResumeAsync(subscription.ProviderSubscriptionId!, "evt_biz_resume_active");
        (await ExpiresAsync(tenant.OrganizationId)).ShouldBe(periodEnd.AddDays(Grace));
    }

    // ---------------------------------------------------------------- J

    [Fact]
    public async Task TrialEndsAt_IsSetWhileTrialing_AndWhenCancelledInTheTrial_ButNullOnceActive()
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = await SubscribeAsync(tenant, superAdmin);

        using (var trialing = await GetAsync($"{CompanyUrl}/business", tenant.AdminSession.AccessToken))
        {
            var json = await JsonOkAsync(trialing);
            json.GetProperty("status").GetString().ShouldBe("trialing");
            json.GetProperty("trialEndsAt").ValueKind.ShouldBe(JsonValueKind.String);
        }

        await CancelAsync(tenant, superAdmin);
        using (var cancelled = await GetAsync(Business(tenant.OrganizationId), superAdmin))
        {
            var json = await JsonOkAsync(cancelled);
            json.GetProperty("status").GetString().ShouldBe("cancelAtPeriodEnd");
            json.GetProperty("trialEndsAt").ValueKind.ShouldBe(JsonValueKind.String);
        }

        await ProviderResumeAsync((await StoredAsync(tenant.OrganizationId)).ProviderSubscriptionId!, "evt_biz_resume_j");
        await CompleteAsync(sessionId, "trialEnd");
        using var active = await GetAsync($"{CompanyUrl}/business", tenant.AdminSession.AccessToken);
        var activeJson = await JsonOkAsync(active);
        activeJson.GetProperty("status").GetString().ShouldBe("active");
        activeJson.GetProperty("trialEndsAt").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Theory]
    [InlineData("FI", false)]
    [InlineData("US", true)]
    public async Task ReverseCharge_IsFalseBeforeTheFirstPaidInvoice_AndFollowsTheVatOfTheLatestPaidInvoice(string country, bool reverseCharge)
    {
        var (tenant, superAdmin) = await StartAsync();
        await WithDbAsync(async db => await db.Organizations.Where(o => o.Id == tenant.OrganizationId).ExecuteUpdateAsync(s => s.SetProperty(o => o.CountryCode, country), Token));
        var sessionId = await SubscribeAsync(tenant, superAdmin);

        using (var trialing = await GetAsync($"{CompanyUrl}/business", tenant.AdminSession.AccessToken))
        {
            (await JsonOkAsync(trialing)).GetProperty("reverseCharge").GetBoolean().ShouldBeFalse("nothing was billed yet");
        }

        await CompleteAsync(sessionId, "trialEnd");

        using var billed = await GetAsync($"{CompanyUrl}/business", tenant.AdminSession.AccessToken);
        (await JsonOkAsync(billed)).GetProperty("reverseCharge").GetBoolean().ShouldBe(reverseCharge);
    }

    // ---------------------------------------------------------------- B

    private async Task<string?> CustomerCountryAsync(Guid organizationId) =>
        Fake().CustomerCountry((await StoredAsync(organizationId)).ProviderCustomerId.ShouldNotBeNull());

    [Fact]
    public async Task TheBusinessCustomerCountry_IsTheOrganizationCountry()
    {
        var (tenant, superAdmin) = await StartAsync();
        await WithDbAsync(async db =>
        {
            await db.Organizations.Where(o => o.Id == tenant.OrganizationId).ExecuteUpdateAsync(s => s.SetProperty(o => o.CountryCode, "de"), Token);
            await db.Users.Where(u => u.Id == tenant.Admin.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.CountryCode, "bg"), Token);
            return 0;
        });

        await SubscribeAsync(tenant, superAdmin);

        (await CustomerCountryAsync(tenant.OrganizationId)).ShouldBe("DE");
    }

    [Fact]
    public async Task TheBusinessCustomerCountry_FallsBackToTheCompanyAdminsProfileCountry()
    {
        var (tenant, superAdmin) = await StartAsync();
        await WithDbAsync(async db =>
        {
            await db.Organizations.Where(o => o.Id == tenant.OrganizationId).ExecuteUpdateAsync(s => s.SetProperty(o => o.CountryCode, (string?)null), Token);
            await db.Users.Where(u => u.Id == tenant.Admin.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.CountryCode, "bg"), Token);
            return 0;
        });

        await SubscribeAsync(tenant, superAdmin);

        (await CustomerCountryAsync(tenant.OrganizationId)).ShouldBe("BG");
    }
}

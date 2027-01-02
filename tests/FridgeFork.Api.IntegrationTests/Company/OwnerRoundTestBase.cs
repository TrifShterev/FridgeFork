using System.Net;
using System.Text;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Billing;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Payments;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>The shared plumbing of the Owner, VAT number and cancelled-Business tests: Business checkout on the fake provider.</summary>
public abstract class OwnerRoundTestBase(SqlServerFixture database) : CompanyApiTestBase(database)
{
    protected const string Webhook = "/api/v1/billing/webhooks/stripe";

    /// <summary>Breaks one call of the payment gateway while armed.</summary>
    protected Fault GatewayFault { get; } = new();

    protected FakePaymentGateway Fake => App.Factory.Services.GetRequiredService<FakePaymentGateway>();

    protected static string Business(Guid id, string suffix = "") => $"{OrganizationsUrl}/{id}/business{suffix}";

    protected static string OwnerUrl(Guid organizationId, Guid userId) => $"{OrganizationsUrl}/{organizationId}/company-admins/{userId}";

    protected async Task<(Tenant Tenant, string SuperAdmin)> StartAsync(string? country = null)
    {
        await StartAsync(
            ShoppingSeed.SeedAsync,
            new Dictionary<string, string?>
            {
                ["App:PublicWebBaseUrl"] = "https://fridgefork.test",
                ["Billing:CheckoutEnabled"] = "true",
            },
            services =>
            {
                services.RemoveAll<IPaymentGateway>();
                services.AddSingleton<IPaymentGateway>(provider => ArmedProxy.Wrap<IPaymentGateway>(provider.GetRequiredService<FakePaymentGateway>(), GatewayFault));
            });
        var tenant = await NewTenantAsync();
        if (country is not null)
        {
            await DbAsync(db => db.Organizations.Where(o => o.Id == tenant.OrganizationId).ExecuteUpdateAsync(s => s.SetProperty(o => o.CountryCode, country), Token));
        }

        return (tenant, (await SuperAdminAsync()).AccessToken);
    }

    protected async Task<T> DbAsync<T>(Func<FridgeForkDbContext, Task<T>> work)
    {
        await using var db = Database.CreateDbContext();
        return await work(db);
    }

    /// <summary>Sends the Business link and returns its path and query.</summary>
    protected async Task<string> SendLinkAsync(Guid organizationId, string superAdmin, int kitchens = 3)
    {
        using var send = await SendAsync(HttpMethod.Post, Business(organizationId, "-checkout"), superAdmin, new { kitchens, period = "monthly" });
        return new Uri((await JsonOkAsync(send)).GetProperty("checkoutUrl").GetString()!).PathAndQuery;
    }

    /// <summary>Follows a link and returns where the browser goes.</summary>
    protected async Task<string> FollowAsync(string link)
    {
        using var follow = await App.SendAsync(HttpMethod.Get, link);
        follow.StatusCode.ShouldBe(HttpStatusCode.Redirect, await follow.Content.ReadAsStringAsync(Token));
        return follow.Headers.Location!.ToString();
    }

    protected static string SessionIdOf(string location)
    {
        location.ShouldContain("business=started");
        return System.Web.HttpUtility.ParseQueryString(new Uri(location).Query)["session_id"]!;
    }

    protected async Task CompleteAsync(string sessionId, string outcome = "paid", string? vatNumber = null)
    {
        using var response = await App.PostAsync($"/api/v1/billing/fake/checkout/{sessionId}/complete", new { outcome, vatNumber });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    protected async Task<string> SubscribeAsync(Guid organizationId, string superAdmin, string? vatNumber = null)
    {
        var sessionId = SessionIdOf(await FollowAsync(await SendLinkAsync(organizationId, superAdmin)));
        await CompleteAsync(sessionId, vatNumber: vatNumber);
        return sessionId;
    }

    protected async Task<(HttpStatusCode Status, string Body)> DeliverAsync(FakeWebhookDelivery delivery)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Webhook)
        {
            Content = new StringContent(delivery.Body, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Stripe-Signature", delivery.Signature);
        using var response = await App.Client.SendAsync(request, Token);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Token));
    }

    protected Task<List<Subscription>> RowsAsync(Guid organizationId) =>
        DbAsync(db => db.Subscriptions.AsNoTracking().Where(s => s.OrganizationId == organizationId).ToListAsync(Token));

    protected async Task<Subscription> RowAsync(Guid organizationId) => (await RowsAsync(organizationId)).ShouldHaveSingleItem();

    protected Task<ApplicationUser> UserAsync(Guid id) => DbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == id, Token));

    protected Task<bool> IsOwnerAsync(Guid userId) => HasRoleAsync(userId, Roles.CompanyAdmin);

    protected async Task<bool> HasRoleAsync(Guid userId, string role)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.IsInRoleAsync((await users.FindByIdAsync(userId.ToString())).ShouldNotBeNull(), role);
    }

    protected Task SetCreatedByAsync(Guid userId, Guid creator) =>
        DbAsync(db => db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.CreatedBy, creator), Token));

    protected Task<HttpResponseMessage> AssignAsync(string bearer, Guid organizationId, Guid userId, int userLimit = 10, Guid? replace = null) =>
        SendAsync(HttpMethod.Put, OwnerUrl(organizationId, userId), bearer, new { userLimit, replaceUserId = replace });

    protected async Task<JsonElement> AssignOkAsync(string bearer, Guid organizationId, Guid userId, int userLimit = 10, Guid? replace = null)
    {
        using var response = await AssignAsync(bearer, organizationId, userId, userLimit, replace);
        return await JsonOkAsync(response);
    }

    protected Task<HttpResponseMessage> RevokeAsync(string bearer, Guid organizationId, Guid userId) =>
        SendAsync(HttpMethod.Delete, OwnerUrl(organizationId, userId), bearer);

    protected IEnumerable<string> SubjectsTo(string email) =>
        App.Emails.Sent.Where(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase)).Select(m => m.Subject);
}

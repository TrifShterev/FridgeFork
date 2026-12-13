using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>
/// Shared set-up of the subscription billing tests: the API over a reset database with checkout enabled and the Fake payment
/// gateway (signed webhooks go through <c>POST /billing/fake/checkout/{id}/complete</c>, which uses the real webhook handler),
/// plus helpers to quote, buy, complete, read the subscription and inspect roles and rows.
/// </summary>
public abstract class BillingTestBase(SqlServerFixture database) : DatabaseTest(database)
{
    protected const string Quote = "/api/v1/me/billing/checkout-quote";
    protected const string Checkout = "/api/v1/me/billing/checkout";
    protected const string Mine = "/api/v1/me/subscription";
    protected const string Withdraw = "/api/v1/me/subscription/withdraw";

    protected static CancellationToken Token => TestContext.Current.CancellationToken;

    protected Task StartBillingAsync(IReadOnlyDictionary<string, string?>? extra = null, bool checkoutEnabled = true, Action<IServiceCollection>? configureServices = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["App:PublicWebBaseUrl"] = "https://fridgefork.test",
            ["Billing:CheckoutEnabled"] = checkoutEnabled ? "true" : "false",
        };
        foreach (var (key, value) in extra ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        return StartAsync(settings: settings, configureServices: configureServices);
    }

    /// <summary>Settings that turn the proportionate compensation on for a self-ticked, approved consent.</summary>
    protected static Dictionary<string, string?> CompensationOn() => new()
    {
        ["Billing:Withdrawal:ProportionateCompensationEnabled"] = "true",
        ["Billing:Withdrawal:ApprovedConsentWordingVersions:0"] = FridgeFork.Application.Billing.ConsentWording.CurrentVersion,
    };

    protected async Task<(TestUser User, ApiSession Session)> ConsumerAsync()
    {
        var user = await App.CreateUserAsync(Roles.User, enrolled: false);
        return (user, await App.LoginAsync(user));
    }

    protected async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(expected, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    protected async Task<JsonElement> QuoteAsync(string bearer, string plan = "proYearly", string group = "autoRenew", string country = "FI")
    {
        using var response = await App.PostAsync(Quote, new { plan, methodGroup = group, country }, bearer);
        return await JsonOfAsync(response);
    }

    /// <summary>
    /// Quotes, then starts the checkout with the quoted wording; returns the checkout id. Since the trials every first purchase gets
    /// a free trial; most billing tests are about paid subscriptions, so <paramref name="trial"/> defaults to false: the account is
    /// marked as having used its trial first (<c>TrialUsedAt</c>), and the purchase is charged at once as before. Trial tests pass true.
    /// </summary>
    protected async Task<string> StartCheckoutAsync(string bearer, string plan, string group, bool trial = false, string country = "FI")
    {
        if (!trial)
        {
            await MarkTrialUsedAsync(bearer);
        }

        var quote = await QuoteAsync(bearer, plan, group, country);
        using var response = await App.PostAsync(
            Checkout,
            new { plan, methodGroup = group, country, wordingVersion = quote.GetProperty("wordingVersion").GetString() },
            bearer);
        var json = await JsonOfAsync(response);
        return json.GetProperty("checkoutId").GetString()!;
    }

    /// <summary>Sets <c>TrialUsedAt</c> of the bearer's account, so its next checkout has no free trial.</summary>
    protected async Task MarkTrialUsedAsync(string bearer)
    {
        using var me = await App.GetAsync("/api/v1/me", bearer);
        var id = (await JsonOfAsync(me)).GetProperty("id").GetGuid();
        var now = App.Clock.GetUtcNow().UtcDateTime;
        await DbAsync(async db => await db.Users.Where(u => u.Id == id && u.TrialUsedAt == null).ExecuteUpdateAsync(s => s.SetProperty(u => u.TrialUsedAt, now), Token));
    }

    protected async Task<JsonElement> CompleteAsync(string checkoutId, string outcome = "paid")
    {
        using var response = await App.PostAsync($"/api/v1/billing/fake/checkout/{checkoutId}/complete", new { outcome });
        return await JsonOfAsync(response);
    }

    /// <summary>Start + paid. Returns the checkout id.</summary>
    protected async Task<string> BuyAsync(string bearer, string plan = "proYearly", string group = "autoRenew", bool trial = false)
    {
        var id = await StartCheckoutAsync(bearer, plan, group, trial);
        await CompleteAsync(id);
        return id;
    }

    protected async Task<JsonElement> SubscriptionOfAsync(string bearer)
    {
        using var response = await App.GetAsync(Mine, bearer);
        return await JsonOfAsync(response);
    }

    protected async Task<string> StatusAsync(string bearer)
    {
        var json = await SubscriptionOfAsync(bearer);
        return json.GetProperty("subscription").ValueKind == JsonValueKind.Null ? "none" : json.GetProperty("subscription").GetProperty("status").GetString()!;
    }

    /// <summary>What the web app does after a purchase: POST /auth/refresh, so the access token carries the new plan.</summary>
    protected async Task<string> RefreshedTokenAsync(ApiSession session)
    {
        using var response = await App.RefreshAsync(session.RefreshToken);
        return (await JsonOfAsync(response)).GetProperty("accessToken").GetString()!;
    }

    protected async Task<string[]> RolesOfAsync(Guid userId)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(userId.ToString())).ShouldNotBeNull();
        return [.. await users.GetRolesAsync(user)];
    }

    protected async Task<bool> HasPaidRoleAsync(Guid userId)
    {
        var roles = await RolesOfAsync(userId);
        return roles.Contains(Roles.Pro) || roles.Contains(Roles.Premium);
    }

    protected Task<T> DbAsync<T>(Func<FridgeForkDbContext, Task<T>> work) => WithDb(work);

    private async Task<T> WithDb<T>(Func<FridgeForkDbContext, Task<T>> work)
    {
        await using var db = Database.CreateDbContext();
        return await work(db);
    }

    protected Task<Subscription> StoredSubscriptionAsync(Guid userId) =>
        DbAsync(db => db.Subscriptions.AsNoTracking().SingleAsync(s => s.UserId == userId, Token));

    protected Task<ApplicationUser> StoredUserAsync(Guid userId) =>
        DbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == userId, Token));

    protected Task<List<Refund>> RefundsAsync(Guid subscriptionId) =>
        DbAsync(db => db.Refunds.AsNoTracking().Where(r => db.SubscriptionPayments.Any(p => p.Id == r.PaymentId && p.SubscriptionId == subscriptionId)).ToListAsync(Token));

    protected IEnumerable<string> MailTo(string email) =>
        App.Emails.Sent.Where(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase)).Select(m => m.Subject + "\n" + m.TextBody);

    /// <summary>An Admin (second factor done); the account is below it so it is within reach.</summary>
    protected async Task<ApiSession> AdminAsync()
    {
        var admin = await App.CreateUserAsync(Roles.Admin);
        return await App.LoginAdminAsync(admin);
    }
}

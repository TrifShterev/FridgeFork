using System.Net;
using System.Text.RegularExpressions;
using FridgeFork.Api.IntegrationTests.Company;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>What the link host tests share: the two base URLs and the API links found in a mail.</summary>
internal static partial class LinkHosts
{
    public const string Web = "https://fridgefork.test";
    public const string Api = "https://api.fridgefork.test";

    [GeneratedRegex(@"(?<host>https?://[^/\s]+)/api/v1/billing/(?<endpoint>renew|business-checkout)\?token=")]
    private static partial Regex ApiLink();

    /// <summary>The host of the one <paramref name="endpoint"/> link in <paramref name="text"/>.</summary>
    public static string HostOf(string text, string endpoint) =>
        ApiLink().Matches(text).Where(m => m.Groups["endpoint"].Value == endpoint)
            .ShouldHaveSingleItem(text).Groups["host"].Value;
}

/// <summary>The renewal and pay links open the API, so they use <c>App:PublicApiBaseUrl</c> when it is set.</summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class RenewLinkHostTests(SqlServerFixture database) : BillingTestBase(database)
{
    private static Dictionary<string, string?> Settings(bool apiUrl)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Billing:Jobs:Enabled"] = "true",
            ["Billing:RenewalReminders:Enabled"] = "true",
        };
        if (apiUrl)
        {
            settings["App:PublicApiBaseUrl"] = LinkHosts.Api;
        }

        return settings;
    }

    private async Task RunBillingJobAsync()
    {
        using var response = await App.SendAsync(
            HttpMethod.Post, "/api/v1/ops/jobs/billing", headers: new Dictionary<string, string> { ["X-Ops-Key"] = DbApiFactory.OpsKey });
        await JsonOfAsync(response);
    }

    [Theory]
    [InlineData(true, LinkHosts.Api)]
    [InlineData(false, LinkHosts.Web)]
    public async Task TheRenewalReminderLink_UsesTheApiHost_ElseTheWebHost(bool apiUrl, string expected)
    {
        await StartBillingAsync(Settings(apiUrl));
        var user = await App.CreateUserAsync(Roles.User, enrolled: false);
        await PrepaidSeed.AddYearAsync(
            Database, user.Id, BillingTier.Pro, SubscriptionStatus.Active, App.Clock.GetUtcNow().UtcDateTime.AddYears(-1).AddDays(10));

        await RunBillingJobAsync();

        var mail = MailTo(user.Email).ShouldHaveSingleItem();
        LinkHosts.HostOf(mail, "renew").ShouldBe(expected, mail);
    }

    [Theory]
    [InlineData(true, LinkHosts.Api)]
    [InlineData(false, LinkHosts.Web)]
    public async Task TheTrialPayLink_UsesTheApiHost_ElseTheWebHost(bool apiUrl, string expected)
    {
        await StartBillingAsync(Settings(apiUrl));
        var (user, session) = await ConsumerAsync();
        await StartCheckoutAsync(session.AccessToken, "proYearly", "prepaid", trial: true);
        App.Clock.Advance(TimeSpan.FromDays(4) + TimeSpan.FromHours(1));

        await RunBillingJobAsync();

        // Two e-mails carry the link: the confirmation (sent at once) and the day-4 reminder.
        var mails = MailTo(user.Email).Where(m => m.Contains("/api/v1/billing/renew", StringComparison.Ordinal)).ToList();
        mails.Count.ShouldBe(2);
        foreach (var mail in mails)
        {
            LinkHosts.HostOf(mail, "renew").ShouldBe(expected, mail);
        }
    }

    [Theory]
    [InlineData("renew", "/en/account?tab=plan")]
    [InlineData("business-checkout", "/en/company?business=")]
    public async Task Guard_AFailedLink_StillSendsTheBrowserToTheWebApp(string endpoint, string page)
    {
        await StartBillingAsync(Settings(apiUrl: true));

        using var response = await App.GetAsync($"/api/v1/billing/{endpoint}?token=nonsense&lang=en", headers: new Dictionary<string, string> { ["Accept-Language"] = "en" });

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location!.ToString().ShouldStartWith(LinkHosts.Web + page);
    }
}

/// <summary>The Business checkout e-mail's link opens the API, so it uses <c>App:PublicApiBaseUrl</c> when it is set.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class BusinessCheckoutLinkHostTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    [Theory]
    [InlineData(true, LinkHosts.Api)]
    [InlineData(false, LinkHosts.Web)]
    public async Task TheBusinessCheckoutLink_UsesTheApiHost_ElseTheWebHost(bool apiUrl, string expected)
    {
        var settings = new Dictionary<string, string?>
        {
            ["App:PublicWebBaseUrl"] = LinkHosts.Web,
            ["Billing:CheckoutEnabled"] = "true",
        };
        if (apiUrl)
        {
            settings["App:PublicApiBaseUrl"] = LinkHosts.Api;
        }

        var tenant = await StartTenantAsync(settings);
        var admin = await App.CreateUserAsync(Roles.Admin);
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
            {
                (await roles.CreateAsync(new IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
            }

            var entity = (await users.FindByIdAsync(admin.Id.ToString())).ShouldNotBeNull();
            (await users.AddToRoleAsync(entity, Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        }

        var superAdmin = (await App.LoginAdminAsync(admin)).AccessToken;

        using var send = await SendAsync(
            HttpMethod.Post, $"{OrganizationsUrl}/{tenant.OrganizationId}/business-checkout", superAdmin, new { kitchens = 2, period = "monthly" });
        var link = await JsonOkAsync(send);

        var mail = App.Emails.Sent.Where(m => string.Equals(m.To, tenant.Admin.Email, StringComparison.OrdinalIgnoreCase)
            && m.TextBody.Contains("/api/v1/billing/business-checkout", StringComparison.Ordinal)).ShouldHaveSingleItem();
        LinkHosts.HostOf(mail.TextBody, "business-checkout").ShouldBe(expected, mail.TextBody);
        link.GetProperty("checkoutUrl").GetString()!.ShouldStartWith(expected + "/api/v1/billing/business-checkout?token=");
    }
}

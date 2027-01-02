using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Organizations;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// The per-kitchen Business plan (plans + pricing update, plan 3.4 to 3.7): the SuperAdmin's checkout link, the provider
/// webhook syncing the organization (plan, kitchens, expiry; never the user limit), the members' Business access, kitchens changes,
/// cancel, the company admin's own read, and the consumer self-service that never applies to a company subscription.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class BusinessPlanTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    private static readonly Dictionary<string, string?> Billing = new()
    {
        ["App:PublicWebBaseUrl"] = "https://fridgefork.test",
        ["Billing:CheckoutEnabled"] = "true",
    };

    private static string Business(Guid id, string suffix = "") => $"{OrganizationsUrl}/{id}/business{suffix}";

    /// <summary>An Admin who also holds the SuperAdmin role (second factor done) or just an Admin.</summary>
    private async Task<string> AdminSessionAsync(bool superAdmin)
    {
        var user = await App.CreateUserAsync(Roles.Admin);
        if (superAdmin)
        {
            await using var scope = App.Factory.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
            {
                (await roles.CreateAsync(new IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
            }

            var entity = (await users.FindByIdAsync(user.Id.ToString())).ShouldNotBeNull();
            (await users.AddToRoleAsync(entity, Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        }

        return (await App.LoginAdminAsync(user)).AccessToken;
    }

    private async Task<(Tenant Tenant, string SuperAdmin)> StartAsync()
    {
        var tenant = await StartTenantAsync(Billing);
        var superAdmin = await AdminSessionAsync(true);
        return (tenant, superAdmin);
    }

    /// <summary>Sends the link, follows it, completes the fake checkout. Returns the provider session id.</summary>
    private async Task<string> SubscribeAsync(Tenant tenant, string superAdmin, int kitchens = 3, string period = "monthly", string outcome = "paid")
    {
        using var send = await SendAsync(HttpMethod.Post, Business(tenant.OrganizationId, "-checkout"), superAdmin, new { kitchens, period });
        var link = await JsonOkAsync(send);
        var url = link.GetProperty("checkoutUrl").GetString()!;
        using var follow = await App.SendAsync(HttpMethod.Get, new Uri(url).PathAndQuery);
        follow.StatusCode.ShouldBe(HttpStatusCode.Redirect, await follow.Content.ReadAsStringAsync(Token));
        var location = follow.Headers.Location!.ToString();
        location.ShouldContain("business=started");
        var sessionId = System.Web.HttpUtility.ParseQueryString(new Uri(location).Query)["session_id"]!;
        using var complete = await App.PostAsync($"/api/v1/billing/fake/checkout/{sessionId}/complete", new { outcome });
        await JsonOkAsync(complete);
        return sessionId;
    }

    private async Task<JsonElement> CapabilitiesOfAsync(string bearer)
    {
        using var response = await GetAsync("/api/v1/me", bearer);
        return (await JsonOkAsync(response)).GetProperty("capabilities");
    }

    // ---------------------------------------------------------------- the link

    [Fact]
    public async Task OnlyASuperAdmin_SendsTheBusinessLink()
    {
        var (tenant, _) = await StartAsync();
        var admin = await AdminSessionAsync(false);

        await AssertForbiddenAsync(await SendAsync(HttpMethod.Post, Business(tenant.OrganizationId, "-checkout"), admin, new { kitchens = 3, period = "monthly" }));
        await AssertForbiddenAsync(await SendAsync(HttpMethod.Post, Business(tenant.OrganizationId, "-checkout"), tenant.AdminSession.AccessToken, new { kitchens = 3, period = "monthly" }));
        (await SendAsync(HttpMethod.Post, Business(tenant.OrganizationId, "-checkout"), null, new { kitchens = 3, period = "monthly" })).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(501)]
    public async Task TheKitchens_MustBeBetween1And500(int kitchens)
    {
        var (tenant, superAdmin) = await StartAsync();

        using var response = await SendAsync(HttpMethod.Post, Business(tenant.OrganizationId, "-checkout"), superAdmin, new { kitchens, period = "monthly" });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("kitchens");
    }

    [Fact]
    public async Task TheLink_IsEmailedToTheCompanyAdmin_WithTheRegionPrice()
    {
        var (tenant, superAdmin) = await StartAsync();

        using var response = await SendAsync(HttpMethod.Post, Business(tenant.OrganizationId, "-checkout"), superAdmin, new { kitchens = 3, period = "monthly" });
        var link = await JsonOkAsync(response);

        link.GetProperty("emailSent").GetBoolean().ShouldBeTrue();
        link.GetProperty("region").GetString().ShouldBe("europe");
        link.GetProperty("unitNet").GetDecimal().ShouldBe(99.99m);
        link.TryGetProperty("unitGross", out _).ShouldBeFalse();
        link.GetProperty("trialDays").GetInt32().ShouldBe(7);
        var mail = App.Emails.Sent.Single(m => string.Equals(m.To, tenant.Admin.Email, StringComparison.OrdinalIgnoreCase) && m.Subject.Contains("Business", StringComparison.Ordinal));
        mail.TextBody.ShouldContain("excl. VAT", Case.Insensitive, "Business is listed without VAT");
        mail.TextBody.ShouldNotContain("incl. VAT", Case.Insensitive);
    }

    [Fact]
    public async Task AnInvalidToken_RedirectsToTheCompanyPage_WithAReason()
    {
        await StartAsync();

        using var response = await App.SendAsync(HttpMethod.Get, "/api/v1/billing/business-checkout?token=garbage");

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location!.ToString().ShouldContain("business=invalid");
    }

    // ---------------------------------------------------------------- the webhook and the members

    [Fact]
    public async Task ThePaidCheckout_SyncsTheOrganization_GivesAMemberBusinessAccess_AndKeepsTheUserLimit()
    {
        var (tenant, superAdmin) = await StartAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        (await CapabilitiesOfAsync(member.Session.AccessToken)).GetProperty("savedRecipeLimit").GetInt32().ShouldBe(1, "a plain member before Business");
        var limitBefore = (await WithDbAsync(db => db.Users.AsNoTracking().Where(u => u.Id == tenant.Admin.Id).Select(u => u.CompanyUserLimit).SingleAsync(Token)));

        await SubscribeAsync(tenant, superAdmin, kitchens: 3);

        var organization = await WithDbAsync(db => db.Organizations.AsNoTracking().SingleAsync(o => o.Id == tenant.OrganizationId, Token));
        organization.Plan.ShouldBe(OrganizationPlan.Business);
        organization.BusinessKitchens.ShouldBe(3);
        organization.BusinessExpiresAt.ShouldNotBeNull();
        var caps = await CapabilitiesOfAsync(member.Session.AccessToken);
        caps.GetProperty("savedRecipeLimit").ValueKind.ShouldBe(JsonValueKind.Null, "unlimited past 49");
        caps.GetProperty("recipeSpinLimit").ValueKind.ShouldBe(JsonValueKind.Null);
        caps.GetProperty("plannerDaysAhead").GetInt32().ShouldBe(366);
        (await WithDbAsync(db => db.Users.AsNoTracking().Where(u => u.Id == tenant.Admin.Id).Select(u => u.CompanyUserLimit).SingleAsync(Token))).ShouldBe(limitBefore, "paid kitchens are not user seats");
    }

    [Fact]
    public async Task AnExpiredBusinessOrganization_GivesNoBusinessAccess()
    {
        var (tenant, superAdmin) = await StartAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        await SubscribeAsync(tenant, superAdmin);
        await WithDbAsync(async db =>
        {
            await db.Organizations.Where(o => o.Id == tenant.OrganizationId).ExecuteUpdateAsync(s => s.SetProperty(o => o.BusinessExpiresAt, DateTime.UtcNow.AddDays(-1)), Token);
            return 0;
        });

        var caps = await CapabilitiesOfAsync(member.Session.AccessToken);

        caps.GetProperty("savedRecipeLimit").GetInt32().ShouldBe(1);
        caps.GetProperty("plannerDaysAhead").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task ADeactivatedBusinessOrganization_GivesNoBusinessAccess()
    {
        var (tenant, superAdmin) = await StartAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        await SubscribeAsync(tenant, superAdmin);
        await WithDbAsync(async db =>
        {
            await db.Organizations.Where(o => o.Id == tenant.OrganizationId).ExecuteUpdateAsync(s => s.SetProperty(o => o.DeactivatedAt, DateTime.UtcNow), Token);
            return 0;
        });

        (await CapabilitiesOfAsync(member.Session.AccessToken)).GetProperty("savedRecipeLimit").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task ASecondLink_WhileOneSubscriptionRuns_Is409()
    {
        var (tenant, superAdmin) = await StartAsync();
        await SubscribeAsync(tenant, superAdmin);

        await AssertConflictAsync(
            await SendAsync(HttpMethod.Post, Business(tenant.OrganizationId, "-checkout"), superAdmin, new { kitchens = 2, period = "monthly" }),
            "business-subscription-exists");
    }

    // ---------------------------------------------------------------- kitchens, cancel, reads

    [Theory]
    [InlineData(3, 5)]
    [InlineData(5, 2)]
    public async Task TheKitchens_CanBeChangedUpAndDown_AndTheUserLimitStays(int bought, int changed)
    {
        var (tenant, superAdmin) = await StartAsync();
        var limitBefore = (await WithDbAsync(db => db.Users.AsNoTracking().Where(u => u.Id == tenant.Admin.Id).Select(u => u.CompanyUserLimit).SingleAsync(Token)));
        await SubscribeAsync(tenant, superAdmin, kitchens: bought);

        using var response = await SendAsync(HttpMethod.Put, Business(tenant.OrganizationId, "-kitchens"), superAdmin, new { kitchens = changed });

        (await JsonOkAsync(response)).GetProperty("kitchens").GetInt32().ShouldBe(changed);
        (await WithDbAsync(db => db.Organizations.AsNoTracking().Where(o => o.Id == tenant.OrganizationId).Select(o => o.BusinessKitchens).SingleAsync(Token))).ShouldBe(changed);
        (await WithDbAsync(db => db.Users.AsNoTracking().Where(u => u.Id == tenant.Admin.Id).Select(u => u.CompanyUserLimit).SingleAsync(Token))).ShouldBe(limitBefore, "only a SuperAdmin sets the user limit");
    }

    [Fact]
    public async Task Cancel_KeepsAccessToThePeriodEnd_AndTheCompanyAdminSeesIt()
    {
        var (tenant, superAdmin) = await StartAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        await SubscribeAsync(tenant, superAdmin);

        using var cancel = await SendAsync(HttpMethod.Post, Business(tenant.OrganizationId, "-cancel"), superAdmin, new { });
        (await JsonOkAsync(cancel)).GetProperty("cancelAtPeriodEnd").GetBoolean().ShouldBeTrue();

        using var mine = await GetAsync($"{CompanyUrl}/business", tenant.AdminSession.AccessToken);
        var json = await JsonOkAsync(mine);
        json.GetProperty("cancelAtPeriodEnd").GetBoolean().ShouldBeTrue();
        json.GetProperty("active").GetBoolean().ShouldBeTrue();
        (await CapabilitiesOfAsync(member.Session.AccessToken)).GetProperty("savedRecipeLimit").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task TheCompanyBusinessRead_IsPrivateToTheOwnOrganization()
    {
        var (tenant, superAdmin) = await StartAsync();
        var other = await NewTenantAsync("Other Co");
        await SubscribeAsync(tenant, superAdmin);

        using var mine = await GetAsync($"{CompanyUrl}/business", tenant.AdminSession.AccessToken);
        using var theirs = await GetAsync($"{CompanyUrl}/business", other.AdminSession.AccessToken);
        var member = await MemberAsync(tenant.OrganizationId);
        using var asMember = await GetAsync($"{CompanyUrl}/business", member.Session.AccessToken);
        using var guest = await GetAsync($"{CompanyUrl}/business", null);

        (await JsonOkAsync(mine)).GetProperty("organizationId").GetGuid().ShouldBe(tenant.OrganizationId);
        var foreign = await JsonOkAsync(theirs);
        foreign.GetProperty("organizationId").GetGuid().ShouldBe(other.OrganizationId, "always the caller's own organization, never an id from the client");
        foreign.GetProperty("plan").GetString().ShouldNotBe("business");
        asMember.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task TheAdminBusinessRead_IsSuperAdminOnly()
    {
        var (tenant, _) = await StartAsync();

        await AssertForbiddenAsync(await GetAsync(Business(tenant.OrganizationId), tenant.AdminSession.AccessToken));
        await AssertForbiddenAsync(await GetAsync(Business(tenant.OrganizationId), await AdminSessionAsync(false)));
    }

    [Fact]
    public async Task TheCompanyAdmin_CannotUseTheConsumerSelfService_ForTheBusinessSubscription()
    {
        var (tenant, superAdmin) = await StartAsync();
        await SubscribeAsync(tenant, superAdmin);

        using var cancel = await App.PostAsync("/api/v1/me/subscription/cancel", new { }, tenant.AdminSession.AccessToken);
        using var withdraw = await App.PostAsync("/api/v1/me/subscription/withdraw", new { confirm = true }, tenant.AdminSession.AccessToken);

        foreach (var response in new[] { cancel, withdraw })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync(Token));
            (await TestApp.JsonAsync(response)).GetProperty("code").GetString().ShouldBe("organization-subscription");
        }
    }
}

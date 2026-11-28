using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// Creating and revoking a company admin (SuperAdmin only), and what the account is: signs in without TOTP, never passes an
/// Admin policy, loses the tools at once when revoked, keeps the CompanyAdmin role through a plan change, and cannot be managed
/// by an Admin. Also the self-service blocks (plan, delete) and the capabilities on <c>GET /me</c>.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class CompanyAdminProvisioningTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    private const string Password = "Company-Admin-Passw0rd!";

    private async Task<(Guid UserId, string Email, JsonOrg Org)> CreateCompanyAdminAsync(string superAdminBearer, Guid organizationId, string? email = null, int userLimit = 5)
    {
        email ??= $"ca-{Guid.NewGuid():N}@example.test";
        using var response = await App.PostAsync(
            $"{OrganizationsUrl}/{organizationId}/company-admins",
            new { email, displayName = "Company Boss", password = Password, userLimit },
            superAdminBearer);
        var json = await JsonOkAsync(response, HttpStatusCode.Created);
        return (json.GetProperty("id").GetGuid(), email, new JsonOrg(json));
    }

    private sealed record JsonOrg(System.Text.Json.JsonElement Json);

    private async Task<ApiSession> SignInAsync(string email)
    {
        using var response = await App.LoginRawAsync(email, Password);
        var json = await JsonOkAsync(response);
        json.GetProperty("status").GetString().ShouldBe("signedIn");
        var cookie = TestApp.RefreshCookieOf(response).ShouldNotBeNull();
        return new ApiSession(json.GetProperty("session").GetProperty("accessToken").GetString()!, cookie.Value, Guid.Empty);
    }

    [Fact]
    public async Task TheCreatedAccount_IsAPremiumCompanyAdmin_WithAConfirmedEmail_AndAnAuditRowWithoutSecrets()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var organizationId = await App.CreateOrganizationAsync("E2E Company");

        var (userId, email, created) = await CreateCompanyAdminAsync(superAdmin.AccessToken, organizationId);

        created.Json.GetProperty("isCompanyAdmin").GetBoolean().ShouldBeTrue();
        created.Json.GetProperty("organizationId").GetGuid().ShouldBe(organizationId);
        created.Json.GetProperty("organizationName").GetString().ShouldBe("E2E Company");
        created.Json.GetProperty("roleLevel").GetString().ShouldBe("premium");
        created.Json.TryGetProperty("password", out _).ShouldBeFalse();
        var audit = (await AuditDetailsAsync("company-admins.create")).ShouldHaveSingleItem();
        audit.Row.ActorId.ShouldBe(superAdmin.UserId);
        audit.Row.TargetId.ShouldBe(userId.ToString());
        audit.Details.GetProperty("userLimit").GetInt32().ShouldBe(5);
        audit.Row.DetailsJson.ShouldNotBeNull().ShouldNotContain(Password);
        audit.Row.DetailsJson.ShouldNotContain(email);
    }

    [Fact]
    public async Task ACompanyAdmin_SignsInWithoutTotp_AndSeesTheCompanyCapabilitiesOnMe()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var organizationId = await App.CreateOrganizationAsync("E2E Company");
        var (_, email, _) = await CreateCompanyAdminAsync(superAdmin.AccessToken, organizationId);
        await App.RecordConsentsAsync((await IdOfAsync(email)));

        var session = await SignInAsync(email);

        var me = await JsonOkAsync(await GetAsync("/api/v1/me", session.AccessToken));
        var capabilities = me.GetProperty("capabilities");
        capabilities.GetProperty("canManageCompanyUsers").GetBoolean().ShouldBeTrue();
        capabilities.GetProperty("canModerateCompanyRecipes").GetBoolean().ShouldBeTrue();
        capabilities.GetProperty("canManageOrganizations").GetBoolean().ShouldBeFalse();
        capabilities.GetProperty("canManageUsers").GetBoolean().ShouldBeFalse();
        var company = me.GetProperty("company");
        company.GetProperty("organizationId").GetGuid().ShouldBe(organizationId);
        company.GetProperty("isCompanyAdmin").GetBoolean().ShouldBeTrue();
        company.GetProperty("isActive").GetBoolean().ShouldBeTrue();
        me.GetProperty("roleLevel").GetString().ShouldBe("premium");
    }

    private async Task<Guid> IdOfAsync(string email)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return (await users.FindByEmailAsync(email)).ShouldNotBeNull().Id;
    }

    [Fact]
    public async Task ACompanyAdmin_NeverPassesAnAdminPolicy()
    {
        var tenant = await StartTenantAsync();
        var token = tenant.AdminSession.AccessToken;

        foreach (var path in new[]
        {
            "/api/v1/admin/users",
            "/api/v1/admin/review-queue",
            "/api/v1/admin/submissions",
            "/api/v1/admin/organizations",
            "/api/v1/admin/go-live-status",
        })
        {
            using var response = await GetAsync(path, token);
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, path);
        }

        using var create = await App.PostAsync("/api/v1/admin/users", new { email = "x@example.test", role = "user", password = "Long-Enough-Password-1" }, token);
        create.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ADuplicateEmail_Is409_EmailTaken()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var organizationId = await App.CreateOrganizationAsync();
        var (_, email, _) = await CreateCompanyAdminAsync(superAdmin.AccessToken, organizationId);

        using var again = await App.PostAsync(
            $"{OrganizationsUrl}/{organizationId}/company-admins",
            new { email = email.ToUpperInvariant(), displayName = "Again", password = Password, userLimit = 5 },
            superAdmin.AccessToken);

        await AssertConflictAsync(again, "email-taken");
    }

    [Fact]
    public async Task Revoking_TakesTheToolsAwayAtOnce_EndsTheSessions_AndKeepsAPremiumMember()
    {
        var tenant = await StartTenantAsync();
        var superAdmin = await SuperAdminAsync();
        using (var before = await GetAsync($"{CompanyUrl}/users", tenant.AdminSession.AccessToken))
        {
            before.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using var revoke = await SendAsync(HttpMethod.Delete, $"{OrganizationsUrl}/{tenant.OrganizationId}/company-admins/{tenant.Admin.Id}", superAdmin.AccessToken);
        revoke.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // The token still carries the role, the database does not: 403 (or 401 once the session itself ended).
        using var after = await GetAsync($"{CompanyUrl}/users", tenant.AdminSession.AccessToken);
        after.StatusCode.ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized);
        using var refresh = await App.RefreshAsync(tenant.AdminSession.RefreshToken);
        refresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var again = await App.LoginAsync(tenant.Admin);
        var me = await JsonOkAsync(await GetAsync("/api/v1/me", again.AccessToken));
        me.GetProperty("roleLevel").GetString().ShouldBe("premium");
        me.GetProperty("company").GetProperty("isCompanyAdmin").GetBoolean().ShouldBeFalse();
        me.GetProperty("company").GetProperty("organizationId").GetGuid().ShouldBe(tenant.OrganizationId);
        me.GetProperty("capabilities").GetProperty("canManageCompanyUsers").GetBoolean().ShouldBeFalse();
        using var tools = await GetAsync($"{CompanyUrl}/users", again.AccessToken);
        tools.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await App.AuditAsync("company-admins.revoke")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ASuperAdminPlanChange_KeepsTheCompanyAdminRole()
    {
        var tenant = await StartTenantAsync();
        var superAdmin = await SuperAdminAsync();

        using var response = await SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{tenant.Admin.Id}/role", superAdmin.AccessToken, new { role = "pro", proExpiresAt = (DateTimeOffset?)null });

        var json = await JsonOkAsync(response);
        json.GetProperty("roleLevel").GetString().ShouldBe("pro");
        json.GetProperty("isCompanyAdmin").GetBoolean().ShouldBeTrue();
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = await users.GetRolesAsync((await users.FindByIdAsync(tenant.Admin.Id.ToString())).ShouldNotBeNull());
        roles.ShouldContain(Roles.CompanyAdmin);
        roles.ShouldNotContain(Roles.Premium);
    }

    [Fact]
    public async Task AnAdmin_CannotManageACompanyAdmin_403UserNotManageable()
    {
        var tenant = await StartTenantAsync();
        var admin = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));

        using var role = await SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{tenant.Admin.Id}/role", admin.AccessToken, new { role = "user", proExpiresAt = (DateTimeOffset?)null });
        using var delete = await SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{tenant.Admin.Id}", admin.AccessToken);

        await AssertForbiddenAsync(role, "user-not-manageable");
        await AssertForbiddenAsync(delete, "user-not-manageable");
        (await App.AuditAsync("auth.role-changed")).ShouldBeEmpty();
    }

    [Fact]
    public async Task AnOrganizationMember_CannotBePromotedToAdmin_Is409()
    {
        var tenant = await StartTenantAsync();
        var superAdmin = await SuperAdminAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);

        using var response = await SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{member.User.Id}/role", superAdmin.AccessToken, new { role = "admin", proExpiresAt = (DateTimeOffset?)null });

        await AssertConflictAsync(response, "company-member-not-promotable");
    }

    [Fact]
    public async Task AnOrganizationMember_CannotGetAPlanExpiry_Is400()
    {
        var tenant = await StartTenantAsync();
        var superAdmin = await SuperAdminAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);

        using var response = await SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/users/{member.User.Id}/role",
            superAdmin.AccessToken,
            new { role = "premium", proExpiresAt = DateTimeOffset.UtcNow.AddMonths(1) });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("proExpiresAt");
    }

    [Fact]
    public async Task TheAdminUserList_FiltersByOrganization_AndShowsTheCompanyFields()
    {
        var tenant = await StartTenantAsync();
        var other = await NewTenantAsync("Other Co");
        var superAdmin = await SuperAdminAsync();
        var member = await MemberAsync(tenant.OrganizationId);

        var json = await JsonOkAsync(await GetAsync($"/api/v1/admin/users?organizationId={tenant.OrganizationId}", superAdmin.AccessToken));

        var ids = json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        ids.ShouldBe([tenant.Admin.Id, member.User.Id], ignoreOrder: true);
        ids.ShouldNotContain(other.Admin.Id);
        var admin = json.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == tenant.Admin.Id);
        admin.GetProperty("isCompanyAdmin").GetBoolean().ShouldBeTrue();
        admin.GetProperty("organizationName").GetString().ShouldBe("Test Company");
    }

    // ---------------------------------------------------------------- self-service blocks

    [Fact]
    public async Task ACompanyAdmin_CannotDeleteTheirOwnAccount_403AccountNotDeletable()
    {
        var tenant = await StartTenantAsync();

        using var response = await SendAsync(HttpMethod.Delete, "/api/v1/me", tenant.AdminSession.AccessToken, new { password = TestApp.DefaultPassword });

        await AssertForbiddenAsync(response, "account-not-deletable");
    }

    [Fact]
    public async Task AMember_CannotChangeOrRequestAPlan_403PlanManagedByCompany_ButMayWithdrawARequest()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);

        using var downgrade = await SendAsync(HttpMethod.Put, "/api/v1/me/plan", member.Session.AccessToken, new { plan = "free" });
        using var request = await SendAsync(HttpMethod.Put, "/api/v1/me/plan-request", member.Session.AccessToken, new { plan = "premiumMonthly" });
        using var withdraw = await SendAsync(HttpMethod.Put, "/api/v1/me/plan-request", member.Session.AccessToken, new { plan = "free" });

        await AssertForbiddenAsync(downgrade, "plan-managed-by-company");
        await AssertForbiddenAsync(request, "plan-managed-by-company");
        withdraw.StatusCode.ShouldBe(HttpStatusCode.OK);
        var me = await JsonOkAsync(await GetAsync("/api/v1/me", member.Session.AccessToken));
        me.GetProperty("roleLevel").GetString().ShouldBe("pro");
    }

    [Fact]
    public async Task AnAccountOutsideAnyCompany_StillChangesItsOwnPlan()
    {
        await StartSeededAsync();
        var pro = await OutsiderAsync(RoleLevel.Pro);

        using var response = await SendAsync(HttpMethod.Put, "/api/v1/me/plan", pro.Session.AccessToken, new { plan = "free" });

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }
}

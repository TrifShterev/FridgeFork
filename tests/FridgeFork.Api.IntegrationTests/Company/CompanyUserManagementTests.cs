using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// <c>/company/users</c>: create a member in the caller's company (plan User, Pro or Premium, no expiry), list and read, change
/// the plan (the CompanyAdmin role stays; sessions end), soft-delete, and every refusal: self, another company admin, a deleted
/// member, another company (404), a role revoked in the database, the legal gate. Every write leaves an audit row with the
/// company scope.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class CompanyUserManagementTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    private const string StrongPassword = "Member-Passw0rd-Long!";

    private Task<HttpResponseMessage> CreateAsync(string bearer, string email, string plan = "pro", string? password = null) =>
        App.PostAsync($"{CompanyUrl}/users", new { email, displayName = "New Member", plan, password = password ?? StrongPassword }, bearer);

    private static string NewEmail() => $"member-{Guid.NewGuid():N}@example.test";

    // ---------------------------------------------------------------- create

    [Theory]
    [InlineData("user", "user")]
    [InlineData("pro", "pro")]
    [InlineData("premium", "premium")]
    public async Task ACompanyAdmin_CreatesAMember_InTheirOwnCompany_WithTheChosenPlanAndNoExpiry(string plan, string level)
    {
        var tenant = await StartTenantAsync();

        using var response = await CreateAsync(tenant.AdminSession.AccessToken, NewEmail(), plan);

        var json = await JsonOkAsync(response, HttpStatusCode.Created);
        json.GetProperty("roleLevel").GetString().ShouldBe(level);
        json.GetProperty("isCompanyAdmin").GetBoolean().ShouldBeFalse();
        json.GetProperty("isSelf").GetBoolean().ShouldBeFalse();
        json.TryGetProperty("password", out _).ShouldBeFalse();
        var id = json.GetProperty("id").GetGuid();
        await using var db = Database.CreateDbContext();
        var row = await db.Users.AsNoTracking().SingleAsync(u => u.Id == id, Token);
        row.OrganizationId.ShouldBe(tenant.OrganizationId);
        row.ProExpiresAt.ShouldBeNull();
        row.EmailConfirmed.ShouldBeTrue();
    }

    [Fact]
    public async Task TheCreateAudit_HasTheCompanyScope_AndNeverTheEmailOrPassword()
    {
        var tenant = await StartTenantAsync();
        var email = NewEmail();

        using var response = await CreateAsync(tenant.AdminSession.AccessToken, email);

        var id = (await JsonOkAsync(response, HttpStatusCode.Created)).GetProperty("id").GetString();
        var audit = (await AuditDetailsAsync("company.users.create")).ShouldHaveSingleItem();
        audit.Row.ActorId.ShouldBe(tenant.Admin.Id);
        audit.Row.TargetId.ShouldBe(id);
        audit.Details.GetProperty("scope").GetString().ShouldBe("company");
        audit.Details.GetProperty("organizationId").GetGuid().ShouldBe(tenant.OrganizationId);
        audit.Row.DetailsJson.ShouldNotBeNull().ShouldNotContain(StrongPassword);
        audit.Row.DetailsJson.ShouldNotContain(email);
    }

    [Fact]
    public async Task TheNewMember_CanSignIn_WithTheGivenPassword()
    {
        var tenant = await StartTenantAsync();
        var email = NewEmail();
        (await CreateAsync(tenant.AdminSession.AccessToken, email)).Dispose();

        using var login = await App.LoginRawAsync(email, StrongPassword);

        (await JsonOkAsync(login)).GetProperty("status").GetString().ShouldBe("signedIn");
    }

    [Fact]
    public async Task ADuplicateEmail_Is409_AndAWeakPassword_Is400OnPassword()
    {
        var tenant = await StartTenantAsync();
        var email = NewEmail();
        (await CreateAsync(tenant.AdminSession.AccessToken, email)).Dispose();

        using var duplicate = await CreateAsync(tenant.AdminSession.AccessToken, email.ToUpperInvariant());
        using var weak = await CreateAsync(tenant.AdminSession.AccessToken, NewEmail(), password: "short");

        await AssertConflictAsync(duplicate, "email-taken");
        (await weak.ShouldBeValidationProblemAsync()).ShouldContain("password");
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("superAdmin")]
    [InlineData("companyAdmin")]
    [InlineData("nonsense")]
    public async Task OnlyUserProAndPremiumPlans_AreAccepted(string plan)
    {
        var tenant = await StartTenantAsync();

        using var response = await CreateAsync(tenant.AdminSession.AccessToken, NewEmail(), plan);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await App.AuditAsync("company.users.create")).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- read

    [Fact]
    public async Task TheList_HoldsOnlyTheCompanysAccounts_AndSupportsSearchAndStatus()
    {
        var tenant = await StartTenantAsync();
        var other = await NewTenantAsync("Other Co");
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);
        var deleted = await MemberAsync(tenant.OrganizationId);
        var outsiderOfOther = await MemberAsync(other.OrganizationId);
        (await SendAsync(HttpMethod.Delete, UserUrl(deleted.User.Id), tenant.AdminSession.AccessToken)).Dispose();

        var active = await JsonOkAsync(await GetAsync($"{CompanyUrl}/users", tenant.AdminSession.AccessToken));
        var search = await JsonOkAsync(await GetAsync($"{CompanyUrl}/users?q={Uri.EscapeDataString(member.User.Email)}", tenant.AdminSession.AccessToken));
        var gone = await JsonOkAsync(await GetAsync($"{CompanyUrl}/users?status=deleted", tenant.AdminSession.AccessToken));

        var ids = active.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        ids.ShouldBe([tenant.Admin.Id, member.User.Id], ignoreOrder: true);
        ids.ShouldNotContain(outsiderOfOther.User.Id);
        search.GetProperty("items").EnumerateArray().ShouldHaveSingleItem().GetProperty("id").GetGuid().ShouldBe(member.User.Id);
        gone.GetProperty("items").EnumerateArray().ShouldHaveSingleItem().GetProperty("id").GetGuid().ShouldBe(deleted.User.Id);
        active.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == tenant.Admin.Id).GetProperty("isSelf").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task ReadingAMember_AndAForeignUser()
    {
        var tenant = await StartTenantAsync();
        var other = await NewTenantAsync("Other Co");
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Premium);
        var foreign = await MemberAsync(other.OrganizationId);

        var own = await JsonOkAsync(await GetAsync(UserUrl(member.User.Id), tenant.AdminSession.AccessToken));
        using var foreignRead = await GetAsync(UserUrl(foreign.User.Id), tenant.AdminSession.AccessToken);
        using var unknown = await GetAsync(UserUrl(Guid.NewGuid()), tenant.AdminSession.AccessToken);

        own.GetProperty("roleLevel").GetString().ShouldBe("premium");
        await AssertNotFoundAsync(foreignRead);
        await AssertNotFoundAsync(unknown);
    }

    // ---------------------------------------------------------------- plan

    [Fact]
    public async Task ChangingThePlan_SetsTheLevel_EndsTheMembersSessions_AndIsAudited()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.User);

        using var response = await SendAsync(HttpMethod.Put, $"{UserUrl(member.User.Id)}/plan", tenant.AdminSession.AccessToken, new { plan = "premium" });

        (await JsonOkAsync(response)).GetProperty("roleLevel").GetString().ShouldBe("premium");
        using var refresh = await App.RefreshAsync(member.Session.RefreshToken);
        refresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var relogin = await App.LoginAsync(member.User);
        var me = await JsonOkAsync(await GetAsync("/api/v1/me", relogin.AccessToken));
        me.GetProperty("roleLevel").GetString().ShouldBe("premium");
        var audit = (await AuditDetailsAsync("company.users.plan-changed")).ShouldHaveSingleItem();
        audit.Details.GetProperty("from").GetString().ShouldBe("user");
        audit.Details.GetProperty("to").GetString().ShouldBe("premium");
        audit.Details.GetProperty("scope").GetString().ShouldBe("company");
        await using var db = Database.CreateDbContext();
        (await db.Users.AsNoTracking().SingleAsync(u => u.Id == member.User.Id, Token)).ProExpiresAt.ShouldBeNull();
    }

    [Fact]
    public async Task ADowngrade_HidesTheMembersExtraFridge_AtOnce()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);
        var extra = await CreateExtraFridgeAsync(member.Session.AccessToken, "Restaurant 2");

        (await SendAsync(HttpMethod.Put, $"{UserUrl(member.User.Id)}/plan", tenant.AdminSession.AccessToken, new { plan = "user" })).Dispose();

        using var hidden = await GetAsync($"{FridgesUrl(member.User.Id)}/{extra}", tenant.AdminSession.AccessToken);
        await AssertNotFoundAsync(hidden);
        var list = await JsonOkAsync(await GetAsync(FridgesUrl(member.User.Id), tenant.AdminSession.AccessToken));
        list.GetProperty("fridges").GetArrayLength().ShouldBe(1);
        list.GetProperty("hiddenCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task AnUnknownPlan_Is400()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId);

        using var response = await SendAsync(HttpMethod.Put, $"{UserUrl(member.User.Id)}/plan", tenant.AdminSession.AccessToken, new { plan = "admin" });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ---------------------------------------------------------------- soft delete

    [Fact]
    public async Task ASoftDelete_LocksTheMember_EndsTheirSessions_AndASecondDeleteIs409()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId);

        using var delete = await SendAsync(HttpMethod.Delete, UserUrl(member.User.Id), tenant.AdminSession.AccessToken);

        delete.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using var login = await App.LoginRawAsync(member.User.Email, member.User.Password);
        login.StatusCode.ShouldNotBe(HttpStatusCode.OK);
        using var refresh = await App.RefreshAsync(member.Session.RefreshToken);
        refresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await AssertConflictAsync(await SendAsync(HttpMethod.Delete, UserUrl(member.User.Id), tenant.AdminSession.AccessToken), "user-deleted");
        await AssertConflictAsync(
            await SendAsync(HttpMethod.Put, $"{UserUrl(member.User.Id)}/plan", tenant.AdminSession.AccessToken, new { plan = "pro" }),
            "user-deleted");
        var audit = (await AuditDetailsAsync("company.users.soft-delete")).ShouldHaveSingleItem();
        audit.Row.TargetId.ShouldBe(member.User.Id.ToString());
        audit.Details.GetProperty("scope").GetString().ShouldBe("company");
    }

    // ---------------------------------------------------------------- refusals

    [Fact]
    public async Task ACompanyAdmin_CannotManageThemselves_403CannotManageSelf()
    {
        var tenant = await StartTenantAsync();

        using var plan = await SendAsync(HttpMethod.Put, $"{UserUrl(tenant.Admin.Id)}/plan", tenant.AdminSession.AccessToken, new { plan = "user" });
        using var delete = await SendAsync(HttpMethod.Delete, UserUrl(tenant.Admin.Id), tenant.AdminSession.AccessToken);

        await AssertForbiddenAsync(plan, "cannot-manage-self");
        await AssertForbiddenAsync(delete, "cannot-manage-self");
    }

    [Fact]
    public async Task ACompanyAdmin_CannotManageAnotherCompanyAdmin_EvenInTheirOwnCompany()
    {
        var tenant = await StartTenantAsync();
        var second = await App.CreateCompanyAdminAsync(tenant.OrganizationId);

        using var plan = await SendAsync(HttpMethod.Put, $"{UserUrl(second.Id)}/plan", tenant.AdminSession.AccessToken, new { plan = "user" });
        using var delete = await SendAsync(HttpMethod.Delete, UserUrl(second.Id), tenant.AdminSession.AccessToken);

        await AssertForbiddenAsync(plan, "user-not-manageable");
        await AssertForbiddenAsync(delete, "user-not-manageable");
        (await AuditDetailsAsync("company.users.plan-changed")).ShouldBeEmpty();
    }

    [Fact]
    public async Task AUserOfAnotherCompany_Is404_ForEveryWrite_AndNothingChanges()
    {
        var tenant = await StartTenantAsync();
        var other = await NewTenantAsync("Other Co");
        var foreign = await MemberAsync(other.OrganizationId, RoleLevel.Pro);
        var fridge = await MainFridgeOfAsync(foreign.User.Id, other.AdminSession.AccessToken);

        using var plan = await SendAsync(HttpMethod.Put, $"{UserUrl(foreign.User.Id)}/plan", tenant.AdminSession.AccessToken, new { plan = "user" });
        using var delete = await SendAsync(HttpMethod.Delete, UserUrl(foreign.User.Id), tenant.AdminSession.AccessToken);
        using var fridges = await GetAsync(FridgesUrl(foreign.User.Id), tenant.AdminSession.AccessToken);
        using var addItem = await SendAsync(
            HttpMethod.Post,
            $"{FridgesUrl(foreign.User.Id)}/{fridge}/items",
            tenant.AdminSession.AccessToken,
            new { items = new[] { new { productId = ShoppingSeed.Egg } } });

        await AssertNotFoundAsync(plan);
        await AssertNotFoundAsync(delete);
        await AssertNotFoundAsync(fridges);
        await AssertNotFoundAsync(addItem);
        var me = await JsonOkAsync(await GetAsync("/api/v1/me", foreign.Session.AccessToken));
        me.GetProperty("roleLevel").GetString().ShouldBe("pro");
        (await App.AuditAsync("company.users.plan-changed")).ShouldBeEmpty();
        (await App.AuditAsync("company.fridge.items-add")).ShouldBeEmpty();
    }

    [Fact]
    public async Task APlainMember_AndAnAdmin_CannotUseTheCompanyTools()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Premium);
        var admin = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));

        foreach (var bearer in new[] { member.Session.AccessToken, admin.AccessToken })
        {
            using var list = await GetAsync($"{CompanyUrl}/users", bearer);
            using var create = await CreateAsync(bearer, NewEmail());
            list.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            create.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        (await App.AuditAsync("company.users.create")).ShouldBeEmpty();
    }

    [Fact]
    public async Task APendingLegalDocument_BlocksTheCompanyWrites_ButNotTheReads()
    {
        var tenant = await StartTenantAsync();
        await using (var db = Database.CreateDbContext())
        {
            await db.UserConsents.Where(c => c.UserId == tenant.Admin.Id).ExecuteDeleteAsync(Token);
        }

        using var write = await CreateAsync(tenant.AdminSession.AccessToken, NewEmail());
        using var read = await GetAsync($"{CompanyUrl}/users", tenant.AdminSession.AccessToken);

        await AssertForbiddenAsync(write, "legal-acceptance-required");
        read.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await App.AuditAsync("company.users.create")).ShouldBeEmpty();
    }

    [Fact]
    public async Task TheCompanyEndpoint_NamesTheCompany_AndCountsMembers()
    {
        var tenant = await StartTenantAsync(organizationName: "Naming Co");
        await MemberAsync(tenant.OrganizationId);

        var json = await JsonOkAsync(await GetAsync(CompanyUrl, tenant.AdminSession.AccessToken));

        json.GetProperty("name").GetString().ShouldBe("Naming Co");
        json.GetProperty("organizationId").GetGuid().ShouldBe(tenant.OrganizationId);
        json.GetProperty("memberCount").GetInt32().ShouldBe(2);
        json.GetProperty("companyAdminCount").GetInt32().ShouldBe(1);
    }
}

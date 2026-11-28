using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Admin;

/// <summary>
/// The SuperAdmin grants Premium in user management: create and change-role with <c>premium</c> (an optional future
/// expiry; a past one or any expiry on user and admin is a 400), the pending request answered by a grant, the audit row,
/// sessions ended, the self and SuperAdmin guards, and the <c>role</c> and <c>requestedPlan</c> filters.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class PremiumGrantTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string Password = "Managed-Correct-Password-9!";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<(TestUser SuperAdmin, ApiSession Session)> SuperAdminAsync()
    {
        var superAdmin = await App.CreateUserAsync(Roles.Admin);
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            foreach (var role in new[] { Roles.SuperAdmin, Roles.Premium, Roles.Pro, Roles.User })
            {
                if (!await roles.RoleExistsAsync(role))
                {
                    (await roles.CreateAsync(new IdentityRole<Guid>(role))).Succeeded.ShouldBeTrue();
                }
            }

            var entity = (await users.FindByIdAsync(superAdmin.Id.ToString())).ShouldNotBeNull();
            (await users.AddToRoleAsync(entity, Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        }

        return (superAdmin, await App.LoginAdminAsync(superAdmin));
    }

    private async Task<Guid> CreateAccountAsync(string role, string bearer, DateTimeOffset? proExpiresAt = null, string? email = null)
    {
        using var response = await App.PostAsync(
            "/api/v1/admin/users",
            new { email = email ?? $"{role}-{Guid.NewGuid():N}@example.test", displayName = "Managed", role, password = Password, proExpiresAt },
            bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        return (await TestApp.JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private Task<HttpResponseMessage> ChangeRoleAsync(Guid userId, string role, string bearer, DateTimeOffset? proExpiresAt = null) =>
        App.SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{userId}/role", new { role, proExpiresAt }, bearer);

    private async Task<string> PlanRequestAsync(string plan, string bearer)
    {
        using var response = await App.SendAsync(HttpMethod.Put, "/api/v1/me/plan-request", new { plan }, bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return (await TestApp.JsonAsync(response)).GetProperty("requestedPlan").GetString()!;
    }

    private DateTimeOffset Now => App.Clock.GetUtcNow();

    // ---------------------------------------------------------------- create

    [Fact]
    public async Task Create_Premium_WithAFutureExpiry_IsAPremiumAccount()
    {
        await StartAsync();
        var (_, session) = await SuperAdminAsync();
        var expiry = Now.AddMonths(3);

        using var response = await App.PostAsync(
            "/api/v1/admin/users",
            new { email = $"premium-{Guid.NewGuid():N}@example.test", displayName = "Premium", role = "premium", password = Password, proExpiresAt = expiry },
            session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("roleLevel").GetString().ShouldBe("premium");
        json.GetProperty("proExpiresAt").GetDateTimeOffset().ShouldBe(expiry, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Create_Premium_WithoutAnExpiry_HasNoExpiry()
    {
        await StartAsync();
        var (_, session) = await SuperAdminAsync();

        using var response = await App.PostAsync(
            "/api/v1/admin/users",
            new { email = $"premium-{Guid.NewGuid():N}@example.test", displayName = "Premium", role = "premium", password = Password },
            session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("roleLevel").GetString().ShouldBe("premium");
        json.GetProperty("proExpiresAt").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Theory]
    [InlineData("user")]
    [InlineData("admin")]
    public async Task Create_WithAnExpiry_OnUserOrAdmin_Is400(string role)
    {
        await StartAsync();
        var (_, session) = await SuperAdminAsync();

        using var response = await App.PostAsync(
            "/api/v1/admin/users",
            new { email = $"{role}-{Guid.NewGuid():N}@example.test", displayName = "X", role, password = Password, proExpiresAt = Now.AddMonths(1) },
            session.AccessToken);

        await response.ShouldBeValidationProblemAsync();
    }

    [Fact]
    public async Task Create_Premium_WithAPastExpiry_Is400()
    {
        await StartAsync();
        var (_, session) = await SuperAdminAsync();

        using var response = await App.PostAsync(
            "/api/v1/admin/users",
            new { email = $"past-{Guid.NewGuid():N}@example.test", displayName = "X", role = "premium", password = Password, proExpiresAt = Now.AddDays(-1) },
            session.AccessToken);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("proExpiresAt");
    }

    // ---------------------------------------------------------------- change role

    [Fact]
    public async Task ChangeRole_UserToPremium_EndsTheSessions_AndAuditsFromAndTo()
    {
        await StartAsync();
        var (_, admin) = await SuperAdminAsync();
        var user = await App.CreateUserAsync(Roles.User, enrolled: false);
        var session = await App.LoginAsync(user);

        using var changed = await ChangeRoleAsync(user.Id, "premium", admin.AccessToken, Now.AddMonths(1));

        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(changed)).GetProperty("roleLevel").GetString().ShouldBe("premium");

        using var refresh = await App.RefreshAsync(session.RefreshToken);
        refresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, "the session ended with the role change");

        var audit = (await App.AuditAsync("auth.role-changed")).ShouldHaveSingleItem();
        var details = JsonDocument.Parse(audit.DetailsJson!).RootElement;
        details.GetProperty("from").GetString().ShouldBe("user");
        details.GetProperty("to").GetString().ShouldBe("premium");
        details.GetProperty("sessionsEnded").GetInt32().ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task ChangeRole_PremiumToUser_ClearsTheExpiry()
    {
        await StartAsync();
        var (_, admin) = await SuperAdminAsync();
        var id = await CreateAccountAsync("premium", admin.AccessToken, Now.AddMonths(1));

        using var changed = await ChangeRoleAsync(id, "user", admin.AccessToken);

        changed.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(changed);
        json.GetProperty("roleLevel").GetString().ShouldBe("user");
        json.GetProperty("proExpiresAt").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task ChangeRole_PremiumToAdmin_ClearsTheExpiry()
    {
        await StartAsync();
        var (_, admin) = await SuperAdminAsync();
        var id = await CreateAccountAsync("premium", admin.AccessToken, Now.AddMonths(1));

        using var changed = await ChangeRoleAsync(id, "admin", admin.AccessToken);

        changed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(changed)).GetProperty("proExpiresAt").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task ChangeRole_ToAdmin_WithAnExpiry_Is400()
    {
        await StartAsync();
        var (_, admin) = await SuperAdminAsync();
        var id = await CreateAccountAsync("user", admin.AccessToken);

        using var changed = await ChangeRoleAsync(id, "admin", admin.AccessToken, Now.AddMonths(1));

        await changed.ShouldBeValidationProblemAsync();
    }

    [Fact]
    public async Task ChangeRole_ToPremium_WithAPastExpiry_Is400()
    {
        await StartAsync();
        var (_, admin) = await SuperAdminAsync();
        var id = await CreateAccountAsync("user", admin.AccessToken);

        using var changed = await ChangeRoleAsync(id, "premium", admin.AccessToken, Now.AddDays(-2));

        (await changed.ShouldBeValidationProblemAsync()).ShouldContain("proExpiresAt");
    }

    [Fact]
    public async Task GrantingPremium_OnAMonthlyRequest_ClearsItAndExpiresInOneMonth()
    {
        await StartAsync();
        var (_, admin) = await SuperAdminAsync();
        var user = await App.CreateUserAsync(Roles.User, enrolled: false);
        var session = await App.LoginAsync(user);
        (await PlanRequestAsync("premiumMonthly", session.AccessToken)).ShouldBe("premiumMonthly");

        using var granted = await ChangeRoleAsync(user.Id, "premium", admin.AccessToken);

        granted.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(granted);
        json.GetProperty("roleLevel").GetString().ShouldBe("premium");
        json.GetProperty("requestedPlan").GetString().ShouldBe("none");
        json.GetProperty("proExpiresAt").GetDateTimeOffset().ShouldBe(Now.AddMonths(1), TimeSpan.FromMinutes(2));
        var audit = JsonDocument.Parse((await App.AuditAsync("auth.role-changed")).ShouldHaveSingleItem().DetailsJson!).RootElement;
        audit.GetProperty("grantedPlanRequest").GetString().ShouldBe("premiumMonthly");
    }

    [Fact]
    public async Task GrantingPremium_OnAYearlyRequest_ExpiresInOneYear()
    {
        await StartAsync();
        var (_, admin) = await SuperAdminAsync();
        var user = await App.CreateUserAsync(Roles.User, enrolled: false);
        var session = await App.LoginAsync(user);
        await PlanRequestAsync("premiumYearly", session.AccessToken);

        using var granted = await ChangeRoleAsync(user.Id, "premium", admin.AccessToken);

        (await TestApp.JsonAsync(granted)).GetProperty("proExpiresAt").GetDateTimeOffset()
            .ShouldBe(Now.AddYears(1), TimeSpan.FromMinutes(2));
    }

    [Fact]
    public async Task GrantingPremium_WithAnExplicitExpiry_WinsOverTheRequestedPeriod_AndStillClearsTheRequest()
    {
        await StartAsync();
        var (_, admin) = await SuperAdminAsync();
        var user = await App.CreateUserAsync(Roles.User, enrolled: false);
        var session = await App.LoginAsync(user);
        await PlanRequestAsync("premiumYearly", session.AccessToken);
        var explicitExpiry = Now.AddDays(10);

        using var granted = await ChangeRoleAsync(user.Id, "premium", admin.AccessToken, explicitExpiry);

        var json = await TestApp.JsonAsync(granted);
        json.GetProperty("proExpiresAt").GetDateTimeOffset().ShouldBe(explicitExpiry, TimeSpan.FromSeconds(1));
        json.GetProperty("requestedPlan").GetString().ShouldBe("none");
    }

    [Fact]
    public async Task ASelfChange_Is403_AndASuperAdminTarget_Is403()
    {
        await StartAsync();
        var (self, admin) = await SuperAdminAsync();
        var otherSuperAdmin = await SuperAdminAsync();

        using var ownRole = await ChangeRoleAsync(self.Id, "premium", admin.AccessToken, Now.AddMonths(1));
        (await ownRole.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString()
            .ShouldBe("cannot-manage-self");

        using var superAdminTarget = await ChangeRoleAsync(otherSuperAdmin.SuperAdmin.Id, "user", admin.AccessToken);
        (await superAdminTarget.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString()
            .ShouldBe("user-not-manageable");
    }

    [Fact]
    public async Task AnAdmin_CanGrantPremium_ToAUser()
    {
        await StartAsync();
        await SuperAdminAsync(); // seeds the Premium, Pro and User roles (the SuperAdmin account itself is not used here)
        var admin = await App.CreateUserAsync(Roles.Admin);
        var adminSession = await App.LoginAdminAsync(admin);
        var user = await App.CreateUserAsync(Roles.User, enrolled: false);

        using var granted = await ChangeRoleAsync(user.Id, "premium", adminSession.AccessToken, Now.AddMonths(1));

        granted.StatusCode.ShouldBe(HttpStatusCode.OK, await granted.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(granted)).GetProperty("roleLevel").GetString().ShouldBe("premium");
    }

    [Fact]
    public async Task AnAdmin_CannotGiveAdmin_403RoleNotAssignable()
    {
        await StartAsync();
        var (_, superAdmin) = await SuperAdminAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var adminSession = await App.LoginAdminAsync(admin);
        var user = await CreateAccountAsync("user", superAdmin.AccessToken);

        using var changed = await ChangeRoleAsync(user, "admin", adminSession.AccessToken);

        (await changed.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString()
            .ShouldBe("role-not-assignable");
    }

    [Fact]
    public async Task AnAdmin_CannotActOnAnotherAdmin_403UserNotManageable()
    {
        await StartAsync();
        await SuperAdminAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var adminSession = await App.LoginAdminAsync(admin);
        var otherAdmin = await App.CreateUserAsync(Roles.Admin, enrolled: false);

        using var changed = await ChangeRoleAsync(otherAdmin.Id, "user", adminSession.AccessToken);

        (await changed.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString()
            .ShouldBe("user-not-manageable");
    }

    // ---------------------------------------------------------------- filters

    [Fact]
    public async Task TheRoleFilter_PremiumShowsOnlyPremiumAccounts()
    {
        await StartAsync();
        var (_, admin) = await SuperAdminAsync();
        var premiumId = await CreateAccountAsync("premium", admin.AccessToken);
        var proId = await CreateAccountAsync("pro", admin.AccessToken);

        using var response = await App.GetAsync("/api/v1/admin/users?role=premium", admin.AccessToken);

        var ids = (await TestApp.JsonAsync(response)).GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("id").GetGuid()).ToList();
        ids.ShouldContain(premiumId);
        ids.ShouldNotContain(proId);
        (await TestApp.JsonAsync(response)).GetProperty("items").EnumerateArray()
            .All(i => i.GetProperty("roleLevel").GetString() == "premium").ShouldBeTrue();
    }

    [Fact]
    public async Task TheRequestedPlanFilter_FindsPremiumRequestsByPeriod()
    {
        await StartAsync();
        var (_, admin) = await SuperAdminAsync();
        var monthly = await App.CreateUserAsync(Roles.User, enrolled: false);
        var yearly = await App.CreateUserAsync(Roles.User, enrolled: false);
        await PlanRequestAsync("premiumMonthly", (await App.LoginAsync(monthly)).AccessToken);
        await PlanRequestAsync("premiumYearly", (await App.LoginAsync(yearly)).AccessToken);

        using var onlyYearly = await App.GetAsync("/api/v1/admin/users?requestedPlan=premiumYearly", admin.AccessToken);
        using var onlyMonthly = await App.GetAsync("/api/v1/admin/users?requestedPlan=premiumMonthly", admin.AccessToken);

        var yearlyIds = (await TestApp.JsonAsync(onlyYearly)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        var monthlyIds = (await TestApp.JsonAsync(onlyMonthly)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        yearlyIds.ShouldBe([yearly.Id]);
        monthlyIds.ShouldBe([monthly.Id]);
    }
}

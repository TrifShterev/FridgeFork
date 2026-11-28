using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// The Pro request: a user asks for it (<c>PUT /me/plan-request</c>), changes the period or cancels; a SuperAdmin sees the
/// requests in user management, filters them, and granting Pro clears the request and sets the default expiry (+1 month or +1 year).
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class PlanRequestTests(SqlServerFixture database) : AccountTestBase(database)
{
    private const string PlanRequestPath = "/api/v1/me/plan-request";

    private Task<HttpResponseMessage> RequestAsync(string plan, string? bearer) => PutAsync(PlanRequestPath, new { plan }, bearer);

    private async Task<(RegisteredUser User, ApiSession Admin)> UserAndSuperAdminAsync(string plan)
    {
        var superAdmin = await CreateSuperAdminAsync();
        var admin = await App.LoginAdminAsync(superAdmin);
        var user = await RegisterAsync(change: body => body["plan"] = plan);
        return (user, admin);
    }

    private Task<HttpResponseMessage> GrantProAsync(Guid userId, string bearer, DateTimeOffset? expiresAt = null) =>
        PutAsync($"/api/v1/admin/users/{userId}/role", new { role = "pro", proExpiresAt = expiresAt }, bearer);

    // ---------------------------------------------------------------- the user's side

    [Fact]
    public async Task AUser_CanRequestMonthly_ChangeToYearly_AndCancel()
    {
        await StartAccountAsync();
        var user = await RegisterAsync(change: body => body["plan"] = "free");

        using var monthly = await RequestAsync("proMonthly", user.AccessToken);
        var afterMonthly = await TestApp.JsonAsync(monthly);
        using var yearly = await RequestAsync("proYearly", user.AccessToken);
        var afterYearly = await TestApp.JsonAsync(yearly);
        using var cancelled = await RequestAsync("free", user.AccessToken);
        var afterCancel = await TestApp.JsonAsync(cancelled);

        monthly.StatusCode.ShouldBe(HttpStatusCode.OK);
        afterMonthly.GetProperty("requestedPlan").GetString().ShouldBe("proMonthly");
        afterMonthly.GetProperty("planRequestedAt").ValueKind.ShouldBe(JsonValueKind.String);
        afterMonthly.GetProperty("roleLevel").GetString().ShouldBe("user", "asking is not having");
        afterYearly.GetProperty("requestedPlan").GetString().ShouldBe("proYearly");
        afterCancel.GetProperty("requestedPlan").GetString().ShouldBe("none");
        afterCancel.GetProperty("planRequestedAt").ValueKind.ShouldBe(JsonValueKind.Null);
        (await MeAsync(user.AccessToken)).GetProperty("requestedPlan").GetString().ShouldBe("none");
    }

    [Fact]
    public async Task APlanRequest_IsAGuestsAnd_AnUnknownValuesProblem()
    {
        await StartAccountAsync();
        var user = await RegisterAsync();

        using var guest = await RequestAsync("proMonthly", null);
        using var unknown = await PutAsync(PlanRequestPath, new { plan = "platinum" }, user.AccessToken);

        await guest.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await MeAsync(user.AccessToken)).GetProperty("requestedPlan").GetString().ShouldBe("proYearly", "unchanged");
    }

    [Fact]
    public async Task AnAdmin_CannotAskForPro_403PlanNotApplicable_ButMayCancel()
    {
        await StartAccountAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var session = await App.LoginAdminAsync(admin);

        using var ask = await RequestAsync("proYearly", session.AccessToken);
        using var cancel = await RequestAsync("free", session.AccessToken);

        (await ask.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString().ShouldBe("plan-not-applicable");
        cancel.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task PlanRequests_AreRateLimited_AsAccountChanges()
    {
        await StartAccountAsync(new Dictionary<string, string?> { ["RateLimits:Account:PermitLimit"] = "2" });
        var user = await RegisterAsync();

        using var first = await RequestAsync("proMonthly", user.AccessToken);
        using var second = await RequestAsync("proYearly", user.AccessToken);
        using var third = await RequestAsync("free", user.AccessToken);

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        await third.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "too-many-requests");
    }

    // ---------------------------------------------------------------- the SuperAdmin's side

    [Fact]
    public async Task TheUserList_ShowsTheRequests_AndTheRequestedPlanFilterWorks()
    {
        await StartAccountAsync();
        var superAdmin = await CreateSuperAdminAsync();
        var admin = await App.LoginAdminAsync(superAdmin);
        var monthly = await RegisterAsync(change: body => body["plan"] = "proMonthly");
        var yearly = await RegisterAsync(change: body => body["plan"] = "proYearly");
        var none = await RegisterAsync(change: body => body["plan"] = "free");

        async Task<string[]> EmailsAsync(string query)
        {
            using var response = await App.GetAsync("/api/v1/admin/users" + query, admin.AccessToken);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
            return [.. (await TestApp.JsonAsync(response)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("email").GetString()!).Order()];
        }

        (await EmailsAsync("?requestedPlan=any")).ShouldBe(new[] { monthly.Email, yearly.Email }.Order());
        (await EmailsAsync("?requestedPlan=proMonthly")).ShouldBe([monthly.Email]);
        (await EmailsAsync("?requestedPlan=proYearly")).ShouldBe([yearly.Email]);
        (await EmailsAsync(string.Empty)).ShouldContain(none.Email);
        (await EmailsAsync(string.Empty)).Length.ShouldBe(4, "three sign-ups and the SuperAdmin");

        using var all = await App.GetAsync("/api/v1/admin/users?requestedPlan=proYearly", admin.AccessToken);
        var item = (await TestApp.JsonAsync(all)).GetProperty("items")[0];
        item.GetProperty("requestedPlan").GetString().ShouldBe("proYearly");
        item.GetProperty("planRequestedAt").ValueKind.ShouldBe(JsonValueKind.String);

        using var bad = await App.GetAsync("/api/v1/admin/users?requestedPlan=platinum", admin.AccessToken);
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GrantingProOnAMonthlyRequest_ClearsIt_AndExpiresInOneMonth()
    {
        await StartAccountAsync();
        var (user, admin) = await UserAndSuperAdminAsync("proMonthly");

        using var response = await GrantProAsync(user.UserId, admin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var dto = await TestApp.JsonAsync(response);
        dto.GetProperty("roleLevel").GetString().ShouldBe("pro");
        dto.GetProperty("requestedPlan").GetString().ShouldBe("none");
        dto.GetProperty("planRequestedAt").ValueKind.ShouldBe(JsonValueKind.Null);
        dto.GetProperty("proExpiresAt").GetDateTimeOffset().ShouldBe(App.Clock.GetUtcNow().AddMonths(1), TimeSpan.FromMinutes(2));
        var audit = (await App.AuditAsync("auth.role-changed")).ShouldHaveSingleItem();
        JsonDocument.Parse(audit.DetailsJson!).RootElement.GetProperty("grantedPlanRequest").GetString().ShouldBe("proMonthly");
    }

    [Fact]
    public async Task GrantingProOnAYearlyRequest_ExpiresInOneYear()
    {
        await StartAccountAsync();
        var (user, admin) = await UserAndSuperAdminAsync("proYearly");

        using var response = await GrantProAsync(user.UserId, admin.AccessToken);

        var dto = await TestApp.JsonAsync(response);
        dto.GetProperty("proExpiresAt").GetDateTimeOffset().ShouldBe(App.Clock.GetUtcNow().AddYears(1), TimeSpan.FromMinutes(2));
        dto.GetProperty("requestedPlan").GetString().ShouldBe("none");
    }

    [Fact]
    public async Task AnExplicitExpiry_WinsOverTheRequestedPeriod_AndStillClearsTheRequest()
    {
        await StartAccountAsync();
        var (user, admin) = await UserAndSuperAdminAsync("proYearly");
        var expiry = App.Clock.GetUtcNow().AddDays(10);

        using var response = await GrantProAsync(user.UserId, admin.AccessToken, expiry);

        var dto = await TestApp.JsonAsync(response);
        dto.GetProperty("proExpiresAt").GetDateTimeOffset().ShouldBe(expiry, TimeSpan.FromSeconds(1));
        dto.GetProperty("requestedPlan").GetString().ShouldBe("none");
    }

    [Fact]
    public async Task GrantingProWithoutARequest_KeepsTheOldBehaviour_NoExpiry()
    {
        await StartAccountAsync();
        var (user, admin) = await UserAndSuperAdminAsync("free");

        using var response = await GrantProAsync(user.UserId, admin.AccessToken);

        var dto = await TestApp.JsonAsync(response);
        dto.GetProperty("roleLevel").GetString().ShouldBe("pro");
        dto.GetProperty("proExpiresAt").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task AGrantedUser_SignsInAgainAsPro_WithTheProCapabilities_AndNoPendingRequest()
    {
        await StartAccountAsync();
        var (user, admin) = await UserAndSuperAdminAsync("proYearly");
        using var grant = await GrantProAsync(user.UserId, admin.AccessToken);
        using var oldRefresh = await App.RefreshAsync(user.RefreshToken);

        var session = await LoginAgainAsync(user);
        var me = await MeAsync(session.AccessToken);

        oldRefresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, "granting a role ends the user's sessions");
        me.GetProperty("roleLevel").GetString().ShouldBe("pro");
        me.GetProperty("requestedPlan").GetString().ShouldBe("none");
        me.GetProperty("capabilities").GetProperty("canSearchCatalogue").GetBoolean().ShouldBeTrue();
        me.GetProperty("capabilities").GetProperty("canSaveMenus").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task ARequestSurvivesMakingTheUserAnythingButPro()
    {
        await StartAccountAsync();
        var (user, admin) = await UserAndSuperAdminAsync("proMonthly");

        using var response = await PutAsync($"/api/v1/admin/users/{user.UserId}/role", new { role = "user", proExpiresAt = (DateTimeOffset?)null }, admin.AccessToken);

        (await TestApp.JsonAsync(response)).GetProperty("requestedPlan").GetString().ShouldBe("proMonthly");
        (await StoredUserAsync(user.UserId)).RequestedPlan.ShouldBe(RequestedPlan.ProMonthly);
    }

    [Fact]
    public async Task AUser_CannotSeeOrGrantRequests_403()
    {
        await StartAccountAsync();
        var user = await RegisterAsync(change: body => body["plan"] = "proYearly");
        var target = await RegisterAsync();

        using var list = await App.GetAsync("/api/v1/admin/users?requestedPlan=any", user.AccessToken);
        using var grant = await GrantProAsync(target.UserId, user.AccessToken);
        using var asUser = await App.GetAsync("/api/v1/admin/users", user.AccessToken);

        list.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        grant.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        asUser.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await StoredUserAsync(user.UserId)).RequestedPlan.ShouldBe(RequestedPlan.ProYearly);
    }

    [Fact]
    public async Task AnAdmin_SeesRequests_AndGrantsProToAUserBelowAdmin()
    {
        await StartAccountAsync();
        var admin = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));
        var user = await RegisterAsync(change: body => body["plan"] = "proMonthly");

        using var list = await App.GetAsync("/api/v1/admin/users?requestedPlan=proMonthly", admin.AccessToken);
        using var grant = await GrantProAsync(user.UserId, admin.AccessToken);

        list.StatusCode.ShouldBe(HttpStatusCode.OK);
        var emails = (await TestApp.JsonAsync(list)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("email").GetString()).ToList();
        emails.ShouldContain(user.Email);
        grant.StatusCode.ShouldBe(HttpStatusCode.OK, await grant.Content.ReadAsStringAsync(Token));
        var dto = await TestApp.JsonAsync(grant);
        dto.GetProperty("roleLevel").GetString().ShouldBe("pro");
        dto.GetProperty("requestedPlan").GetString().ShouldBe("none");
    }

    [Fact]
    public async Task AnAdmin_CannotGrantOnAnAdminOrSuperAdmin_403UserNotManageable()
    {
        await StartAccountAsync();
        var admin = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));
        var otherAdmin = await App.CreateUserAsync(Roles.Admin, enrolled: false);
        var superAdmin = await CreateSuperAdminAsync();

        using var onAdmin = await GrantProAsync(otherAdmin.Id, admin.AccessToken);
        using var onSuperAdmin = await GrantProAsync(superAdmin.Id, admin.AccessToken);

        (await onAdmin.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString().ShouldBe("user-not-manageable");
        (await onSuperAdmin.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString().ShouldBe("user-not-manageable");
    }
}

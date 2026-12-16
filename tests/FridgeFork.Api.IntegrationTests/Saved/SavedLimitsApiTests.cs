using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Api.IntegrationTests.Spins;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Saved;

/// <summary>
/// The saved-items caps and the plan rules over HTTP: 1 / 3 / 99 saved recipes and menus, the 409 <c>saved-limit-reached</c>
/// with its <c>kind</c>, the dashboard counts, the hiding of saves on a downgrade (an admin's change, the self-service
/// <c>PUT /me/plan</c> or an expired plan) and their return on an upgrade, and the rules of <c>PUT /me/plan</c>.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class SavedLimitsApiTests(SqlServerFixture database) : PlanApiTestBase(database)
{
    private const string Dashboard = "/api/v1/me/dashboard?lang=en";

    private const string PlanUrl = "/api/v1/me/plan";

    private static readonly Guid[] Recipes = [ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake, ShoppingSeed.Stew, ShoppingSeed.HideMe];

    private Task<HttpResponseMessage> SaveRecipeAsync(string bearer, Guid recipe) =>
        App.SendAsync(HttpMethod.Put, $"/api/v1/me/saved-recipes/{recipe}", bearer: bearer);

    private Task<HttpResponseMessage> RemoveRecipeAsync(string bearer, Guid recipe) =>
        App.SendAsync(HttpMethod.Delete, $"/api/v1/me/saved-recipes/{recipe}", bearer: bearer);

    private static Guid MenuOf(Guid starter, Guid main, Guid dessert) => MenuKey.From(starter, main, dessert);

    private Task<HttpResponseMessage> SaveMenuAsync(string bearer, Guid starter, Guid main, Guid dessert, string? theme = null) =>
        App.SendAsync(HttpMethod.Put, $"/api/v1/me/saved-menus/{MenuOf(starter, main, dessert)}", new { starterId = starter, mainId = main, dessertId = dessert, theme }, bearer);

    private async Task<JsonElement> DashboardAsync(string bearer)
    {
        using var response = await App.GetAsync(Dashboard, bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    /// <summary>A SuperAdmin, signed in with the second factor (role changes and expiries are administered by one).</summary>
    private async Task<ApiSession> SuperAdminAsync()
    {
        var admin = await App.CreateUserAsync(Roles.Admin);
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
        {
            (await roles.CreateAsync(new IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
        }

        (await users.AddToRoleAsync((await users.FindByIdAsync(admin.Id.ToString())).ShouldNotBeNull(), Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        return await App.LoginAdminAsync(admin);
    }

    private async Task ChangeRoleAsync(Guid user, string role, string superAdminBearer, DateTimeOffset? proExpiresAt = null)
    {
        using var response = await App.SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{user}/role", new { role, proExpiresAt }, superAdminBearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    // ---------------------------------------------------------------- the caps

    [Fact]
    public async Task AFreeAccount_KeepsOneSavedRecipe_AndTheSecondIs409WithTheRecipeKind()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);
        using (await SaveRecipeAsync(session.AccessToken, Recipes[0])) { }

        using var second = await SaveRecipeAsync(session.AccessToken, Recipes[1]);

        var problem = await second.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("saved-limit-reached");
        problem.GetProperty("kind").GetString().ShouldBe("recipe");
        problem.GetProperty("limit").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task AFreeAccount_KeepsOneSavedMenu_AndTheSecondIs409WithTheMenuKind()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);
        using (await SaveMenuAsync(session.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake)) { }

        using var second = await SaveMenuAsync(session.AccessToken, ShoppingSeed.Stew, ShoppingSeed.Pasta, ShoppingSeed.Cake);

        var problem = await second.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("saved-limit-reached");
        problem.GetProperty("kind").GetString().ShouldBe("menu");
        problem.GetProperty("limit").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task AProAccount_KeepsThreeSavedRecipes_AndThreeSavedMenus()
    {
        await StartSeededAsync(SmallProCaps.Settings);
        var (_, session) = await SignedInAsync(RoleLevel.Pro);

        for (var i = 0; i < 3; i++)
        {
            (await SaveRecipeAsync(session.AccessToken, Recipes[i])).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        (await SaveRecipeAsync(session.AccessToken, Recipes[3])).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await SaveMenuAsync(session.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await SaveMenuAsync(session.AccessToken, ShoppingSeed.Stew, ShoppingSeed.Pasta, ShoppingSeed.Cake)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await SaveMenuAsync(session.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Stew, ShoppingSeed.Cake)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await SaveMenuAsync(session.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Stew)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task APremiumAccount_KeepsNinetyNineOfEach()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Premium);

        var dashboard = await DashboardAsync(session.AccessToken);

        dashboard.GetProperty("savedRecipeLimit").GetInt32().ShouldBe(99);
        dashboard.GetProperty("savedMenuLimit").GetInt32().ShouldBe(99);
    }

    [Fact]
    public async Task AnAdmin_HasNoSavedCap()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Admin);

        var dashboard = await DashboardAsync(session.AccessToken);

        dashboard.GetProperty("savedRecipeLimit").ValueKind.ShouldBe(JsonValueKind.Null);
        dashboard.GetProperty("savedMenuLimit").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task ReSavingAtTheCap_IsNotRefused()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);
        using (await SaveRecipeAsync(session.AccessToken, Recipes[0])) { }

        using var again = await SaveRecipeAsync(session.AccessToken, Recipes[0]);

        again.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task TheDashboard_CountsAndLimits_ForRecipesAndMenus()
    {
        await StartSeededAsync(SmallProCaps.Settings);
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        using (await SaveRecipeAsync(session.AccessToken, Recipes[0])) { }
        using (await SaveMenuAsync(session.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake)) { }

        var dashboard = await DashboardAsync(session.AccessToken);

        dashboard.GetProperty("savedRecipeCount").GetInt32().ShouldBe(1);
        dashboard.GetProperty("savedRecipeLimit").GetInt32().ShouldBe(3);
        dashboard.GetProperty("savedMenuCount").GetInt32().ShouldBe(1);
        dashboard.GetProperty("savedMenuLimit").GetInt32().ShouldBe(3);
        dashboard.GetProperty("hiddenCount").GetProperty("total").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task AGuest_IsRefusedTheSaves_401()
    {
        await StartSeededAsync();

        using var save = await App.SendAsync(HttpMethod.Put, $"/api/v1/me/saved-recipes/{Recipes[0]}");

        save.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---------------------------------------------------------------- the downgrade and the return

    [Fact]
    public async Task AnAdminDowngrade_HidesThePremiumSaves_AndAnUpgradeBringsThemBack()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var user = await App.CreateUserAsync(Roles.Premium, enrolled: false);
        await ElevateToPremiumAsync(user.Id);
        var session = await App.LoginAsync(user);
        using (await SaveRecipeAsync(session.AccessToken, Recipes[0])) { }
        using (await SaveRecipeAsync(session.AccessToken, Recipes[1])) { }
        using (await SaveMenuAsync(session.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake)) { }

        await ChangeRoleAsync(user.Id, "user", superAdmin.AccessToken);
        var fresh = await App.LoginAsync(user);
        var hidden = await DashboardAsync(fresh.AccessToken);

        hidden.GetProperty("savedRecipeCount").GetInt32().ShouldBe(0, "hidden saves do not count toward the cap");
        hidden.GetProperty("recipes").GetArrayLength().ShouldBe(0);
        hidden.GetProperty("hiddenCount").GetProperty("recipes").GetInt32().ShouldBe(2);
        hidden.GetProperty("hiddenCount").GetProperty("menus").GetInt32().ShouldBe(1);
        hidden.GetProperty("hiddenCount").GetProperty("total").GetInt32().ShouldBe(3);

        await ChangeRoleAsync(user.Id, "premium", superAdmin.AccessToken, App.Clock.GetUtcNow().AddMonths(1));
        var back = await App.LoginAsync(user);
        var restored = await DashboardAsync(back.AccessToken);

        restored.GetProperty("savedRecipeCount").GetInt32().ShouldBe(2);
        restored.GetProperty("savedMenuCount").GetInt32().ShouldBe(1);
        restored.GetProperty("hiddenCount").GetProperty("total").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task AHiddenSave_IsNotCountedAgainstTheCapOfTheLowerPlan()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var user = await App.CreateUserAsync(Roles.Premium, enrolled: false);
        await ElevateToPremiumAsync(user.Id);
        var session = await App.LoginAsync(user);
        for (var i = 0; i < 2; i++)
        {
            (await SaveRecipeAsync(session.AccessToken, Recipes[i])).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        await ChangeRoleAsync(user.Id, "user", superAdmin.AccessToken);
        var free = await App.LoginAsync(user);
        using var save = await SaveRecipeAsync(free.AccessToken, Recipes[2]);

        save.StatusCode.ShouldBe(HttpStatusCode.NoContent, "the Free cap of one counts visible saves only");
    }

    [Fact]
    public async Task ASavedRecipe_CanBeRemovedWhileItIsHidden()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var user = await App.CreateUserAsync(Roles.Premium, enrolled: false);
        await ElevateToPremiumAsync(user.Id);
        var session = await App.LoginAsync(user);
        (await SaveRecipeAsync(session.AccessToken, Recipes[0])).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ChangeRoleAsync(user.Id, "user", superAdmin.AccessToken);
        var free = await App.LoginAsync(user);

        using var removed = await RemoveRecipeAsync(free.AccessToken, Recipes[0]);

        removed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await DashboardAsync(free.AccessToken)).GetProperty("hiddenCount").GetProperty("total").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task AnExpiredPlan_HidesTheSaves_AtTheNextSignIn()
    {
        await StartSeededAsync();
        var user = await App.CreateUserAsync(Roles.User, enrolled: false);
        await ElevateToProAsync(user.Id, App.Clock.GetUtcNow().AddDays(10));
        var session = await App.LoginAsync(user);
        (await SaveRecipeAsync(session.AccessToken, Recipes[0])).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // The plan runs out (the end date is moved into the past rather than the clock, which would end the sessions):
        // the next sign-in carries the User role only, and the saves are hidden lazily.
        await ElevateToProAsync(user.Id, App.Clock.GetUtcNow().AddMinutes(-1));
        var lapsed = await App.LoginAsync(user);
        var dashboard = await DashboardAsync(lapsed.AccessToken);

        dashboard.GetProperty("savedRecipeCount").GetInt32().ShouldBe(0);
        dashboard.GetProperty("hiddenCount").GetProperty("recipes").GetInt32().ShouldBe(1);
    }

    // ---------------------------------------------------------------- PUT /me/plan

    [Fact]
    public async Task ProCancelsToFree_TheSessionsEnd_AndTheCurrentOneCanRefresh()
    {
        await StartSeededAsync();
        var user = await App.CreateUserAsync(Roles.User, enrolled: false);
        await ElevateToProAsync(user.Id);
        var current = await App.LoginAsync(user);
        var other = await App.LoginAsync(user);

        using var response = await App.SendAsync(HttpMethod.Put, PlanUrl, new { plan = "free" }, current.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Token));
        using var otherRefresh = await App.RefreshAsync(other.RefreshToken);
        otherRefresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, "the other session ended");
        using var currentRefresh = await App.RefreshAsync(current.RefreshToken);
        currentRefresh.StatusCode.ShouldBe(HttpStatusCode.OK, "the current session continues");
        var refreshed = (await TestApp.JsonAsync(currentRefresh)).GetProperty("accessToken").GetString();
        var me = await TestApp.JsonAsync(await App.GetAsync("/api/v1/me", refreshed));
        me.GetProperty("roleLevel").GetString().ShouldBe("user");
    }

    [Fact]
    public async Task PremiumToPro_KeepsThePlanEnd()
    {
        await StartSeededAsync();
        var expiry = App.Clock.GetUtcNow().AddMonths(2);
        var user = await App.CreateUserAsync(Roles.Premium, enrolled: false);
        await ElevateToPremiumAsync(user.Id, expiry);
        var session = await App.LoginAsync(user);

        using var response = await App.SendAsync(HttpMethod.Put, PlanUrl, new { plan = "pro" }, session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var fresh = await App.LoginAsync(user);
        var me = await TestApp.JsonAsync(await App.GetAsync("/api/v1/me", fresh.AccessToken));
        me.GetProperty("roleLevel").GetString().ShouldBe("pro");
        me.GetProperty("proExpiresAt").GetDateTimeOffset().ShouldBe(expiry, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task PremiumToFree_ClearsThePlanEnd()
    {
        await StartSeededAsync();
        var user = await App.CreateUserAsync(Roles.Premium, enrolled: false);
        await ElevateToPremiumAsync(user.Id, App.Clock.GetUtcNow().AddMonths(1));
        var session = await App.LoginAsync(user);

        using var response = await App.SendAsync(HttpMethod.Put, PlanUrl, new { plan = "free" }, session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var fresh = await App.LoginAsync(user);
        var me = await TestApp.JsonAsync(await App.GetAsync("/api/v1/me", fresh.AccessToken));
        me.GetProperty("roleLevel").GetString().ShouldBe("user");
        me.GetProperty("proExpiresAt").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task AUser_IsRefused403PlanNotApplicable()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);

        using var response = await App.SendAsync(HttpMethod.Put, PlanUrl, new { plan = "free" }, session.AccessToken);

        (await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString()
            .ShouldBe("plan-not-applicable");
    }

    [Fact]
    public async Task AnAdmin_IsRefused403PlanNotApplicable()
    {
        await StartSeededAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var session = await App.LoginAdminAsync(admin);

        using var response = await App.SendAsync(HttpMethod.Put, PlanUrl, new { plan = "free" }, session.AccessToken);

        (await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString()
            .ShouldBe("plan-not-applicable");
    }

    [Fact]
    public async Task AnExpiredPro_IsRefused403_AtTheSignInThatCarriesUser()
    {
        await StartSeededAsync();
        var user = await App.CreateUserAsync(Roles.Pro, enrolled: false);
        await ElevateToProAsync(user.Id, App.Clock.GetUtcNow().AddDays(-1));
        var session = await App.LoginAsync(user);

        using var response = await App.SendAsync(HttpMethod.Put, PlanUrl, new { plan = "free" }, session.AccessToken);

        (await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString()
            .ShouldBe("plan-not-applicable");
    }

    [Fact]
    public async Task ProToPro_IsA400_OnPlan()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);

        using var response = await App.SendAsync(HttpMethod.Put, PlanUrl, new { plan = "pro" }, session.AccessToken);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("plan");
    }

    [Fact]
    public async Task AGuest_IsRefused401()
    {
        await StartSeededAsync();

        using var response = await App.SendAsync(HttpMethod.Put, PlanUrl, new { plan = "free" });

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task TheChange_IsAudited()
    {
        await StartSeededAsync();
        var user = await App.CreateUserAsync(Roles.User, enrolled: false);
        await ElevateToProAsync(user.Id);
        var session = await App.LoginAsync(user);

        using (await App.SendAsync(HttpMethod.Put, PlanUrl, new { plan = "free" }, session.AccessToken)) { }

        var audit = (await App.AuditAsync("account.plan-downgraded")).ShouldHaveSingleItem();
        audit.ActorId.ShouldBe(user.Id);
        var details = JsonDocument.Parse(audit.DetailsJson!).RootElement;
        details.GetProperty("from").GetString().ShouldBe("pro");
        details.GetProperty("to").GetString().ShouldBe("user");
    }

    // ---------------------------------------------------------------- the account helpers

    /// <summary>Gives an account the Premium roles (Premium, Pro, User) and a plan end, as the grant stores them.</summary>
    private async Task ElevateToPremiumAsync(Guid user, DateTimeOffset? proExpiresAt = null) =>
        await SetLadderAsync(user, RoleLevel.Premium, proExpiresAt);

    private async Task ElevateToProAsync(Guid user, DateTimeOffset? proExpiresAt = null) =>
        await SetLadderAsync(user, RoleLevel.Pro, proExpiresAt);

    private async Task SetLadderAsync(Guid user, RoleLevel level, DateTimeOffset? proExpiresAt)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var entity = (await users.FindByIdAsync(user.ToString())).ShouldNotBeNull();
        foreach (var role in Roles.StoredRolesFor(level))
        {
            if (!await roles.RoleExistsAsync(role))
            {
                (await roles.CreateAsync(new IdentityRole<Guid>(role))).Succeeded.ShouldBeTrue();
            }
        }

        var current = await users.GetRolesAsync(entity);
        (await users.RemoveFromRolesAsync(entity, current)).Succeeded.ShouldBeTrue();
        (await users.AddToRolesAsync(entity, Roles.StoredRolesFor(level))).Succeeded.ShouldBeTrue();
        entity.ProExpiresAt = proExpiresAt?.UtcDateTime;
        (await users.UpdateAsync(entity)).Succeeded.ShouldBeTrue();
    }
}

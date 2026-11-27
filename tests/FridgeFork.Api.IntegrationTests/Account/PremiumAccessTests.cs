using System.Net;
using System.Security.Claims;

using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Auth;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// The Premium rung: a Premium account passes the Pro and Premium policies (and everything below), a Pro account does not
/// pass the Premium policy, and an expired Premium plan drops both paid roles at the next sign-in, so the account gets
/// the User features. <c>GET /me</c> reports the level and the capabilities.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class PremiumAccessTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string ProSearch = "/api/v1/recipes/search";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A Premium account as the admin grant stores it: Premium, Pro and User roles, and an optional plan expiry.</summary>
    private async Task<TestUser> PremiumAccountAsync(DateTime? proExpiresAt)
    {
        var user = await App.CreateUserAsync(Roles.Premium, enrolled: false);

        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        foreach (var role in new[] { Roles.Pro, Roles.User })
        {
            if (!await roles.RoleExistsAsync(role))
            {
                (await roles.CreateAsync(new IdentityRole<Guid>(role))).Succeeded.ShouldBeTrue();
            }
        }

        var entity = (await users.FindByIdAsync(user.Id.ToString())).ShouldNotBeNull();
        (await users.AddToRolesAsync(entity, [Roles.Pro, Roles.User])).Succeeded.ShouldBeTrue();
        entity.ProExpiresAt = proExpiresAt;
        (await users.UpdateAsync(entity)).Succeeded.ShouldBeTrue();
        return user;
    }

    private static ClaimsPrincipal PrincipalOf(params string[] roles) =>
        new(new ClaimsIdentity(roles.Select(r => new Claim(AuthClaims.Role, r)), "test"));

    private async Task<bool> PassesAsync(string policy, params string[] roles)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(PrincipalOf(roles), null, policy);
        return result.Succeeded;
    }

    // ---------------------------------------------------------------- the policies

    [Fact]
    public async Task APremiumPrincipal_PassesThePremiumAndTheProPolicy()
    {
        await StartAsync();
        var premium = new[] { Roles.Premium, Roles.Pro, Roles.User };

        (await PassesAsync(AuthPolicies.Premium, premium)).ShouldBeTrue();
        (await PassesAsync(AuthPolicies.Pro, premium)).ShouldBeTrue();
    }

    [Fact]
    public async Task AProPrincipal_DoesNotPassThePremiumPolicy_ButPassesPro()
    {
        await StartAsync();
        var pro = new[] { Roles.Pro, Roles.User };

        (await PassesAsync(AuthPolicies.Premium, pro)).ShouldBeFalse();
        (await PassesAsync(AuthPolicies.Pro, pro)).ShouldBeTrue();
    }

    [Fact]
    public async Task AUserPrincipal_PassesNeitherPaidPolicy()
    {
        await StartAsync();

        (await PassesAsync(AuthPolicies.Premium, Roles.User)).ShouldBeFalse();
        (await PassesAsync(AuthPolicies.Pro, Roles.User)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(Roles.Admin)]
    [InlineData(Roles.SuperAdmin)]
    public async Task AdminAndSuperAdmin_PassThePremiumPolicy(string role)
    {
        await StartAsync();
        var stored = Roles.StoredRolesFor(role == Roles.SuperAdmin ? RoleLevel.SuperAdmin : RoleLevel.Admin);

        (await PassesAsync(AuthPolicies.Premium, [.. stored])).ShouldBeTrue();
    }

    // ---------------------------------------------------------------- over HTTP

    [Fact]
    public async Task APremiumAccount_MayUseAProEndpoint_OverHttp()
    {
        await StartAsync();
        var user = await PremiumAccountAsync(proExpiresAt: null);
        var session = await App.LoginAsync(user);

        using var response = await App.GetAsync(ProSearch, session.AccessToken);

        // Authorised: any answer other than 401 or 403 (the search itself may reject empty parameters).
        response.StatusCode.ShouldNotBe(HttpStatusCode.Unauthorized);
        response.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AUser_MayUseTheCatalogueSearch_BecauseSearchIsOpenToEverySignedInPlan()
    {
        await StartAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync(Roles.User, enrolled: false));

        using var response = await App.GetAsync(ProSearch, session.AccessToken);

        response.StatusCode.ShouldNotBe(HttpStatusCode.Unauthorized);
        response.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AGuest_IsRefusedTheCatalogueSearch_401()
    {
        await StartAsync();

        using var response = await App.GetAsync(ProSearch);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GetMe_ForAnActivePremium_ReportsPremiumAndTheProCapabilities()
    {
        await StartAsync();
        var expiry = App.Clock.GetUtcNow().UtcDateTime.AddMonths(1);
        var user = await PremiumAccountAsync(expiry);
        var session = await App.LoginAsync(user);

        using var response = await App.GetAsync("/api/v1/me", session.AccessToken);
        var me = await TestApp.JsonAsync(response);

        me.GetProperty("roleLevel").GetString().ShouldBe("premium");
        me.GetProperty("proExpiresAt").ValueKind.ShouldNotBe(System.Text.Json.JsonValueKind.Null);

        var caps = me.GetProperty("capabilities");
        caps.GetProperty("canSpinRecipes").GetBoolean().ShouldBeTrue();
        caps.GetProperty("canSaveMenus").GetBoolean().ShouldBeTrue();
        caps.GetProperty("canWebSearch").GetBoolean().ShouldBeTrue();
        caps.GetProperty("canSearchCatalogue").GetBoolean().ShouldBeTrue();
        caps.GetProperty("savedRecipeLimit").GetInt32().ShouldBe(99, "Premium keeps up to 99 saved recipes");
        caps.GetProperty("savedMenuLimit").GetInt32().ShouldBe(99);
        caps.GetProperty("recipeSpinLimit").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null, "unlimited spins");
        caps.GetProperty("menuSpinLimit").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        caps.GetProperty("recipePrint").GetString().ShouldBe("any");
        caps.GetProperty("canPrintShoppingList").GetBoolean().ShouldBeTrue();
        caps.GetProperty("canManageUsers").GetBoolean().ShouldBeFalse();
        caps.GetProperty("canManageAdmins").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task AnExpiredPremium_LosesPremiumAndPro_AtTheNextSignIn()
    {
        await StartAsync();
        // The plan ended yesterday (seeded in the past: moving the mutable clock would also end the session).
        var user = await PremiumAccountAsync(proExpiresAt: App.Clock.GetUtcNow().UtcDateTime.AddDays(-1));

        // The next sign-in carries only the User role.
        var session = await App.LoginAsync(user);

        using var me = await App.GetAsync("/api/v1/me", session.AccessToken);
        var json = await TestApp.JsonAsync(me);
        json.GetProperty("roleLevel").GetString().ShouldBe("user");
        var caps = json.GetProperty("capabilities");
        caps.GetProperty("canSpinRecipes").GetBoolean().ShouldBeTrue("a Free account has one spin");
        caps.GetProperty("recipeSpinLimit").GetInt32().ShouldBe(1, "the Free limit, not the Premium one");
        caps.GetProperty("savedRecipeLimit").GetInt32().ShouldBe(1);
        caps.GetProperty("recipePrint").GetString().ShouldBe("none");
        caps.GetProperty("canUseShoppingList").GetBoolean().ShouldBeTrue("the User features stay");

        using var search = await App.GetAsync(ProSearch, session.AccessToken);
        search.StatusCode.ShouldNotBe(HttpStatusCode.Forbidden, "search is open to every signed-in user");
    }

    [Fact]
    public async Task APremiumWithoutAnExpiry_StaysPremium()
    {
        await StartAsync();
        var user = await PremiumAccountAsync(proExpiresAt: null);

        var session = await App.LoginAsync(user);

        var json = await TestApp.JsonAsync(await App.GetAsync("/api/v1/me", session.AccessToken));
        json.GetProperty("roleLevel").GetString().ShouldBe("premium");
    }
}

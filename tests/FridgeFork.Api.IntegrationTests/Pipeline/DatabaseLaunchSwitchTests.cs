using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// The launch switch with real accounts: while <c>Launch:Public=false</c> guests get 403 <c>prelaunch</c>, admins (the
/// reviewers working in the pre-launch environment) get through, and sign-in, site-status, health and
/// <c>/admin/*</c> are never behind it.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class DatabaseLaunchSwitchTests(SqlServerFixture database) : DatabaseTest(database)
{
    private static readonly IReadOnlyDictionary<string, string?> Prelaunch = new Dictionary<string, string?> { ["Launch:Public"] = "false" };

    [Fact]
    public async Task Prelaunch_Guests_Get403Prelaunch_OnTheGuestEndpoints()
    {
        await StartAsync(settings: Prelaunch);

        using var products = await App.GetAsync("/api/v1/products?search=a");
        using var recipe = await App.GetAsync("/api/v1/recipes/anything");
        using var suggestions = await App.PostAsync("/api/v1/suggestions", new { items = Array.Empty<object>() });

        await products.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "prelaunch");
        await recipe.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "prelaunch");
        await suggestions.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "prelaunch");
    }

    [Fact]
    public async Task Prelaunch_ANormalUser_IsStillAGuestAsFarAsTheSwitchGoes()
    {
        // Product search is the one guest endpoint every signed-in account may use before launch (the product picker of the
        // recipe form, RequireLaunched(allowSignedIn: true)); the recipe page and the suggestions stay behind the switch.
        await StartAsync(settings: Prelaunch);
        var session = await App.LoginAsync(await App.CreateUserAsync());

        using var recipe = await App.GetAsync("/api/v1/recipes/anything", session.AccessToken);
        using var suggestions = await App.SendAsync(HttpMethod.Post, "/api/v1/suggestions", new { items = Array.Empty<object>() }, session.AccessToken);

        await recipe.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "prelaunch");
        await suggestions.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "prelaunch");
    }

    [Fact]
    public async Task Prelaunch_ANormalUser_CanSearchProducts_ForTheRecipeFormPicker()
    {
        await StartAsync(settings: Prelaunch);
        var session = await App.LoginAsync(await App.CreateUserAsync());

        using var products = await App.GetAsync("/api/v1/products?search=a", session.AccessToken);

        products.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Prelaunch_AnAdmin_ReachesTheGuestEndpoints()
    {
        await StartAsync(settings: Prelaunch);
        var session = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));

        using var products = await App.GetAsync("/api/v1/products?search=a", session.AccessToken);

        products.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Prelaunch_SignInRefreshAndMe_AreNotBehindTheSwitch()
    {
        await StartAsync(settings: Prelaunch);
        var user = await App.CreateUserAsync();

        var session = await App.LoginAsync(user);
        using var refresh = await App.RefreshAsync(session.RefreshToken);
        using var me = await App.GetAsync("/api/v1/me", session.AccessToken);

        refresh.StatusCode.ShouldBe(HttpStatusCode.OK);
        me.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Prelaunch_SiteStatus_SaysNotPublic_AndHealthIsOpen()
    {
        await StartAsync(settings: Prelaunch);

        using var status = await App.GetAsync("/api/v1/site-status");
        using var health = await App.GetAsync("/health");

        status.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(status);
        json.GetProperty("isPublic").GetBoolean().ShouldBeFalse();
        json.GetProperty("catalogueReady").GetBoolean().ShouldBeTrue();
        status.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store");
        health.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Prelaunch_TheAdminReviewEndpoints_AndTheOpsKey_AreNotBehindTheSwitch()
    {
        await StartAsync(settings: Prelaunch);
        var session = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));

        using var queue = await App.GetAsync("/api/v1/admin/review-queue", session.AccessToken);
        using var goLive = await App.GetAsync("/api/v1/admin/go-live-status", headers: new Dictionary<string, string> { ["X-Ops-Key"] = DbApiFactory.OpsKey });

        queue.StatusCode.ShouldBe(HttpStatusCode.OK);
        goLive.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Launched_Guests_ReachTheGuestEndpoints_WithoutAnAccount()
    {
        await StartAsync(settings: new Dictionary<string, string?> { ["Launch:Public"] = "true" });

        using var products = await App.GetAsync("/api/v1/products?search=a");
        using var status = await App.GetAsync("/api/v1/site-status");

        products.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(status)).GetProperty("isPublic").GetBoolean().ShouldBeTrue();
    }
}

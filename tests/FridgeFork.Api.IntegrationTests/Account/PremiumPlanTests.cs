using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// The Premium plans over the wire: <c>GET /plans</c> (prices, following the configuration), sign-up and
/// <c>PUT /me/plan-request</c> accepting <c>premiumMonthly</c> and <c>premiumYearly</c>, and an admin being refused a
/// paid plan request (403 <c>plan-not-applicable</c>).
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class PremiumPlanTests(SqlServerFixture database) : AccountTestBase(database)
{
    private const string PlanRequestPath = "/api/v1/me/plan-request";

    [Fact]
    public async Task Plans_ListsTheProAndThePremiumPrices()
    {
        await StartAccountAsync();

        using var response = await App.GetAsync("/api/v1/plans");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("currency").GetString().ShouldBe("EUR");

        var premiumMonthly = json.GetProperty("premiumMonthly");
        premiumMonthly.GetProperty("plan").GetString().ShouldBe("premiumMonthly");
        premiumMonthly.GetProperty("price").GetDecimal().ShouldBe(99m);
        premiumMonthly.GetProperty("period").GetString().ShouldBe("month");

        var premiumYearly = json.GetProperty("premiumYearly");
        premiumYearly.GetProperty("plan").GetString().ShouldBe("premiumYearly");
        premiumYearly.GetProperty("price").GetDecimal().ShouldBe(1068m, "89 a month, charged at checkout as 1,068 a year");
        premiumYearly.GetProperty("monthlyEquivalent").GetDecimal().ShouldBe(89m);
        premiumYearly.GetProperty("discountPercent").GetDecimal().ShouldBe(10m);

        json.GetProperty("proMonthly").GetProperty("price").GetDecimal().ShouldBe(4.99m);
        json.GetProperty("proYearly").GetProperty("price").GetDecimal().ShouldBe(53.89m);
    }

    [Fact]
    public async Task Plans_FollowTheConfiguredPremiumPrice_WhileTheYearlyPriceIsFixed()
    {
        await StartAccountAsync(new Dictionary<string, string?> { ["Plans:PremiumMonthlyPrice"] = "12" });

        var json = await TestApp.JsonAsync(await App.GetAsync("/api/v1/plans"));

        json.GetProperty("premiumMonthly").GetProperty("price").GetDecimal().ShouldBe(12m);
        json.GetProperty("premiumYearly").GetProperty("price").GetDecimal().ShouldBe(1068m, "the yearly price is 89 a month, not a discount of the monthly one");
        json.GetProperty("premiumYearly").GetProperty("monthlyEquivalent").GetDecimal().ShouldBe(89m);
        json.GetProperty("proMonthly").GetProperty("price").GetDecimal().ShouldBe(4.99m);
    }

    [Fact]
    public async Task Plans_ReportTheLimitsOfFreeProAndPremium()
    {
        await StartAccountAsync();

        var limits = (await TestApp.JsonAsync(await App.GetAsync("/api/v1/plans"))).GetProperty("limits");

        limits.GetProperty("free").GetProperty("recipeSpins").GetInt32().ShouldBe(1);
        limits.GetProperty("free").GetProperty("savedRecipes").GetInt32().ShouldBe(1);
        limits.GetProperty("free").GetProperty("snapPhotos").GetInt32().ShouldBe(0);
        limits.GetProperty("pro").GetProperty("recipeSpins").GetInt32().ShouldBe(5);
        limits.GetProperty("pro").GetProperty("savedMenus").GetInt32().ShouldBe(3);
        limits.GetProperty("pro").GetProperty("snapPhotos").GetInt32().ShouldBe(3);
        limits.GetProperty("premium").GetProperty("recipeSpins").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        limits.GetProperty("premium").GetProperty("savedRecipes").GetInt32().ShouldBe(99);
    }

    [Theory]
    [InlineData("premiumMonthly")]
    [InlineData("premiumYearly")]
    public async Task SignUp_AcceptsAPremiumPlan_AsARequest_AndTheAccountStartsAsUser(string plan)
    {
        await StartAccountAsync();

        var user = await RegisterAsync(change: body => body["plan"] = plan);

        var me = await MeAsync(user.AccessToken);
        me.GetProperty("requestedPlan").GetString().ShouldBe(plan);
        me.GetProperty("roleLevel").GetString().ShouldBe("user", "asking is not having");
    }

    [Theory]
    [InlineData("premiumMonthly")]
    [InlineData("premiumYearly")]
    public async Task PlanRequest_AcceptsAPremiumPlan(string plan)
    {
        await StartAccountAsync();
        var user = await RegisterAsync(change: body => body["plan"] = "free");

        using var response = await PutAsync(PlanRequestPath, new { plan }, user.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(response)).GetProperty("requestedPlan").GetString().ShouldBe(plan);
    }

    [Fact]
    public async Task PlanRequest_CanSwitchBetweenProAndPremium_AndBackToFree()
    {
        await StartAccountAsync();
        var user = await RegisterAsync(change: body => body["plan"] = "free");

        var values = new List<string>();
        foreach (var plan in new[] { "premiumMonthly", "proYearly", "premiumYearly", "free" })
        {
            using var response = await PutAsync(PlanRequestPath, new { plan }, user.AccessToken);
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            values.Add((await TestApp.JsonAsync(response)).GetProperty("requestedPlan").GetString()!);
        }

        values.ShouldBe(["premiumMonthly", "proYearly", "premiumYearly", "none"]);
    }

    [Fact]
    public async Task PlanRequest_AnUnknownPlan_IsA400()
    {
        await StartAccountAsync();
        var user = await RegisterAsync(change: body => body["plan"] = "free");

        using var response = await PutAsync(PlanRequestPath, new { plan = "premiumWeekly" }, user.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await MeAsync(user.AccessToken)).GetProperty("requestedPlan").GetString().ShouldBe("none", "unchanged");
    }

    [Fact]
    public async Task AnAdmin_CannotRequestPremium_403PlanNotApplicable_ButMayCancel()
    {
        await StartAccountAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var session = await App.LoginAdminAsync(admin);

        using var refused = await PutAsync(PlanRequestPath, new { plan = "premiumMonthly" }, session.AccessToken);
        using var cancelled = await PutAsync(PlanRequestPath, new { plan = "free" }, session.AccessToken);

        var problem = await refused.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("plan-not-applicable");
        cancelled.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}

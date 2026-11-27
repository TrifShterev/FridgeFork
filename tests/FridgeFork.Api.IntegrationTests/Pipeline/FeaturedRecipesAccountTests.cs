using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// <c>GET /api/v1/recipes/featured</c> with real accounts over SQL Server, before launch (<c>Launch:Public=false</c>):
/// an admin (a reviewer in the pre-launch environment) gets 200 with no-store, a normal signed-in user gets 403
/// <c>prelaunch</c> (the featured list is a guest endpoint, not one signed-in accounts may use before launch).
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class FeaturedRecipesAccountTests(SqlServerFixture database) : DatabaseTest(database)
{
    private static readonly IReadOnlyDictionary<string, string?> Prelaunch = new Dictionary<string, string?> { ["Launch:Public"] = "false" };

    [Fact]
    public async Task Prelaunch_AnAdmin_GetsTheFeaturedRecipes()
    {
        await StartAsync(settings: Prelaunch);
        var session = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));

        using var response = await App.GetAsync("/api/v1/recipes/featured?lang=en&count=3", session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store");
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("items").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Array);
    }

    [Fact]
    public async Task Prelaunch_ANormalSignedInUser_Gets403Prelaunch()
    {
        await StartAsync(settings: Prelaunch);
        var session = await App.LoginAsync(await App.CreateUserAsync());

        using var response = await App.GetAsync("/api/v1/recipes/featured?lang=en", session.AccessToken);

        await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "prelaunch");
    }
}

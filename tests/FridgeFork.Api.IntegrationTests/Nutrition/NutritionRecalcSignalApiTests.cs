using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Nutrition;

/// <summary>The start-up drain and a change that only marks rows stale, over the real database (T1.3).</summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class NutritionRecalcSignalApiTests(SqlServerFixture database) : DatabaseTest(database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task StartNutritionAsync(bool recalc) =>
        await StartAsync(
            ShoppingSeed.SeedAsync,
            new Dictionary<string, string?> { ["Nutrition:RecalcEnabled"] = recalc ? "true" : "false" });

    /// <summary>Soup uses tomato.</summary>
    private async Task ChangeTomatoPackAsync()
    {
        var admin = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));
        using var response = await App.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/products/{ShoppingSeed.Tomato}/catalogue-hints?lang=en",
            new { typicalPack = new { unit = "gram", amount = 400m }, removeTypicalPack = false, approve = true },
            admin.AccessToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    private async Task<(bool Stale, DateTime CalculatedAt)?> SoupRowAsync()
    {
        await using var db = Database.CreateDbContext();
        var row = await db.RecipeNutrition.AsNoTracking().SingleOrDefaultAsync(n => n.RecipeId == ShoppingSeed.Soup, Token);
        return row is null ? null : (row.IsStale, row.CalculatedAt);
    }

    private async Task<DateTime> UntilFreshAsync(DateTime after)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            if (await SoupRowAsync() is { Stale: false } row && row.CalculatedAt > after)
            {
                return row.CalculatedAt;
            }

            (DateTime.UtcNow < deadline).ShouldBeTrue("the soup's nutrition was not recalculated");
            await Task.Delay(50, Token);
        }
    }

    [Fact]
    public async Task TheStartUpDrain_FillsMissingRows_AndATypicalPackChangeIsRecalculatedOnItsSignal()
    {
        await StartNutritionAsync(recalc: true);
        var first = await UntilFreshAsync(DateTime.MinValue);

        await ChangeTomatoPackAsync();

        await UntilFreshAsync(first);
    }

    [Fact]
    public async Task WithRecalcOff_APackChangeLeavesTheRowStale_AndTheJobSaysDisabled()
    {
        await StartNutritionAsync(recalc: false);
        var before = DateTime.UtcNow.AddDays(-1);
        await using (var db = Database.CreateDbContext())
        {
            db.RecipeNutrition.Add(new FridgeFork.Domain.Nutrition.RecipeNutrition
            {
                RecipeId = ShoppingSeed.Soup,
                CalcVersion = 1,
                InputHash = new byte[32],
                Status = FridgeFork.Domain.Nutrition.NutritionStatus.Low,
                BaseServings = 4,
                LinesTotal = 3,
                CalculatedAt = before,
            });
            await db.SaveChangesAsync(Token);
        }

        await ChangeTomatoPackAsync();
        using var job = await App.SendAsync(
            HttpMethod.Post, "/api/v1/ops/jobs/nutrition-recalc", headers: new Dictionary<string, string> { ["X-Ops-Key"] = DbApiFactory.OpsKey });

        (await TestApp.JsonAsync(job)).GetProperty("enabled").GetBoolean().ShouldBeFalse();
        (await SoupRowAsync()).ShouldNotBeNull().Stale.ShouldBeTrue();
    }
}

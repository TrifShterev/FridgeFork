using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Spins;

/// <summary>
/// The plan-level helpers of the spin and saves tests: an account of a plan level holds the roles that level stores
/// (Pro: Pro + User), and the API starts on the shopping seed (products and recipes).
/// </summary>
public abstract class PlanApiTestBase(SqlServerFixture database) : DatabaseTest(database)
{
    protected static CancellationToken Token => TestContext.Current.CancellationToken;

    protected const string SuggestionsUrl = "/api/v1/suggestions";

    protected Task StartSeededAsync(IReadOnlyDictionary<string, string?>? settings = null) =>
        StartAsync(ShoppingSeed.SeedAsync, settings);

    /// <summary>An account at <paramref name="level"/>: its top role and every lower role the ladder stores, signed in.</summary>
    protected async Task<(TestUser User, ApiSession Session)> SignedInAsync(RoleLevel level)
    {
        var stored = Roles.StoredRolesFor(level);
        var user = await App.CreateUserAsync(stored[0]);
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            var entity = (await users.FindByIdAsync(user.Id.ToString())).ShouldNotBeNull();
            foreach (var role in stored.Skip(1))
            {
                if (!await roles.RoleExistsAsync(role))
                {
                    (await roles.CreateAsync(new IdentityRole<Guid>(role))).Succeeded.ShouldBeTrue();
                }

                (await users.AddToRoleAsync(entity, role)).Succeeded.ShouldBeTrue();
            }
        }

        var session = level >= RoleLevel.Admin ? await App.LoginAdminAsync(user) : await App.LoginAsync(user);
        return (user, session);
    }

    /// <summary>Charges a spin <paramref name="ago"/> before now straight into the ledger (no clock jump: the host's sessions end when the clock moves).</summary>
    protected async Task SeedSpinAsync(Guid user, TimeSpan ago)
    {
        await using var db = Database.CreateDbContext();
        db.SpinUses.Add(new SpinUse
        {
            UserId = user,
            Kind = SpinUse.RecipeKind,
            QueryKey = new byte[32],
            Round = 1,
            At = App.Clock.GetUtcNow().UtcDateTime - ago,
        });
        await db.SaveChangesAsync(Token);
    }

    protected static object Fridge(params Guid[] products) => products.Select(p => new { productId = p }).ToArray();

    /// <summary>POST /suggestions with the given rounds (bearer optional).</summary>
    protected Task<HttpResponseMessage> SuggestAsync(string? bearer, int recipeRound = 0, int menuRound = 0, params Guid[] products)
    {
        var items = products.Length == 0 ? FridgeA : products;
        return App.PostAsync(SuggestionsUrl, new { items = Fridge(items), recipeRound, menuRound }, bearer);
    }

    protected static readonly Guid[] FridgeA = [ShoppingSeed.Tomato, ShoppingSeed.Egg, ShoppingSeed.Flour];

    protected static readonly Guid[] FridgeB = [ShoppingSeed.Milk, ShoppingSeed.Salt, ShoppingSeed.Basil];
}

[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class SpinApiTests(SqlServerFixture database) : PlanApiTestBase(database)
{
    private async Task<HttpResponseMessage> RecipeSpinAsync(string? bearer, int round, params Guid[] products) =>
        await SuggestAsync(bearer, recipeRound: round, products: products.Length == 0 ? FridgeA : products);

    // ---------------------------------------------------------------- round 0 and the guest

    [Fact]
    public async Task RoundZero_IsFreeForAGuest()
    {
        await StartSeededAsync();

        using var response = await SuggestAsync(bearer: null);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task AGuest_SpinningAboveRoundZero_Is401()
    {
        await StartSeededAsync();

        using var recipe = await SuggestAsync(bearer: null, recipeRound: 1);
        using var menu = await SuggestAsync(bearer: null, menuRound: 1);

        recipe.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        menu.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---------------------------------------------------------------- the free plan

    [Fact]
    public async Task AFreeAccount_HasOneRecipeSpinAndOneMenuSpin_ThenA429()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);

        using var first = await SuggestAsync(session.AccessToken, recipeRound: 1);
        using var menu = await SuggestAsync(session.AccessToken, menuRound: 1);
        using var second = await SuggestAsync(session.AccessToken, recipeRound: 2);

        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync(Token));
        menu.StatusCode.ShouldBe(HttpStatusCode.OK, "the menu section has its own spin");
        second.StatusCode.ShouldBe((HttpStatusCode)429, await second.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task The429_HasTheSpinProblemShape_AndARetryAfterHeader()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);
        using (await SuggestAsync(session.AccessToken, recipeRound: 1))
        {
        }

        using var refused = await SuggestAsync(session.AccessToken, recipeRound: 2);

        var problem = await refused.ShouldBeProblemAsync((HttpStatusCode)429, "spin-quota-exceeded");
        problem.GetProperty("code").GetString().ShouldBe("spin-quota-exceeded");
        problem.GetProperty("section").GetString().ShouldBe("recipe");
        problem.GetProperty("limit").GetInt32().ShouldBe(1);
        problem.GetProperty("used").GetInt32().ShouldBe(1);
        problem.GetProperty("resetsAt").GetDateTimeOffset().ShouldBeGreaterThan(App.Clock.GetUtcNow());
        problem.GetProperty("retryAfterSeconds").GetInt32().ShouldBeInRange(1, 86400);
        refused.Headers.RetryAfter.ShouldNotBeNull();
        refused.Headers.RetryAfter!.Delta.ShouldNotBeNull().ShouldBeGreaterThan(TimeSpan.Zero);
    }

    [Fact]
    public async Task TheSameSearchAndRound_IsFree_EvenAtTheLimit()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);
        using (await SuggestAsync(session.AccessToken, recipeRound: 1))
        {
        }

        using var rewind = await SuggestAsync(session.AccessToken, recipeRound: 1);

        rewind.StatusCode.ShouldBe(HttpStatusCode.OK, "rewind and reload do not cost a second spin");
    }

    [Fact]
    public async Task ANewFridge_IsChargedAgain_AndRefusedAtTheLimit()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);
        using (await SuggestAsync(session.AccessToken, recipeRound: 1, products: FridgeA))
        {
        }

        using var newFridge = await SuggestAsync(session.AccessToken, recipeRound: 1, products: FridgeB);

        newFridge.StatusCode.ShouldBe((HttpStatusCode)429);
    }

    [Fact]
    public async Task ASearchOfTheSameProductsWithAnotherOrder_IsTheSameSearch()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);
        using (await SuggestAsync(session.AccessToken, recipeRound: 1, products: FridgeA))
        {
        }

        using var reordered = await SuggestAsync(session.AccessToken, recipeRound: 1, products: [FridgeA[2], FridgeA[0], FridgeA[1]]);

        reordered.StatusCode.ShouldBe(HttpStatusCode.OK, "the product order does not change the search");
    }

    // ---------------------------------------------------------------- Pro and Premium

    [Fact]
    public async Task AProAccount_HasFiveRecipeSpins_ThenA429()
    {
        await StartSeededAsync(SmallProCaps.Settings);
        var (_, session) = await SignedInAsync(RoleLevel.Pro);

        var statuses = new List<HttpStatusCode>();
        for (var round = 1; round <= 6; round++)
        {
            using var response = await RecipeSpinAsync(session.AccessToken, round);
            statuses.Add(response.StatusCode);
        }

        statuses.ShouldBe([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, (HttpStatusCode)429]);
    }

    [Fact]
    public async Task AProAccount_HasFiveMenuSpins_ThenA429()
    {
        await StartSeededAsync(SmallProCaps.Settings);
        var (_, session) = await SignedInAsync(RoleLevel.Pro);

        var statuses = new List<HttpStatusCode>();
        for (var round = 1; round <= 6; round++)
        {
            using var response = await SuggestAsync(session.AccessToken, menuRound: round, products: FridgeA);
            statuses.Add(response.StatusCode);
        }

        statuses.Last().ShouldBe((HttpStatusCode)429);
        statuses.Take(5).ShouldAllBe(s => s == HttpStatusCode.OK);
    }

    private async Task<int> UsedAsync(string token, string section)
    {
        using var response = await App.GetAsync("/api/v1/me/spins/quota", token);
        var json = await TestApp.JsonAsync(response);
        return json.GetProperty(section).GetProperty("used").GetInt32();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AProAccount_WithTheDefaultLimits_CountsEveryNewRound_ReplaysAreFree_AndThe10thIs429(bool menus)
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var section = menus ? "menus" : "recipes";

        async Task<HttpResponseMessage> Spin(int round) => menus
            ? await SuggestAsync(session.AccessToken, menuRound: round, products: FridgeA)
            : await RecipeSpinAsync(session.AccessToken, round);

        for (var round = 1; round <= 7; round++)
        {
            using var response = await Spin(round);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, $"round {round}");
            (await UsedAsync(session.AccessToken, section)).ShouldBe(round);
        }

        for (var round = 1; round <= 7; round++)
        {
            using var replay = await Spin(round);
            replay.StatusCode.ShouldBe(HttpStatusCode.OK, $"replay {round}");
        }

        using var quota = await App.GetAsync("/api/v1/me/spins/quota", session.AccessToken);
        var current = (await TestApp.JsonAsync(quota)).GetProperty(section);
        current.GetProperty("limit").GetInt32().ShouldBe(9);
        current.GetProperty("used").GetInt32().ShouldBe(7);
        current.GetProperty("remaining").GetInt32().ShouldBe(2);

        using var eighth = await Spin(8);
        eighth.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await UsedAsync(session.AccessToken, section)).ShouldBe(8);
        using var ninth = await Spin(9);
        ninth.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await UsedAsync(session.AccessToken, section)).ShouldBe(9);
        using var tenth = await Spin(10);
        await tenth.ShouldBeProblemAsync((HttpStatusCode)429, "spin-quota-exceeded");
    }

    [Fact]
    public async Task MenusAndRecipes_AreCountedSeparately()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);

        for (var round = 1; round <= 3; round++)
        {
            using var response = await SuggestAsync(session.AccessToken, menuRound: round, products: FridgeA);
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using var recipe = await RecipeSpinAsync(session.AccessToken, 1);
        recipe.StatusCode.ShouldBe(HttpStatusCode.OK);

        (await UsedAsync(session.AccessToken, "menus")).ShouldBe(3);
        (await UsedAsync(session.AccessToken, "recipes")).ShouldBe(1);
    }

    [Fact]
    public async Task AnEmptyMenuRound_IsStillCharged()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);

        using var response = await SuggestAsync(session.AccessToken, menuRound: 1, products: [ShoppingSeed.Salt]);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(response)).GetProperty("hasMoreMenus").GetBoolean().ShouldBeFalse();
        (await UsedAsync(session.AccessToken, "menus")).ShouldBe(1);
    }

    [Fact]
    public async Task APremiumAccount_HasNoSpinLimit()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Premium);

        for (var round = 1; round <= 12; round++)
        {
            using var response = await RecipeSpinAsync(session.AccessToken, round);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, $"round {round}");
        }
    }

    [Fact]
    public async Task AnAdmin_HasNoSpinLimit()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Admin);

        for (var round = 1; round <= 7; round++)
        {
            using var response = await SuggestAsync(session.AccessToken, menuRound: round, products: FridgeA);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, $"menu round {round}");
        }
    }

    // ---------------------------------------------------------------- the rolling window

    [Fact]
    public async Task ASpinOlderThan24Hours_NoLongerCounts_SoASpinIsFreeAgain()
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.User);
        await SeedSpinAsync(user.Id, TimeSpan.FromHours(25));

        using var later = await SuggestAsync(session.AccessToken, recipeRound: 2);

        later.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ASpinThirteenHoursOld_StillHoldsTheWindow()
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.User);
        await SeedSpinAsync(user.Id, TimeSpan.FromHours(13));

        using var still = await SuggestAsync(session.AccessToken, recipeRound: 2);

        still.StatusCode.ShouldBe((HttpStatusCode)429);
    }

    // ---------------------------------------------------------------- GET /me/spins/quota

    [Fact]
    public async Task TheQuota_ReportsTheLimitUsageAndReset()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);
        using (await SuggestAsync(session.AccessToken, recipeRound: 1))
        {
        }

        using var response = await App.GetAsync("/api/v1/me/spins/quota", session.AccessToken);
        var json = await TestApp.JsonAsync(response);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var recipes = json.GetProperty("recipes");
        recipes.GetProperty("limit").GetInt32().ShouldBe(1);
        recipes.GetProperty("used").GetInt32().ShouldBe(1);
        recipes.GetProperty("remaining").GetInt32().ShouldBe(0);
        recipes.GetProperty("resetsAt").GetDateTimeOffset().ShouldBe(App.Clock.GetUtcNow().AddHours(24), TimeSpan.FromMinutes(1));

        var menus = json.GetProperty("menus");
        menus.GetProperty("limit").GetInt32().ShouldBe(1);
        menus.GetProperty("used").GetInt32().ShouldBe(0);
        menus.GetProperty("remaining").GetInt32().ShouldBe(1);
        menus.GetProperty("resetsAt").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task TheQuota_OfAPremium_HasNullLimitAndRemaining()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Premium);

        var json = await TestApp.JsonAsync(await App.GetAsync("/api/v1/me/spins/quota", session.AccessToken));

        json.GetProperty("recipes").GetProperty("limit").ValueKind.ShouldBe(JsonValueKind.Null);
        json.GetProperty("recipes").GetProperty("remaining").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task TheQuota_IsRefusedForAGuest_With401()
    {
        await StartSeededAsync();

        using var response = await App.GetAsync("/api/v1/me/spins/quota");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task TheSpinLimits_FollowTheConfiguredTiers()
    {
        await StartSeededAsync(new Dictionary<string, string?> { ["Limits:Free:RecipeSpins"] = "2" });
        var (_, session) = await SignedInAsync(RoleLevel.User);

        using (await SuggestAsync(session.AccessToken, recipeRound: 1)) { }
        using (await SuggestAsync(session.AccessToken, recipeRound: 2)) { }
        using var third = await SuggestAsync(session.AccessToken, recipeRound: 3);

        third.StatusCode.ShouldBe((HttpStatusCode)429);
    }
}

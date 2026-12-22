using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Api.IntegrationTests.Spins;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Nutrition;

/// <summary>
/// Nutrition on the public API (nutrition plan sections 5.4, 7.1, 9): the recipe page and the cards with the <c>nutrition</c>
/// switch on and off, the hidden rows for Admin and above, and the Admin recipe detail and hide routes. Recipes: soup (High by
/// default, 240 kcal per serving), pasta (Medium, 300), cake (Low, 200), stew (no row). Soup, pasta and cake are indexable.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class RecipeNutritionApiTests(SqlServerFixture database) : PlanApiTestBase(database)
{
    private static readonly Dictionary<string, string?> On = new() { ["Nutrition:Enabled"] = "true" };

    private static RecipeNutrition Row(Guid recipe, NutritionStatus status, decimal kcal, bool needsReview = false, bool hidden = false) => new()
    {
        RecipeId = recipe,
        CalcVersion = 1,
        InputHash = Enumerable.Repeat((byte)7, 32).ToArray(),
        Status = status,
        EnergyKcal = kcal,
        ProteinG = kcal / 20m,
        CarbohydrateG = kcal / 8m,
        FatG = kcal / 30m,
        FibreG = 0.3m,
        SugarsG = kcal / 40m,
        SaltG = 1m,
        BaseServings = 4,
        LinesTotal = 3,
        LinesCalculated = status == NutritionStatus.Low ? 1 : 3,
        NeedsReview = needsReview,
        HiddenByAdmin = hidden,
        HiddenAt = hidden ? DateTime.UtcNow : null,
        CalculatedAt = DateTime.UtcNow,
    };

    private Task StartNutritionAsync(
        bool enabled,
        NutritionStatus soup = NutritionStatus.High,
        bool soupNeedsReview = false,
        bool soupHidden = false) =>
        StartAsync(
            async db =>
            {
                await ShoppingSeed.SeedAsync(db);
                await db.Recipes.Where(r => r.Id == ShoppingSeed.Soup || r.Id == ShoppingSeed.Pasta || r.Id == ShoppingSeed.Cake)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.ContentSource, ContentSource.Kaggle), Token);
                db.RecipeNutrition.AddRange(
                    Row(ShoppingSeed.Soup, soup, 960m, soupNeedsReview, soupHidden),
                    Row(ShoppingSeed.Pasta, NutritionStatus.Medium, 1200m),
                    Row(ShoppingSeed.Cake, NutritionStatus.Low, 800m));
                await db.SaveChangesAsync(Token);
            },
            enabled ? On : null);

    private async Task<JsonElement> RecipeAsync(string slug, string? bearer = null, string query = "")
    {
        using var response = await App.GetAsync($"/api/v1/recipes/{slug}?lang=en{query}", bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private async Task<Dictionary<string, JsonElement>> BrowseAsync()
    {
        using var response = await App.GetAsync("/api/v1/recipes/browse?cuisine=bulgarian&lang=en");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(response);
        return json.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("slug").GetString()!);
    }

    private static bool IsNull(JsonElement parent, string name) =>
        !parent.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null;

    // ---------------------------------------------------------------- recipe page

    [Fact]
    public async Task RecipePage_SwitchOff_HasNoNutrition_ForGuestAndAdmin()
    {
        await StartNutritionAsync(enabled: false);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);

        IsNull(await RecipeAsync("tomato-soup"), "nutrition").ShouldBeTrue();
        IsNull(await RecipeAsync("creamy-pasta", admin.AccessToken), "nutrition").ShouldBeTrue();
    }

    [Fact]
    public async Task RecipePage_SwitchOn_Medium_ShowsRoundedValues_PerServingFixed_WholeRecipeScaled_NoJsonLd()
    {
        await StartNutritionAsync(enabled: true);

        var four = (await RecipeAsync("creamy-pasta")).GetProperty("nutrition");
        var eight = (await RecipeAsync("creamy-pasta", query: "&servings=8")).GetProperty("nutrition");

        four.GetProperty("status").GetString().ShouldBe("medium");
        four.GetProperty("perServing").GetProperty("energyKcal").GetInt32().ShouldBe(300);
        four.GetProperty("wholeRecipe").GetProperty("energyKcal").GetInt32().ShouldBe(1200);
        eight.GetProperty("perServing").GetProperty("energyKcal").GetInt32().ShouldBe(300);
        eight.GetProperty("wholeRecipe").GetProperty("energyKcal").GetInt32().ShouldBe(2400);
        eight.GetProperty("wholeRecipeServings").GetInt32().ShouldBe(8);
        IsNull(four, "jsonLd").ShouldBeTrue();
        IsNull(four, "per100G").ShouldBeTrue(); // no final weight
    }

    [Fact]
    public async Task RecipePage_SwitchOn_High_Indexable_HasJsonLd()
    {
        await StartNutritionAsync(enabled: true);

        var recipe = await RecipeAsync("tomato-soup");

        recipe.GetProperty("isIndexable").GetBoolean().ShouldBeTrue();
        recipe.GetProperty("nutrition").GetProperty("jsonLd").GetProperty("calories").GetString().ShouldBe("240 calories");
    }

    [Fact]
    public async Task RecipePage_SwitchOn_Low_ShowsOnThePage_ButNeverJsonLd()
    {
        await StartNutritionAsync(enabled: true);

        var nutrition = (await RecipeAsync("sponge-cake")).GetProperty("nutrition");

        nutrition.GetProperty("status").GetString().ShouldBe("low");
        IsNull(nutrition, "jsonLd").ShouldBeTrue();
    }

    [Fact]
    public async Task RecipePage_SwitchOn_ARecipeWithoutARow_HasNone()
    {
        await StartNutritionAsync(enabled: true);

        IsNull(await RecipeAsync("tomato-stew"), "nutrition").ShouldBeTrue();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RecipePage_NeedsReviewOrHidden_IsNullForThePublic_AndFlaggedForAdmins(bool needsReview, bool hidden)
    {
        await StartNutritionAsync(enabled: true, soupNeedsReview: needsReview, soupHidden: hidden);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);
        var (_, user) = await SignedInAsync(RoleLevel.User);

        IsNull(await RecipeAsync("tomato-soup"), "nutrition").ShouldBeTrue();
        IsNull(await RecipeAsync("tomato-soup", user.AccessToken), "nutrition").ShouldBeTrue();

        var seen = (await RecipeAsync("tomato-soup", admin.AccessToken)).GetProperty("nutrition");
        seen.GetProperty("needsReview").GetBoolean().ShouldBe(needsReview);
        seen.GetProperty("hiddenByAdmin").GetBoolean().ShouldBe(hidden);
        seen.GetProperty("perServing").GetProperty("energyKcal").GetInt32().ShouldBe(240);
        IsNull(seen, "jsonLd").ShouldBeTrue();
    }

    [Fact]
    public async Task RecipePage_ACompanyOverrideTurnsItOnForItsMembers_WhileTheGlobalSwitchIsOff()
    {
        await StartNutritionAsync(enabled: false);
        var org = await App.CreateOrganizationAsync();
        var member = await App.CreateOrganizationMemberAsync(org);
        await using (var db = Database.CreateDbContext())
        {
            db.OrganizationFeatureOverrides.Add(new FridgeFork.Domain.Features.OrganizationFeatureOverride
            {
                OrganizationId = org,
                FeatureKey = "nutrition",
                Enabled = true,
                UpdatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync(Token);
        }

        var session = await App.LoginAsync(member);

        IsNull(await RecipeAsync("creamy-pasta"), "nutrition").ShouldBeTrue();
        (await RecipeAsync("creamy-pasta", session.AccessToken)).GetProperty("nutrition").GetProperty("status").GetString().ShouldBe("medium");
    }

    // ---------------------------------------------------------------- cards

    [Fact]
    public async Task Cards_SwitchOff_CarryNoNutrition()
    {
        await StartNutritionAsync(enabled: false);

        var cards = await BrowseAsync();

        cards.ShouldContainKey("creamy-pasta");
        foreach (var card in cards.Values)
        {
            IsNull(card, "energyKcalPerServing").ShouldBeTrue();
            IsNull(card, "nutritionStatus").ShouldBeTrue();
        }
    }

    [Fact]
    public async Task Cards_SwitchOn_ShowHighAndMedium_NeverLow_AndNothingWithoutARow()
    {
        await StartNutritionAsync(enabled: true);

        var cards = await BrowseAsync();

        cards["tomato-soup"].GetProperty("energyKcalPerServing").GetInt32().ShouldBe(240);
        cards["tomato-soup"].GetProperty("nutritionStatus").GetString().ShouldBe("high");
        cards["creamy-pasta"].GetProperty("energyKcalPerServing").GetInt32().ShouldBe(300);
        cards["creamy-pasta"].GetProperty("nutritionStatus").GetString().ShouldBe("medium");
        IsNull(cards["sponge-cake"], "energyKcalPerServing").ShouldBeTrue();
        IsNull(cards["sponge-cake"], "nutritionStatus").ShouldBeTrue();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Cards_NeedsReviewOrHidden_ShowNothing(bool needsReview, bool hidden)
    {
        await StartNutritionAsync(enabled: true, soupNeedsReview: needsReview, soupHidden: hidden);

        var cards = await BrowseAsync();

        IsNull(cards["tomato-soup"], "energyKcalPerServing").ShouldBeTrue();
        cards["creamy-pasta"].GetProperty("energyKcalPerServing").GetInt32().ShouldBe(300);
    }

    // ---------------------------------------------------------------- /me capability

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Me_CanSeeNutrition_FollowsTheSwitch(bool enabled)
    {
        await StartNutritionAsync(enabled);
        var (_, session) = await SignedInAsync(RoleLevel.User);

        using var response = await App.GetAsync("/api/v1/me", session.AccessToken);
        var me = await TestApp.JsonAsync(response);

        me.GetProperty("capabilities").GetProperty("canSeeNutrition").GetBoolean().ShouldBe(enabled);
    }

    // ---------------------------------------------------------------- admin routes

    [Fact]
    public async Task AdminRecipeRoutes_Are401ForGuests_And403ForUserProPremium()
    {
        await StartNutritionAsync(enabled: false);
        var routes = new[]
        {
            (HttpMethod.Get, $"/api/v1/admin/nutrition/recipes/{ShoppingSeed.Soup}", (object?)null),
            (HttpMethod.Put, $"/api/v1/admin/nutrition/recipes/{ShoppingSeed.Soup}/hidden", new { hidden = true }),
        };

        foreach (var (method, path, body) in routes)
        {
            using var guest = await App.SendAsync(method, path, body);
            guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, path);
            foreach (var level in new[] { RoleLevel.User, RoleLevel.Pro, RoleLevel.Premium })
            {
                var (_, session) = await SignedInAsync(level);
                using var response = await App.SendAsync(method, path, body, session.AccessToken);
                response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {path} {level}");
            }
        }

        (await App.AuditAsync(AuditActions.NutritionRecipeHidden)).ShouldBeEmpty();
    }

    [Fact]
    public async Task AdminRecipe_Get_ShowsEverything_EvenWithTheSwitchOff_And404ForAnUnknownRecipe()
    {
        await StartNutritionAsync(enabled: false, soupNeedsReview: true, soupHidden: true);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);

        using var ok = await App.GetAsync($"/api/v1/admin/nutrition/recipes/{ShoppingSeed.Soup}?lang=en", admin.AccessToken);
        ok.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(ok);
        json.GetProperty("isCalculated").GetBoolean().ShouldBeTrue();
        json.GetProperty("needsReview").GetBoolean().ShouldBeTrue();
        json.GetProperty("hiddenByAdmin").GetBoolean().ShouldBeTrue();
        json.GetProperty("isShownToPublic").GetBoolean().ShouldBeFalse();
        json.GetProperty("nutrition").GetProperty("perServing").GetProperty("energyKcal").GetInt32().ShouldBe(240);

        using var stew = await App.GetAsync($"/api/v1/admin/nutrition/recipes/{ShoppingSeed.Stew}?lang=en", admin.AccessToken);
        (await TestApp.JsonAsync(stew)).GetProperty("isCalculated").GetBoolean().ShouldBeFalse();

        using var missing = await App.GetAsync($"/api/v1/admin/nutrition/recipes/{Guid.NewGuid()}?lang=en", admin.AccessToken);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AdminRecipe_Hide_404_409_AndAMissingBodyValueIs400()
    {
        await StartNutritionAsync(enabled: true);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);

        using var unknown = await App.SendAsync(HttpMethod.Put, $"/api/v1/admin/nutrition/recipes/{Guid.NewGuid()}/hidden", new { hidden = true }, admin.AccessToken);
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        using var notCalculated = await App.SendAsync(HttpMethod.Put, $"/api/v1/admin/nutrition/recipes/{ShoppingSeed.Stew}/hidden", new { hidden = true }, admin.AccessToken);
        var problem = await notCalculated.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("nutrition-not-calculated");

        using var missingFlag = await App.SendAsync(HttpMethod.Put, $"/api/v1/admin/nutrition/recipes/{ShoppingSeed.Soup}/hidden", new { }, admin.AccessToken);
        (await missingFlag.ShouldBeValidationProblemAsync()).ShouldNotBeEmpty();

        (await App.AuditAsync(AuditActions.NutritionRecipeHidden)).ShouldBeEmpty();
    }

    [Fact]
    public async Task AdminRecipe_Hide_WritesAnAuditRow_EvenWhenNothingChanged_KeepsTheFirstHiddenAt_AndHidesTheCardAtOnce()
    {
        await StartNutritionAsync(enabled: true);
        var (adminUser, admin) = await SignedInAsync(RoleLevel.Admin);
        var path = $"/api/v1/admin/nutrition/recipes/{ShoppingSeed.Soup}/hidden?lang=en";
        (await BrowseAsync())["tomato-soup"].GetProperty("energyKcalPerServing").GetInt32().ShouldBe(240);

        using var first = await App.SendAsync(HttpMethod.Put, path, new { hidden = true }, admin.AccessToken);
        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync(Token));
        var firstJson = await TestApp.JsonAsync(first);
        var firstAt = firstJson.GetProperty("hiddenAt").GetDateTimeOffset();
        firstJson.GetProperty("hiddenBy").GetGuid().ShouldBe(adminUser.Id);
        firstJson.GetProperty("isShownToPublic").GetBoolean().ShouldBeFalse();
        (await App.AuditAsync(AuditActions.NutritionRecipeHidden)).Count.ShouldBe(1);

        // The card and the public page lose the values without a restart.
        IsNull((await BrowseAsync())["tomato-soup"], "energyKcalPerServing").ShouldBeTrue();
        IsNull(await RecipeAsync("tomato-soup"), "nutrition").ShouldBeTrue();

        await Task.Delay(50, Token);
        using var again = await App.SendAsync(HttpMethod.Put, path, new { hidden = true }, admin.AccessToken);
        again.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(again)).GetProperty("hiddenAt").GetDateTimeOffset().ShouldBe(firstAt);
        var audits = await App.AuditAsync(AuditActions.NutritionRecipeHidden);
        audits.Count.ShouldBe(2);
        audits.ShouldAllBe(a => a.ActorId == adminUser.Id && a.TargetType == "Recipe" && a.TargetId == ShoppingSeed.Soup.ToString());

        using var show = await App.SendAsync(HttpMethod.Put, path, new { hidden = false }, admin.AccessToken);
        var shown = await TestApp.JsonAsync(show);
        shown.GetProperty("hiddenByAdmin").GetBoolean().ShouldBeFalse();
        IsNull(shown, "hiddenAt").ShouldBeTrue();
        (await BrowseAsync())["tomato-soup"].GetProperty("energyKcalPerServing").GetInt32().ShouldBe(240);
        (await App.AuditAsync(AuditActions.NutritionRecipeHidden)).Count.ShouldBe(3);
    }

    // ---------------------------------------------------------------- worker

    [Fact]
    public async Task TheRecalculationWorker_IsOffInTheTestingProfile()
    {
        await StartNutritionAsync(enabled: true);

        var worker = App.Factory.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>()
            .Select(s => s.GetType().Name)
            .Where(n => n.Contains("NutritionRecalc", StringComparison.Ordinal))
            .ToList();

        // Registered or not, it makes no tick: the queue still holds every recipe without a row (stew).
        await Task.Delay(300, Token);
        await using var db = Database.CreateDbContext();
        (await db.RecipeNutrition.AnyAsync(n => n.RecipeId == ShoppingSeed.Stew, Token)).ShouldBeFalse(string.Join(",", worker));
    }
}

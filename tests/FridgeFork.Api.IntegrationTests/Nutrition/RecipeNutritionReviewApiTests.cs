using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Api.IntegrationTests.Spins;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Nutrition;

/// <summary>
/// <c>GET /admin/nutrition/recipes</c> and <c>PUT /admin/nutrition/recipes/{id}/review</c> (recipe review plan). Flagged
/// seed: soup (High, 600 kcal per serving, dominant line), pasta (Medium, 3,000 kcal, energy per serving), cake (Low,
/// dominant line). Stew has no row.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class RecipeNutritionReviewApiTests(SqlServerFixture database) : PlanApiTestBase(database)
{
    private const string ListUrl = "/api/v1/admin/nutrition/recipes";

    // 7 decimals, so a value cut to milliseconds does not match.
    private static readonly DateTime Calculated = new DateTime(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc).AddTicks(1234567);

    private static string ReviewUrl(Guid recipe) => $"/api/v1/admin/nutrition/recipes/{recipe}/review?lang=en";

    private static RecipeNutrition Row(
        Guid recipe,
        NutritionStatus status,
        decimal? kcalPerServing,
        RecipeReviewRules rules,
        bool stale = false,
        int? version = null) => new()
        {
            RecipeId = recipe,
            CalcVersion = version ?? NutritionCalculator.Version,
            InputHash = Enumerable.Repeat((byte)7, 32).ToArray(),
            Status = status,
            EnergyKcal = kcalPerServing * 4,
            ProteinG = kcalPerServing is null ? null : 40m,
            CarbohydrateG = kcalPerServing is null ? null : 80m,
            FatG = kcalPerServing is null ? null : 30m,
            FibreG = kcalPerServing is null ? null : 3m,
            SugarsG = kcalPerServing is null ? null : 10m,
            SaltG = kcalPerServing is null ? null : 4m,
            BaseServings = 4,
            LinesTotal = 3,
            LinesCalculated = 3,
            ReviewRules = rules,
            NeedsReview = rules != RecipeReviewRules.None,
            IsStale = stale,
            CalculatedAt = Calculated,
        };

    private Task StartReviewAsync(params RecipeNutrition[] rows) =>
        StartAsync(
            async db =>
            {
                await ShoppingSeed.SeedAsync(db);
                // The hubs (browse) list only recipes with a content source.
                await db.Recipes.ExecuteUpdateAsync(s => s.SetProperty(r => r.ContentSource, ContentSource.Kaggle), Token);
                db.RecipeNutrition.AddRange(rows.Length > 0
                    ? rows
                    :
                    [
                        Row(ShoppingSeed.Soup, NutritionStatus.High, 600m, RecipeReviewRules.DominantLine),
                        Row(ShoppingSeed.Pasta, NutritionStatus.Medium, 3000m, RecipeReviewRules.EnergyPerServing),
                        Row(ShoppingSeed.Cake, NutritionStatus.Low, 700m, RecipeReviewRules.DominantLine),
                    ]);
                await db.SaveChangesAsync(Token);
            },
            new Dictionary<string, string?> { ["Nutrition:Enabled"] = "true" });

    private async Task<string> AdminTokenAsync() => (await SignedInAsync(RoleLevel.Admin)).Session.AccessToken;

    private async Task<JsonElement> GetJsonAsync(string path, string? bearer = null)
    {
        using var response = await App.GetAsync(path, bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private static string[] Slugs(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("slug").GetString()!)];

    private async Task<JsonElement> RowOfAsync(string admin, string slug) =>
        (await GetJsonAsync($"{ListUrl}?status=all&review=all&lang=en", admin))
            .GetProperty("items").EnumerateArray().Single(i => i.GetProperty("slug").GetString() == slug);

    private Task<HttpResponseMessage> ReviewAsync(string admin, Guid recipe, bool accepted, string? calculatedAt) =>
        App.SendAsync(HttpMethod.Put, ReviewUrl(recipe), new { accepted, calculatedAt }, admin);

    private async Task<JsonElement> ReviewOkAsync(string admin, Guid recipe, bool accepted, string? calculatedAt)
    {
        using var response = await ReviewAsync(admin, recipe, accepted, calculatedAt);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private async Task ShouldConflictAsync(string admin, Guid recipe, string? calculatedAt, string code)
    {
        using var response = await ReviewAsync(admin, recipe, true, calculatedAt);
        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe(code);
    }

    private static bool IsNull(JsonElement parent, string name) =>
        !parent.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null;

    private static string Truncated(string calculatedAt)
    {
        var value = DateTimeOffset.Parse(calculatedAt, System.Globalization.CultureInfo.InvariantCulture);
        return value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
    }

    // ---------------------------------------------------------------- access

    [Fact]
    public async Task ReviewRoutes_Are401ForGuests_And403BelowAdmin()
    {
        await StartReviewAsync();
        var routes = new[]
        {
            (HttpMethod.Get, ListUrl, (object?)null),
            (HttpMethod.Put, ReviewUrl(ShoppingSeed.Soup), new { accepted = true, calculatedAt = "2026-12-20T08:00:00.1234567Z" }),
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

        (await App.AuditAsync(AuditActions.NutritionRecipeReview)).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- list

    [Fact]
    public async Task List_ByDefault_ShowsHighAndMediumWaitingForReview_WithTheStoredValues()
    {
        await StartReviewAsync();
        var admin = await AdminTokenAsync();

        var page = await GetJsonAsync($"{ListUrl}?lang=en", admin);

        Slugs(page).ShouldBe(["tomato-soup", "creamy-pasta"]);
        page.GetProperty("status").GetString().ShouldBe("highAndMedium");
        page.GetProperty("reason").GetString().ShouldBe("any");
        page.GetProperty("review").GetString().ShouldBe("needsReview");
        IsNull(page, "q").ShouldBeTrue();
        page.GetProperty("page").GetInt32().ShouldBe(1);
        page.GetProperty("pageSize").GetInt32().ShouldBe(50);
        page.GetProperty("totalCount").GetInt32().ShouldBe(2);

        var soup = page.GetProperty("items")[0];
        soup.GetProperty("recipeId").GetGuid().ShouldBe(ShoppingSeed.Soup);
        soup.GetProperty("title").GetString().ShouldBe("Tomato soup");
        soup.GetProperty("status").GetString().ShouldBe("high");
        soup.GetProperty("kcalPerServing").GetDecimal().ShouldBe(600m);
        soup.GetProperty("baseServings").GetInt32().ShouldBe(4);
        soup.GetProperty("needsReview").GetBoolean().ShouldBeTrue();
        soup.GetProperty("canAccept").GetBoolean().ShouldBeTrue();
        soup.GetProperty("calculatedAt").GetString()!.ShouldContain(".1234567");
        IsNull(soup, "acceptedAt").ShouldBeTrue();

        // The seed has no nutrition mapping, so the live calculation gives no details.
        var reason = soup.GetProperty("reasons").EnumerateArray().ShouldHaveSingleItem();
        reason.GetProperty("rule").GetString().ShouldBe("dominantLine");
        IsNull(reason, "value").ShouldBeTrue();
        IsNull(reason, "productName").ShouldBeTrue();
    }

    [Theory]
    [InlineData("status=all", "tomato-soup,creamy-pasta,sponge-cake")]
    [InlineData("status=high", "tomato-soup")]
    [InlineData("status=medium", "creamy-pasta")]
    [InlineData("status=low", "sponge-cake")]
    [InlineData("status=unavailable", "")]
    [InlineData("reason=energyPerServing&status=all", "creamy-pasta")]
    [InlineData("reason=dominantLine&status=all", "tomato-soup,sponge-cake")]
    [InlineData("review=accepted&status=all", "")]
    [InlineData("q=SOUP", "tomato-soup")]
    [InlineData("q=creamy-pas", "creamy-pasta")]
    [InlineData("page=2", "")]
    public async Task List_Filters(string query, string slugs)
    {
        await StartReviewAsync();
        var admin = await AdminTokenAsync();

        var page = await GetJsonAsync($"{ListUrl}?lang=en&{query}", admin);

        Slugs(page).ShouldBe(slugs.Length == 0 ? [] : slugs.Split(','));
    }

    [Fact]
    public async Task List_PagesByFifty()
    {
        await StartAsync(async db =>
        {
            for (var i = 0; i < 51; i++)
            {
                var id = Guid.NewGuid();
                db.Recipes.Add(new Recipe
                {
                    Id = id,
                    Slug = $"flagged-{i:D2}",
                    Minutes = 10,
                    BaseServings = 4,
                    Difficulty = Difficulty.Easy,
                    Course = Course.Main,
                    Cuisine = "italian",
                    ClassificationStatus = ClassificationStatus.Confirmed,
                    Origin = Origin.Catalogue,
                    Visibility = Visibility.Public,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow,
                });
                db.RecipeNutrition.Add(Row(id, NutritionStatus.High, 600m, RecipeReviewRules.DominantLine));
            }

            await db.SaveChangesAsync(Token);
        });
        var admin = await AdminTokenAsync();

        var first = await GetJsonAsync($"{ListUrl}?lang=en", admin);
        var second = await GetJsonAsync($"{ListUrl}?lang=en&page=2", admin);

        Slugs(first).Length.ShouldBe(50);
        Slugs(second).ShouldBe(["flagged-50"]);
        second.GetProperty("totalCount").GetInt32().ShouldBe(51);
        second.GetProperty("page").GetInt32().ShouldBe(2);
    }

    [Theory]
    [InlineData("status=nope")]
    [InlineData("reason=nope")]
    [InlineData("review=nope")]
    [InlineData("lang=de")]
    [InlineData("page=0")]
    [InlineData("q=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task List_BadInput_Is400(string query)
    {
        await StartReviewAsync();
        var admin = await AdminTokenAsync();

        using var response = await App.GetAsync($"{ListUrl}?{query}", admin);

        (await response.ShouldBeValidationProblemAsync()).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task List_DoesNotShowPrivateRecipes()
    {
        await StartReviewAsync();
        await using (var db = Database.CreateDbContext())
        {
            await db.Recipes.Where(r => r.Id == ShoppingSeed.Soup)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Visibility, Visibility.Private), Token);
        }

        var admin = await AdminTokenAsync();

        Slugs(await GetJsonAsync($"{ListUrl}?status=all&review=all&q=soup", admin)).ShouldBeEmpty();
        Slugs(await GetJsonAsync($"{ListUrl}?status=all&review=all&lang=en", admin)).ShouldBe(["creamy-pasta", "sponge-cake"]);
    }

    [Fact]
    public async Task List_AndDetail_NameTheDominantIngredient_WhenTheLiveCalculationAgrees()
    {
        await StartReviewAsync(Row(ShoppingSeed.Pasta, NutritionStatus.Medium, 682.5m, RecipeReviewRules.DominantLine));
        await using (var db = Database.CreateDbContext())
        {
            var now = DateTime.UtcNow;
            var source = new NutritionSource { Code = "fineli", Name = "Fineli", AttributionText = "Fineli", ImportedAt = now };
            db.NutritionSources.Add(source);
            foreach (var (product, kcal, fat) in new[] { (ShoppingSeed.Flour, 900m, 100m), (ShoppingSeed.Tomato, 20m, 0m), (ShoppingSeed.Milk, 40m, 0m) })
            {
                var food = new FoodNutrition
                {
                    Id = Guid.NewGuid(),
                    Source = source,
                    SourceFoodId = product.ToString("N")[..8],
                    State = FoodState.Raw,
                    EnergyKcal = kcal,
                    ProteinG = 0m,
                    CarbohydrateG = 0m,
                    FatG = fat,
                    FibreG = 0m,
                    SugarsG = 0m,
                    SaltG = 0m,
                    ImportedAt = now,
                    UpdatedAt = now,
                };
                db.FoodNutrition.Add(food);
                db.ProductNutritionProfiles.Add(new ProductNutritionProfile
                {
                    ProductId = product,
                    FoodNutritionId = food.Id,
                    MatchStatus = NutritionMatchStatus.Confirmed,
                    MatchMethod = NutritionMatchMethod.Admin,
                    ReviewedAt = now,
                    UpdatedAt = now,
                });
            }

            db.ProductNutritionProfiles.Add(new ProductNutritionProfile
            {
                ProductId = ShoppingSeed.Salt,
                IsNegligible = true,
                MatchStatus = NutritionMatchStatus.Unmatched,
                ReviewedAt = now,
                UpdatedAt = now,
            });
            await db.SaveChangesAsync(Token);
        }

        var admin = await AdminTokenAsync();
        var row = await RowOfAsync(admin, "creamy-pasta");
        var detail = await GetJsonAsync($"{ListUrl}/{ShoppingSeed.Pasta}?lang=en", admin);

        foreach (var reasons in new[] { row.GetProperty("reasons"), detail.GetProperty("reasons") })
        {
            var reason = reasons.EnumerateArray().ShouldHaveSingleItem();
            reason.GetProperty("rule").GetString().ShouldBe("dominantLine");
            reason.GetProperty("productId").GetGuid().ShouldBe(ShoppingSeed.Flour);
            reason.GetProperty("productName").GetString().ShouldBe("Flour");
            reason.GetProperty("value").GetDecimal().ShouldBeInRange(0.98m, 1m);
        }
    }

    // ---------------------------------------------------------------- accept and undo

    [Fact]
    public async Task AcceptAndUndo_ChangeThePublicRecipeAndItsCardAtOnce_AndAreAudited()
    {
        await StartReviewAsync();
        var (adminUser, session) = await SignedInAsync(RoleLevel.Admin);
        var admin = session.AccessToken;

        async Task PublicShouldShowAsync(bool shown)
        {
            var recipe = await GetJsonAsync("/api/v1/recipes/tomato-soup?lang=en");
            var card = (await GetJsonAsync("/api/v1/recipes/browse?cuisine=bulgarian&lang=en"))
                .GetProperty("items").EnumerateArray().Single(i => i.GetProperty("slug").GetString() == "tomato-soup");
            IsNull(recipe, "nutrition").ShouldBe(!shown);
            IsNull(card, "energyKcalPerServing").ShouldBe(!shown);
            if (shown)
            {
                recipe.GetProperty("nutrition").GetProperty("perServing").GetProperty("energyKcal").GetInt32().ShouldBe(600);
                card.GetProperty("energyKcalPerServing").GetInt32().ShouldBe(600);
            }
        }

        await PublicShouldShowAsync(false);
        var calculatedAt = (await RowOfAsync(admin, "tomato-soup")).GetProperty("calculatedAt").GetString()!;

        var accepted = await ReviewOkAsync(admin, ShoppingSeed.Soup, true, calculatedAt);

        accepted.GetProperty("needsReview").GetBoolean().ShouldBeFalse();
        accepted.GetProperty("isShownToPublic").GetBoolean().ShouldBeTrue();
        accepted.GetProperty("canAccept").GetBoolean().ShouldBeFalse();
        accepted.GetProperty("calculatedAt").GetString().ShouldBe(calculatedAt);
        var acceptedAt = accepted.GetProperty("acceptedAt").GetString().ShouldNotBeNull();
        accepted.GetProperty("reasons").GetArrayLength().ShouldBe(1);
        await PublicShouldShowAsync(true);
        Slugs(await GetJsonAsync($"{ListUrl}?review=accepted&lang=en", admin)).ShouldBe(["tomato-soup"]);
        Slugs(await GetJsonAsync($"{ListUrl}?lang=en", admin)).ShouldBe(["creamy-pasta"]);

        // Accepting again keeps the first acceptance.
        var again = await ReviewOkAsync(admin, ShoppingSeed.Soup, true, calculatedAt);
        again.GetProperty("acceptedAt").GetString().ShouldBe(acceptedAt);

        var undone = await ReviewOkAsync(admin, ShoppingSeed.Soup, false, null);
        undone.GetProperty("needsReview").GetBoolean().ShouldBeTrue();
        undone.GetProperty("isShownToPublic").GetBoolean().ShouldBeFalse();
        IsNull(undone, "acceptedAt").ShouldBeTrue();
        await PublicShouldShowAsync(false);
        await ReviewOkAsync(admin, ShoppingSeed.Soup, false, null);

        var audits = await App.AuditAsync(AuditActions.NutritionRecipeReview);
        audits.Count.ShouldBe(4);
        audits.ShouldAllBe(a => a.ActorId == adminUser.Id && a.TargetType == "Recipe" && a.TargetId == ShoppingSeed.Soup.ToString());
        var first = JsonDocument.Parse(audits[0].DetailsJson!).RootElement;
        first.GetProperty("accepted").GetBoolean().ShouldBeTrue();
        first.GetProperty("rules")[0].GetString().ShouldBe("DominantLine");
        first.GetProperty("kcalPerServing").GetDecimal().ShouldBe(600m);
        first.GetProperty("needsReviewBefore").GetBoolean().ShouldBeTrue();
        first.GetProperty("needsReview").GetBoolean().ShouldBeFalse();
        var undo = JsonDocument.Parse(audits[2].DetailsJson!).RootElement;
        undo.GetProperty("accepted").GetBoolean().ShouldBeFalse();
        undo.GetProperty("acceptedKcalPerServingBefore").GetDecimal().ShouldBe(600m);
        undo.GetProperty("needsReview").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Accept_DoesNotOverrideAnAdminHide()
    {
        var row = Row(ShoppingSeed.Soup, NutritionStatus.High, 600m, RecipeReviewRules.DominantLine);
        row.HiddenByAdmin = true;
        row.HiddenAt = DateTime.UtcNow;
        await StartReviewAsync(row);
        var admin = await AdminTokenAsync();
        var calculatedAt = (await RowOfAsync(admin, "tomato-soup")).GetProperty("calculatedAt").GetString()!;

        var accepted = await ReviewOkAsync(admin, ShoppingSeed.Soup, true, calculatedAt);

        accepted.GetProperty("hiddenByAdmin").GetBoolean().ShouldBeTrue();
        accepted.GetProperty("isShownToPublic").GetBoolean().ShouldBeFalse();
        IsNull(await GetJsonAsync("/api/v1/recipes/tomato-soup?lang=en"), "nutrition").ShouldBeTrue();
    }

    [Fact]
    public async Task Accept_404_AndNotCalculated()
    {
        await StartReviewAsync();
        var admin = await AdminTokenAsync();

        using var unknown = await ReviewAsync(admin, Guid.NewGuid(), true, "2026-12-20T08:00:00.1234567Z");
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await ShouldConflictAsync(admin, ShoppingSeed.Stew, "2026-12-20T08:00:00.1234567Z", "nutrition-not-calculated");

        (await App.AuditAsync(AuditActions.NutritionRecipeReview)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Accept_OfChangedValues_Is409_ForATruncatedTime_AStaleRow_AndAnOlderVersion()
    {
        await StartReviewAsync(
            Row(ShoppingSeed.Soup, NutritionStatus.High, 600m, RecipeReviewRules.DominantLine),
            Row(ShoppingSeed.Pasta, NutritionStatus.High, 600m, RecipeReviewRules.DominantLine, stale: true),
            Row(ShoppingSeed.Cake, NutritionStatus.High, 600m, RecipeReviewRules.DominantLine, version: NutritionCalculator.Version - 1));
        var admin = await AdminTokenAsync();
        var calculatedAt = (await RowOfAsync(admin, "tomato-soup")).GetProperty("calculatedAt").GetString()!;

        await ShouldConflictAsync(admin, ShoppingSeed.Soup, Truncated(calculatedAt), "nutrition-changed");
        foreach (var (recipe, slug) in new[] { (ShoppingSeed.Pasta, "creamy-pasta"), (ShoppingSeed.Cake, "sponge-cake") })
        {
            var row = await RowOfAsync(admin, slug);
            row.GetProperty("canAccept").GetBoolean().ShouldBeFalse(slug);
            await ShouldConflictAsync(admin, recipe, row.GetProperty("calculatedAt").GetString(), "nutrition-changed");
        }

        (await App.AuditAsync(AuditActions.NutritionRecipeReview)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Accept_Is409_WhenItCannotBeAccepted_OrThereIsNothingToAccept()
    {
        await StartReviewAsync(
            Row(ShoppingSeed.Soup, NutritionStatus.Unavailable, null, RecipeReviewRules.OutOfRange),
            Row(ShoppingSeed.Pasta, NutritionStatus.High, 600m, RecipeReviewRules.OutOfRange),
            Row(ShoppingSeed.Cake, NutritionStatus.High, 600m, RecipeReviewRules.None));
        var admin = await AdminTokenAsync();

        foreach (var (recipe, code) in new[]
        {
            (ShoppingSeed.Soup, "nutrition-not-acceptable"),
            (ShoppingSeed.Pasta, "nutrition-not-acceptable"),
            (ShoppingSeed.Cake, "nutrition-nothing-to-accept"),
        })
        {
            var detail = await GetJsonAsync($"{ListUrl}/{recipe}?lang=en", admin);
            detail.GetProperty("canAccept").GetBoolean().ShouldBeFalse();
            await ShouldConflictAsync(admin, recipe, detail.GetProperty("calculatedAt").GetString(), code);
        }

        (await App.AuditAsync(AuditActions.NutritionRecipeReview)).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("""{"calculatedAt":"2026-12-20T08:00:00.1234567Z"}""")]
    [InlineData("""{"accepted":true}""")]
    public async Task Review_AMissingValue_Is400(string body)
    {
        await StartReviewAsync();
        var admin = await AdminTokenAsync();

        using var response = await App.SendAsync(HttpMethod.Put, ReviewUrl(ShoppingSeed.Soup), JsonDocument.Parse(body).RootElement, admin);

        (await response.ShouldBeValidationProblemAsync()).ShouldNotBeEmpty();
    }
}

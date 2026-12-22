using System.Data.Common;
using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Api.IntegrationTests.Spins;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Nutrition;

/// <summary>
/// The estimated final weight end to end (final-weight plan, phase E3): the Admin dish-type and yield-group routes with their
/// audit rows and stale marking, the round trip of the stored estimate to the public recipe, and the store rules. Soup is
/// 200 g tomato (200 kcal per 100 g, FruitVegetables) plus negligible salt and an optional basil: 400 kcal, status High; as
/// an Oven dish the tomato factor is 0.76, so it weighs 152 g.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class EstimatedFinalWeightApiTests(SqlServerFixture database) : PlanApiTestBase(database)
{
    private static readonly Dictionary<string, string?> On = new() { ["Nutrition:Enabled"] = "true" };

    private static readonly DateTime T0 = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    private static string DishTypeUrl(Guid recipe) => $"/api/v1/admin/nutrition/recipes/{recipe}/dish-type?lang=en";

    private static string RecipeUrl(Guid recipe) => $"/api/v1/admin/nutrition/recipes/{recipe}?lang=en";

    private static string YieldUrl(Guid product) => $"/api/v1/admin/nutrition/products/{product}/yield-group";

    private static async Task SeedAsync(FridgeForkDbContext db)
    {
        await ShoppingSeed.SeedAsync(db);
        var source = new NutritionSource { Code = "fineli", Name = "Fineli", AttributionText = "Fineli", ImportedAt = T0 };
        db.NutritionSources.Add(source);
        var food = new FoodNutrition
        {
            Source = source,
            SourceFoodId = "tomato",
            State = FoodState.Raw,
            EnergyKcal = 200m,
            ProteinG = 1m,
            CarbohydrateG = 3m,
            FatG = 0.2m,
            ImportedAt = T0,
            UpdatedAt = T0,
        };
        db.FoodNutrition.Add(food);
        await db.SaveChangesAsync(Token);
        db.ProductNutritionProfiles.AddRange(
            new ProductNutritionProfile
            {
                ProductId = ShoppingSeed.Tomato,
                FoodNutritionId = food.Id,
                MatchStatus = NutritionMatchStatus.Confirmed,
                YieldGroup = YieldGroup.FruitVegetables,
                YieldGroupSource = LabelSource.Rule,
                YieldGroupConfidence = LabelConfidence.High,
                UpdatedAt = T0,
            },
            new ProductNutritionProfile
            {
                ProductId = ShoppingSeed.Salt,
                MatchStatus = NutritionMatchStatus.Confirmed,
                IsNegligible = true,
                UpdatedAt = T0,
            });
        await db.SaveChangesAsync(Token);
    }

    private static bool IsNull(JsonElement parent, string name) =>
        !parent.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null;

    private async Task<string> StartAdminAsync(IReadOnlyDictionary<string, string?>? settings = null)
    {
        await StartAsync(SeedAsync, settings);
        var (_, session) = await SignedInAsync(RoleLevel.Admin);
        return session.AccessToken;
    }

    private async Task<JsonElement> OkAsync(HttpMethod method, string url, string bearer, object? body = null)
    {
        using var response = await App.SendAsync(method, url, body, bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, url + " " + await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private Task<JsonElement> SetDishAsync(string bearer, Guid recipe, string? dishType) =>
        OkAsync(HttpMethod.Put, DishTypeUrl(recipe), bearer, new { dishType });

    private Task<JsonElement> SetYieldAsync(string bearer, Guid product, string? yieldGroup) =>
        OkAsync(HttpMethod.Put, YieldUrl(product), bearer, new { yieldGroup });

    private async Task RecalculateAsync(params Guid[] recipes)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var run = await scope.ServiceProvider.GetRequiredService<NutritionRecalculator>()
            .RecalculateAsync(recipes, NutritionTrigger.Edit, Token);
        run.Failed.ShouldBe(0);
    }

    private async Task<T> DbAsync<T>(Func<FridgeForkDbContext, Task<T>> read)
    {
        await using var db = Database.CreateDbContext();
        return await read(db);
    }

    private Task<RecipeNutrition> RowAsync(Guid recipe) =>
        DbAsync(db => db.RecipeNutrition.AsNoTracking().SingleAsync(n => n.RecipeId == recipe, Token));

    private Task<Domain.Recipes.Recipe> RecipeRowAsync(Guid recipe) =>
        DbAsync(db => db.Recipes.AsNoTracking().SingleAsync(r => r.Id == recipe, Token));

    private Task<ProductNutritionProfile> ProfileAsync(Guid product) =>
        DbAsync(db => db.ProductNutritionProfiles.AsNoTracking().SingleAsync(p => p.ProductId == product, Token));

    private Task<List<JsonElement>> AuditAsync(string action) =>
        DbAsync(async db => (await db.AuditLogs.AsNoTracking().Where(a => a.Action == action).OrderBy(a => a.At).ToListAsync(Token))
            .Select(a => JsonDocument.Parse(a.DetailsJson!).RootElement.Clone())
            .ToList());

    private static string? Text(JsonElement parent, string name) => parent.GetProperty(name).GetString();

    // ---------------------------------------------------------------- who may call, bad input

    [Fact]
    public async Task BothRoutes_Are401ForGuests_403BelowAdmin_AndClosedWithoutTotp()
    {
        await StartAsync(SeedAsync);
        var tokens = new List<(string Who, string Token)>();
        foreach (var level in new[] { RoleLevel.User, RoleLevel.Pro, RoleLevel.Premium })
        {
            tokens.Add((level.ToString(), (await SignedInAsync(level)).Session.AccessToken));
        }

        var unenrolled = await App.CreateUserAsync(Roles.Admin, enrolled: false);
        using var login = await App.LoginRawAsync(unenrolled.Email, unenrolled.Password);
        var challenge = (await TestApp.JsonAsync(login)).GetProperty("challenge").GetProperty("token").GetString()!;
        var routes = new (string Url, object Body)[]
        {
            (DishTypeUrl(ShoppingSeed.Soup), new { dishType = "oven" }),
            (YieldUrl(ShoppingSeed.Tomato), new { yieldGroup = "vegetables" }),
        };

        foreach (var (url, body) in routes)
        {
            using var guest = await App.SendAsync(HttpMethod.Put, url, body);
            guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, url);
            foreach (var (who, token) in tokens)
            {
                using var response = await App.SendAsync(HttpMethod.Put, url, body, token);
                response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{url} {who}");
            }

            using var withChallenge = await App.SendAsync(HttpMethod.Put, url, body, challenge);
            ((int)withChallenge.StatusCode).ShouldBeOneOf(401, 403);
        }

        (await RecipeRowAsync(ShoppingSeed.Soup)).DishType.ShouldBeNull();
        (await ProfileAsync(ShoppingSeed.Tomato)).YieldGroup.ShouldBe(YieldGroup.FruitVegetables);
    }

    [Fact]
    public async Task UnknownEnumValues_Are400_AndUnknownIds_Are404()
    {
        var admin = await StartAdminAsync();
        var bad = new (string Url, object Body)[]
        {
            (DishTypeUrl(ShoppingSeed.Soup), new { dishType = "banana" }),
            (DishTypeUrl(ShoppingSeed.Soup), new { dishType = 99 }),
            (YieldUrl(ShoppingSeed.Tomato), new { yieldGroup = "banana" }),
            (YieldUrl(ShoppingSeed.Tomato), new { yieldGroup = 999 }),
        };

        foreach (var (url, body) in bad)
        {
            using var response = await App.SendAsync(HttpMethod.Put, url, body, admin);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, url + " " + await response.Content.ReadAsStringAsync(Token));
        }

        using var recipe = await App.SendAsync(HttpMethod.Put, DishTypeUrl(Guid.NewGuid()), new { dishType = "oven" }, admin);
        using var product = await App.SendAsync(HttpMethod.Put, YieldUrl(Guid.NewGuid()), new { yieldGroup = "eggs" }, admin);

        recipe.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        product.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await AuditAsync(AuditActions.RecipeDishTypeUpdated)).ShouldBeEmpty();
        (await AuditAsync(AuditActions.NutritionYieldGroupUpdated)).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- dish type

    [Fact]
    public async Task DishType_IsWrittenByTheAdmin_Audited_MarksStaleOnlyWhenItChanged_AndNullClearsIt()
    {
        var admin = await StartAdminAsync();
        await RecalculateAsync(ShoppingSeed.Soup);
        var updatedAt = (await RecipeRowAsync(ShoppingSeed.Soup)).UpdatedAt;

        var set = await SetDishAsync(admin, ShoppingSeed.Soup, "oven");

        Text(set, "dishType").ShouldBe("oven");
        Text(set, "dishTypeSource").ShouldBe("admin");
        Text(set, "dishTypeConfidence").ShouldBe("high");
        Text(set, "effectiveDishType").ShouldBe("oven");
        set.GetProperty("estimatedFinalWeightGrams").GetDecimal().ShouldBe(152m); // live, before the recalculation
        IsNull(set, "estimateSkipReason").ShouldBeTrue();
        Text(set, "per100GSource").ShouldBe("estimated");
        var stored = await RecipeRowAsync(ShoppingSeed.Soup);
        stored.DishType.ShouldBe(DishType.Oven);
        stored.DishTypeSource.ShouldBe(LabelSource.Admin);
        stored.DishTypeConfidence.ShouldBe(LabelConfidence.High);
        stored.UpdatedAt.ShouldBe(updatedAt);
        (await RowAsync(ShoppingSeed.Soup)).IsStale.ShouldBeTrue();

        await RecalculateAsync(ShoppingSeed.Soup);
        await SetDishAsync(admin, ShoppingSeed.Soup, "oven");
        (await RowAsync(ShoppingSeed.Soup)).IsStale.ShouldBeFalse("nothing changed");

        var cleared = await SetDishAsync(admin, ShoppingSeed.Soup, null);

        IsNull(cleared, "dishType").ShouldBeTrue();
        IsNull(cleared, "dishTypeSource").ShouldBeTrue();
        IsNull(cleared, "dishTypeConfidence").ShouldBeTrue();
        IsNull(cleared, "estimatedFinalWeightGrams").ShouldBeTrue();
        Text(cleared, "estimateSkipReason").ShouldBe("noDishType");
        stored = await RecipeRowAsync(ShoppingSeed.Soup);
        stored.DishType.ShouldBeNull();
        stored.DishTypeSource.ShouldBeNull();
        stored.DishTypeConfidence.ShouldBeNull();
        stored.UpdatedAt.ShouldBe(updatedAt);
        (await RowAsync(ShoppingSeed.Soup)).IsStale.ShouldBeTrue();

        var audit = await AuditAsync(AuditActions.RecipeDishTypeUpdated);
        audit.Count.ShouldBe(3);
        Text(audit[0], "dishType").ShouldBe("Oven");
        Text(audit[0], "source").ShouldBe("Admin");
        Text(audit[0], "confidence").ShouldBe("High");
        IsNull(audit[0], "dishTypeBefore").ShouldBeTrue();
        IsNull(audit[2], "dishType").ShouldBeTrue();
        Text(audit[2], "dishTypeBefore").ShouldBe("Oven");
        Text(audit[2], "sourceBefore").ShouldBe("Admin");
        Text(audit[2], "confidenceBefore").ShouldBe("High");
        Text(audit[2], "effectiveBefore").ShouldBe("Oven");
    }

    [Fact]
    public async Task ASoup_HasNoEstimate_WithItsSkipReason()
    {
        var admin = await StartAdminAsync();

        var set = await SetDishAsync(admin, ShoppingSeed.Soup, "soup");

        IsNull(set, "estimatedFinalWeightGrams").ShouldBeTrue();
        Text(set, "estimateSkipReason").ShouldBe("liquidDish");
        IsNull(set, "per100GSource").ShouldBeTrue();
    }

    [Fact]
    public async Task AdminGet_ReportsAStoredLowConfidenceAiLabel_AsIgnored()
    {
        var admin = await StartAdminAsync();
        await using (var db = Database.CreateDbContext())
        {
            await db.Recipes.Where(r => r.Id == ShoppingSeed.Soup).ExecuteUpdateAsync(
                s => s.SetProperty(r => r.DishType, DishType.Oven)
                    .SetProperty(r => r.DishTypeSource, LabelSource.Ai)
                    .SetProperty(r => r.DishTypeConfidence, LabelConfidence.Low),
                Token);
        }

        var json = await OkAsync(HttpMethod.Get, RecipeUrl(ShoppingSeed.Soup), admin);

        Text(json, "dishType").ShouldBe("oven");
        Text(json, "dishTypeSource").ShouldBe("ai");
        Text(json, "dishTypeConfidence").ShouldBe("low");
        IsNull(json, "effectiveDishType").ShouldBeTrue();
        IsNull(json, "estimatedFinalWeightGrams").ShouldBeTrue();
        Text(json, "estimateSkipReason").ShouldBe("lowConfidenceDishType");
    }

    [Fact]
    public async Task TheStoredEstimate_ReachesTheRecipePageAndTheAdminView_AndAnEnteredWeightWins()
    {
        var admin = await StartAdminAsync(On);
        await SetDishAsync(admin, ShoppingSeed.Soup, "oven");
        await RecalculateAsync(ShoppingSeed.Soup);
        (await RowAsync(ShoppingSeed.Soup)).EstimatedFinalWeightGrams.ShouldBe(152m);

        var page = (await OkAsync(HttpMethod.Get, "/api/v1/recipes/tomato-soup?lang=en", admin)).GetProperty("nutrition");
        using var guest = await App.GetAsync("/api/v1/recipes/tomato-soup?lang=en");
        var publicPage = (await TestApp.JsonAsync(guest)).GetProperty("nutrition");
        var adminView = await OkAsync(HttpMethod.Get, RecipeUrl(ShoppingSeed.Soup), admin);

        foreach (var nutrition in new[] { page, publicPage, adminView.GetProperty("nutrition") })
        {
            nutrition.GetProperty("per100G").GetProperty("energyKcal").GetInt32().ShouldBe(260); // 400 kcal / 152 g = 263, rounded for display
            Text(nutrition, "per100GSource").ShouldBe("estimated");
        }

        await using (var db = Database.CreateDbContext())
        {
            await db.Recipes.Where(r => r.Id == ShoppingSeed.Soup)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.FinalWeightGrams, 400), Token);
        }

        var entered = await OkAsync(HttpMethod.Get, RecipeUrl(ShoppingSeed.Soup), admin);

        entered.GetProperty("nutrition").GetProperty("per100G").GetProperty("energyKcal").GetInt32().ShouldBe(100);
        Text(entered.GetProperty("nutrition"), "per100GSource").ShouldBe("entered");
        Text(entered, "per100GSource").ShouldBe("entered");
        Text(entered, "estimateSkipReason").ShouldBe("enteredWeight");
        IsNull(entered, "estimatedFinalWeightGrams").ShouldBeTrue();
    }

    // ---------------------------------------------------------------- porridge

    private static readonly Guid Cornmeal = Guid.Parse("a0000101-0000-0000-0000-000000000000");

    private static readonly Guid Water = Guid.Parse("a0000102-0000-0000-0000-000000000000");

    private static readonly Guid Kachamak = Guid.Parse("b0000101-0000-0000-0000-000000000000");

    /// <summary>The usual seed plus a kachamak: 200 g cornmeal (Meal) boiled in 800 ml of water (a negligible cooking liquid).</summary>
    private static async Task SeedKachamakAsync(FridgeForkDbContext db)
    {
        await SeedAsync(db);
        foreach (var (id, bg, en) in new[] { (Cornmeal, "Царевично брашно", "Cornmeal"), (Water, "Вода", "Water") })
        {
            db.Products.Add(new Product
            {
                Id = id,
                Category = ProductCategory.Pantry,
                Status = ProductStatus.Active,
                CreatedAt = T0,
                UpdatedAt = T0,
                Translations =
                [
                    new ProductTranslation { ProductId = id, Lang = Language.Bg, Name = bg, Status = TranslationStatus.Source, UpdatedAt = T0 },
                    new ProductTranslation { ProductId = id, Lang = Language.En, Name = en, Status = TranslationStatus.Reviewed, UpdatedAt = T0 },
                ],
            });
        }

        db.Recipes.Add(new Domain.Recipes.Recipe
        {
            Id = Kachamak,
            Slug = "kachamak",
            BaseServings = 4,
            Minutes = 30,
            Difficulty = Difficulty.Easy,
            Course = Course.Main,
            Cuisine = "bulgarian",
            ClassificationStatus = ClassificationStatus.Confirmed,
            Origin = Origin.Catalogue,
            Visibility = Visibility.Public,
            CreatedAt = T0,
            UpdatedAt = T0,
            Translations =
            [
                new RecipeTranslation { RecipeId = Kachamak, Lang = Language.Bg, Title = "Качамак", Status = TranslationStatus.Source, UpdatedAt = T0 },
                new RecipeTranslation { RecipeId = Kachamak, Lang = Language.En, Title = "Kachamak", Status = TranslationStatus.Reviewed, UpdatedAt = T0 },
            ],
            Ingredients =
            [
                new RecipeIngredient { Id = Guid.NewGuid(), RecipeId = Kachamak, Position = 1, ProductId = Cornmeal, Quantity = Quantity.Of(200, Unit.Gram) },
                new RecipeIngredient { Id = Guid.NewGuid(), RecipeId = Kachamak, Position = 2, ProductId = Water, Quantity = Quantity.Of(800, Unit.Millilitre) },
            ],
        });
        var food = new FoodNutrition
        {
            Source = await db.NutritionSources.SingleAsync(Token),
            SourceFoodId = "cornmeal",
            State = FoodState.Raw,
            EnergyKcal = 360m,
            ProteinG = 8m,
            CarbohydrateG = 77m,
            FatG = 2m,
            ImportedAt = T0,
            UpdatedAt = T0,
        };
        db.FoodNutrition.Add(food);
        await db.SaveChangesAsync(Token);
        db.ProductNutritionProfiles.AddRange(
            new ProductNutritionProfile
            {
                ProductId = Cornmeal,
                FoodNutritionId = food.Id,
                MatchStatus = NutritionMatchStatus.Confirmed,
                YieldGroup = YieldGroup.Meal,
                YieldGroupSource = LabelSource.Rule,
                YieldGroupConfidence = LabelConfidence.High,
                UpdatedAt = T0,
            },
            new ProductNutritionProfile
            {
                ProductId = Water,
                MatchStatus = NutritionMatchStatus.Confirmed,
                IsNegligible = true,
                YieldGroup = YieldGroup.CookingLiquid,
                YieldGroupSource = LabelSource.Rule,
                YieldGroupConfidence = LabelConfidence.High,
                UpdatedAt = T0,
            });
        await db.SaveChangesAsync(Token);
    }

    [Fact]
    public async Task APorridge_HasNoEstimate_BecauseTheMealIsCookedInLiquid()
    {
        await StartAsync(SeedKachamakAsync, On);
        var admin = (await SignedInAsync(RoleLevel.Admin)).Session.AccessToken;
        await SetDishAsync(admin, Kachamak, "boil");
        await RecalculateAsync(Kachamak);

        var view = await OkAsync(HttpMethod.Get, RecipeUrl(Kachamak), admin);

        Text(view, "estimateSkipReason").ShouldBe("mealCookedInLiquid");
        IsNull(view, "estimatedFinalWeightGrams").ShouldBeTrue();
        IsNull(view, "per100GSource").ShouldBeTrue();
        (await RowAsync(Kachamak)).EstimatedFinalWeightGrams.ShouldBeNull();
        (await ProfileAsync(Cornmeal)).YieldGroup.ShouldBe(YieldGroup.Meal);
    }

    // ---------------------------------------------------------------- yield group

    [Fact]
    public async Task YieldGroup_OfAProductWithoutAProfile_Is409_AndWritesNothing()
    {
        var admin = await StartAdminAsync();

        using var response = await App.SendAsync(HttpMethod.Put, YieldUrl(ShoppingSeed.Flour), new { yieldGroup = "noChange" }, admin);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("nutrition-no-profile");
        (await DbAsync(db => db.ProductNutritionProfiles.AnyAsync(p => p.ProductId == ShoppingSeed.Flour, Token))).ShouldBeFalse();
        (await AuditAsync(AuditActions.NutritionYieldGroupUpdated)).ShouldBeEmpty();
    }

    [Fact]
    public async Task YieldGroup_IsWritten_Audited_KeepsUpdatedAt_AndItsNewRowVersionWorksForTheNextAction()
    {
        var admin = await StartAdminAsync();
        var before = await ProfileAsync(ShoppingSeed.Tomato);

        var set = await SetYieldAsync(admin, ShoppingSeed.Tomato, "vegetables");

        var product = set.GetProperty("product");
        Text(product.GetProperty("profile"), "yieldGroup").ShouldBe("vegetables");
        Text(product.GetProperty("profile"), "yieldGroupSource").ShouldBe("admin");
        Text(product.GetProperty("profile"), "yieldGroupConfidence").ShouldBe("high");
        var after = await ProfileAsync(ShoppingSeed.Tomato);
        after.YieldGroup.ShouldBe(YieldGroup.Vegetables);
        after.YieldGroupSource.ShouldBe(LabelSource.Admin);
        after.YieldGroupConfidence.ShouldBe(LabelConfidence.High);
        after.UpdatedAt.ShouldBe(before.UpdatedAt);
        var version = Text(product, "rowVersion");
        version.ShouldBe(Convert.ToBase64String(after.RowVersion));
        version.ShouldNotBe(Convert.ToBase64String(before.RowVersion));

        using var density = await App.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/nutrition/products/{ShoppingSeed.Tomato}/density",
            new { rowVersion = version, densityGPerMl = 0.9m },
            admin);

        density.StatusCode.ShouldBe(HttpStatusCode.OK, await density.Content.ReadAsStringAsync(Token));
        var kept = await ProfileAsync(ShoppingSeed.Tomato);
        kept.DensityGPerMl.ShouldBe(0.9m);
        kept.YieldGroup.ShouldBe(YieldGroup.Vegetables);
        kept.YieldGroupSource.ShouldBe(LabelSource.Admin);

        var cleared = await SetYieldAsync(admin, ShoppingSeed.Tomato, null);

        IsNull(cleared.GetProperty("product").GetProperty("profile"), "yieldGroup").ShouldBeTrue();
        var empty = await ProfileAsync(ShoppingSeed.Tomato);
        empty.YieldGroup.ShouldBeNull();
        empty.YieldGroupSource.ShouldBeNull();
        empty.YieldGroupConfidence.ShouldBeNull();
        var audit = await AuditAsync(AuditActions.NutritionYieldGroupUpdated);
        audit.Count.ShouldBe(2);
        Text(audit[0], "yieldGroup").ShouldBe("Vegetables");
        Text(audit[0], "yieldGroupBefore").ShouldBe("FruitVegetables");
        Text(audit[0], "sourceBefore").ShouldBe("Rule");
        Text(audit[0], "confidenceBefore").ShouldBe("High");
        IsNull(audit[1], "yieldGroup").ShouldBeTrue();
        Text(audit[1], "yieldGroupBefore").ShouldBe("Vegetables");
        Text(audit[1], "sourceBefore").ShouldBe("Admin");
    }

    /// <summary>Soup typed by an admin, pasta untyped, stew typed by a low-confidence AI label: all three use tomato.</summary>
    private async Task LabelRecipesAsync()
    {
        await using var db = Database.CreateDbContext();
        await db.Recipes.Where(r => r.Id == ShoppingSeed.Soup).ExecuteUpdateAsync(
            s => s.SetProperty(r => r.DishType, DishType.Oven)
                .SetProperty(r => r.DishTypeSource, LabelSource.Admin)
                .SetProperty(r => r.DishTypeConfidence, LabelConfidence.High),
            Token);
        await db.Recipes.Where(r => r.Id == ShoppingSeed.Stew).ExecuteUpdateAsync(
            s => s.SetProperty(r => r.DishType, DishType.Oven)
                .SetProperty(r => r.DishTypeSource, LabelSource.Ai)
                .SetProperty(r => r.DishTypeConfidence, LabelConfidence.Low),
            Token);
    }

    [Fact]
    public async Task YieldGroup_Change_MarksOnlyRecipesWithAnEffectiveDishType()
    {
        var admin = await StartAdminAsync();
        await LabelRecipesAsync();
        await RecalculateAsync(ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Stew);

        var set = await SetYieldAsync(admin, ShoppingSeed.Tomato, "vegetables");

        set.GetProperty("recipesMarkedStale").GetInt32().ShouldBe(1);
        (await RowAsync(ShoppingSeed.Soup)).IsStale.ShouldBeTrue();
        (await RowAsync(ShoppingSeed.Pasta)).IsStale.ShouldBeFalse();
        (await RowAsync(ShoppingSeed.Stew)).IsStale.ShouldBeFalse();

        await RecalculateAsync(ShoppingSeed.Soup);
        var same = await SetYieldAsync(admin, ShoppingSeed.Tomato, "vegetables");

        same.GetProperty("recipesMarkedStale").GetInt32().ShouldBe(0);
        (await RowAsync(ShoppingSeed.Soup)).IsStale.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- stores

    private async Task SeedDatabaseAsync()
    {
        await Database.ResetAsync(Token);
        await using var db = Database.CreateDbContext();
        await SeedAsync(db);
    }

    private static RecipeNutritionWrite Write(Guid recipe, byte hash, decimal? estimate) =>
        new(recipe, 4, Enumerable.Repeat(hash, 32).ToArray(), NutritionStatus.High,
            new NutrientValues(400m, 2m, 6m, 0.4m, 0m, 0m, 0m), 4, null, 1, 1, false, NutritionTrigger.Edit, DateTime.UtcNow)
        {
            EstimatedFinalWeightGrams = estimate,
        };

    private async Task<decimal?> UpsertAndReadAsync(byte hash, decimal? estimate)
    {
        await using (var db = Database.CreateDbContext())
        {
            await new RecipeNutritionStore(db).UpsertAsync([Write(ShoppingSeed.Soup, hash, estimate)], Token);
        }

        return (await RowAsync(ShoppingSeed.Soup)).EstimatedFinalWeightGrams;
    }

    [Fact]
    public async Task Upsert_StoresTheEstimate_OnInsert_FullWrite_AndSameHash_AndClearsIt()
    {
        await SeedDatabaseAsync();

        (await UpsertAndReadAsync(1, 152.125m)).ShouldBe(152.125m); // insert
        (await UpsertAndReadAsync(2, 160m)).ShouldBe(160m); // full write
        (await UpsertAndReadAsync(2, 170m)).ShouldBe(170m); // same version and hash
        (await UpsertAndReadAsync(2, null)).ShouldBeNull();
        (await UpsertAndReadAsync(2, 180m)).ShouldBe(180m);
        (await UpsertAndReadAsync(3, null)).ShouldBeNull();
    }

    [Fact]
    public async Task MarkStaleWithDishType_SkipsUntypedAndLowAiRecipes_AndMarksNothingForAnEmptyList()
    {
        await SeedDatabaseAsync();
        await LabelRecipesAsync();
        Guid[] recipes = [ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Stew];
        await using (var db = Database.CreateDbContext())
        {
            await new RecipeNutritionStore(db).UpsertAsync([.. recipes.Select(r => Write(r, 1, null))], Token);
        }

        await using var mark = Database.CreateDbContext();
        var store = new RecipeNutritionStore(mark);

        (await store.MarkStaleByProductsWithDishTypeAsync([], Token)).ShouldBe(0);
        (await store.MarkStaleByProductsWithDishTypeAsync([ShoppingSeed.Tomato], Token)).ShouldBe(1);

        (await RowAsync(ShoppingSeed.Soup)).IsStale.ShouldBeTrue();
        (await RowAsync(ShoppingSeed.Pasta)).IsStale.ShouldBeFalse();
        (await RowAsync(ShoppingSeed.Stew)).IsStale.ShouldBeFalse();
    }

    /// <summary>Changes the row from outside just before the first save, so its concurrency token is out of date.</summary>
    private sealed class ConcurrentChange(string connectionString, string sql) : SaveChangesInterceptor
    {
        public int Saves { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Saves++ == 0)
            {
                await using var connection = new SqlConnection(connectionString);
                await connection.OpenAsync(cancellationToken);
                await using DbCommand command = new SqlCommand(sql, connection);
                (await command.ExecuteNonQueryAsync(cancellationToken)).ShouldBe(1);
            }

            return result;
        }
    }

    private FridgeForkDbContext InterceptedContext(ConcurrentChange change)
    {
        var options = new DbContextOptionsBuilder<FridgeForkDbContext>();
        options.UseFridgeForkSqlServer(Database.ConnectionString, enableRetryOnFailure: false);
        options.AddInterceptors(change);
        return new FridgeForkDbContext(options.Options);
    }

    private static AuditEntry Audit(string action, Guid target) => new(Guid.NewGuid(), action, "Test", target.ToString(), null, "{}");

    [Fact]
    public async Task SetDishType_AConcurrentChangeToTheRecipe_IsNeitherAnErrorNorOverwritten()
    {
        await SeedDatabaseAsync();
        var change = new ConcurrentChange(Database.ConnectionString, $"UPDATE Recipes SET Minutes = 99 WHERE Id = '{ShoppingSeed.Soup}'");
        await using var db = InterceptedContext(change);

        var outcome = await new RecipeNutritionAdminStore(db).SetDishTypeAsync(
            new RecipeDishTypeChange(
                ShoppingSeed.Soup, DishType.Oven, LabelSource.Admin, LabelConfidence.High, T0,
                Audit(AuditActions.RecipeDishTypeUpdated, ShoppingSeed.Soup)),
            Token);

        outcome.ShouldBe(RecipeDishTypeOutcome.Changed);
        change.Saves.ShouldBe(2, "the first save must have hit the concurrency token");
        var recipe = await RecipeRowAsync(ShoppingSeed.Soup);
        recipe.Minutes.ShouldBe(99);
        recipe.DishType.ShouldBe(DishType.Oven);
        (await AuditAsync(AuditActions.RecipeDishTypeUpdated)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task SetYieldGroup_AConcurrentChangeToTheProfile_IsNeitherAnErrorNorOverwritten()
    {
        await SeedDatabaseAsync();
        var change = new ConcurrentChange(
            Database.ConnectionString,
            $"UPDATE ProductNutritionProfiles SET DensityGPerMl = 1.5 WHERE ProductId = '{ShoppingSeed.Tomato}'");
        await using var db = InterceptedContext(change);

        var outcome = await new NutritionReviewStore(db).SetYieldGroupAsync(
            new NutritionYieldGroupChange(
                ShoppingSeed.Tomato, YieldGroup.Vegetables, LabelSource.Admin, LabelConfidence.High, T0,
                Audit(AuditActions.NutritionYieldGroupUpdated, ShoppingSeed.Tomato)),
            Token);

        outcome.ShouldBe(NutritionYieldGroupOutcome.Changed);
        change.Saves.ShouldBe(2, "the first save must have hit the concurrency token");
        var profile = await ProfileAsync(ShoppingSeed.Tomato);
        profile.DensityGPerMl.ShouldBe(1.5m);
        profile.YieldGroup.ShouldBe(YieldGroup.Vegetables);
        (await AuditAsync(AuditActions.NutritionYieldGroupUpdated)).Count.ShouldBe(1);
    }
}

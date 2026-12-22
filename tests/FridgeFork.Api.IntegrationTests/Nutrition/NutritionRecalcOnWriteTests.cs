using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Api.IntegrationTests.Spins;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Nutrition;

/// <summary>
/// Synchronous nutrition recalculation on recipe writes (nutrition plan section 5.5): an admin recipe create/update and a user
/// recipe submit/edit store a fresh <c>RecipeNutrition</c> row in the same request, and a calculation failure never fails the write.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class NutritionRecalcOnWriteTests(SqlServerFixture database) : PlanApiTestBase(database)
{
    private static object AdminBody(int servings) => new
    {
        baseServings = servings,
        minutes = 30,
        prepMinutes = 10,
        cookMinutes = 20,
        difficulty = "easy",
        course = "main",
        cuisine = "bulgarian",
        visibility = "public",
        sourceUrl = "https://example.test/recipe",
        translations = new[]
        {
            new { lang = "bg", title = "Рецепта за хранене", description = "Описание.", approve = false },
            new { lang = "en", title = "Nutrition recipe", description = "Description.", approve = false },
            new { lang = "fi", title = "Ravintoresepti", description = "Kuvaus.", approve = false },
        },
        ingredients = new[]
        {
            new { productId = ShoppingSeed.Tomato, quantity = new { unit = "gram", amount = 300m }, isOptional = false, notes = (object?)null },
        },
        steps = new[]
        {
            new { texts = new[] { new { lang = "bg", text = "Нарежете." }, new { lang = "en", text = "Chop." }, new { lang = "fi", text = "Pilko." } } },
        },
    };

    private static object UserBody(int servings) => new
    {
        lang = "en",
        title = "My nutrition soup",
        description = (string?)null,
        baseServings = servings,
        minutes = 20,
        prepMinutes = (int?)null,
        cookMinutes = (int?)null,
        difficulty = (string?)null,
        course = "starter",
        cuisine = (string?)null,
        ingredients = new[]
        {
            new { productId = ShoppingSeed.Tomato, quantity = new { unit = "gram", amount = 300 }, isOptional = false, note = (string?)null },
        },
        steps = new[] { "Cook it." },
        visibility = "private",
    };

    /// <summary>The seeded catalogue plus a Confirmed food for tomato (20 kcal per 100 g), so 300 g of tomato has energy.</summary>
    private static async Task SeedWithTomatoFoodAsync(FridgeForkDbContext db)
    {
        await ShoppingSeed.SeedAsync(db);
        var now = DateTime.UtcNow;
        var source = new NutritionSource { Code = "fineli", Name = "Fineli", AttributionText = "Fineli", ImportedAt = now };
        db.NutritionSources.Add(source);
        var food = new FoodNutrition
        {
            Source = source,
            SourceFoodId = "tomato",
            State = FoodState.Raw,
            EnergyKcal = 20m,
            ProteinG = 1m,
            CarbohydrateG = 3m,
            FatG = 0.2m,
            ImportedAt = now,
            UpdatedAt = now,
        };
        db.FoodNutrition.Add(food);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        db.ProductNutritionProfiles.Add(new ProductNutritionProfile
        {
            ProductId = ShoppingSeed.Tomato,
            FoodNutritionId = food.Id,
            MatchStatus = NutritionMatchStatus.Confirmed,
            UpdatedAt = now,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<RecipeNutrition?> RowAsync(Guid recipeId)
    {
        await using var db = Database.CreateDbContext();
        return await db.RecipeNutrition.AsNoTracking().SingleOrDefaultAsync(n => n.RecipeId == recipeId, Token);
    }

    private async Task<Guid> CreateAdminRecipeAsync(string bearer, int servings)
    {
        using var response = await App.PostAsync("/api/v1/admin/recipes", AdminBody(servings), bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        return (await TestApp.JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private async Task UpdateAdminRecipeAsync(string bearer, Guid id, int servings)
    {
        using var current = await App.GetAsync($"/api/v1/admin/recipes/{id}", bearer);
        var etag = (await TestApp.JsonAsync(current)).GetProperty("etag").GetString()!;
        using var response = await App.SendAsync(
            HttpMethod.Put, $"/api/v1/admin/recipes/{id}", AdminBody(servings), bearer,
            headers: new Dictionary<string, string> { ["If-Match"] = etag });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task AdminCreate_AndUpdate_RecalculateInTheSameRequest()
    {
        await StartAsync(SeedWithTomatoFoodAsync);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);

        var id = await CreateAdminRecipeAsync(admin.AccessToken, 4);
        var created = (await RowAsync(id)).ShouldNotBeNull();
        created.BaseServings.ShouldBe(4);
        created.EnergyKcal.ShouldBe(60m);
        created.Status.ShouldNotBe(NutritionStatus.Unavailable);
        created.IsStale.ShouldBeFalse();

        await UpdateAdminRecipeAsync(admin.AccessToken, id, 6);
        var updated = (await RowAsync(id)).ShouldNotBeNull();
        updated.BaseServings.ShouldBe(6);
        updated.CalculatedAt.ShouldBeGreaterThanOrEqualTo(created.CalculatedAt);

        await using var db = Database.CreateDbContext();
        (await db.RecipeNutritionHistory.CountAsync(h => h.RecipeId == id && h.Trigger == NutritionTrigger.Edit, Token)).ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task UserRecipeSubmit_AndEdit_RecalculateInTheSameRequest()
    {
        await StartAsync(SeedWithTomatoFoodAsync);
        var (_, author) = await SignedInAsync(RoleLevel.User);

        using var created = await App.PostAsync("/api/v1/me/recipes", UserBody(2), author.AccessToken);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Token));
        var id = (await TestApp.JsonAsync(created)).GetProperty("id").GetGuid();
        (await RowAsync(id)).ShouldNotBeNull().BaseServings.ShouldBe(2);

        using var list = await App.GetAsync("/api/v1/me/recipes", author.AccessToken);
        var etag = (await TestApp.JsonAsync(list)).GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("id").GetGuid() == id).GetProperty("etag").GetString()!;
        using var updated = await App.SendAsync(
            HttpMethod.Put, $"/api/v1/me/recipes/{id}", UserBody(5), author.AccessToken,
            headers: new Dictionary<string, string> { ["If-Match"] = etag });
        updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync(Token));

        (await RowAsync(id)).ShouldNotBeNull().BaseServings.ShouldBe(5);
    }

    [Fact]
    public async Task ARecalculationFailure_DoesNotFailTheWrite()
    {
        await StartAsync(SeedWithTomatoFoodAsync, configureServices: services =>
        {
            foreach (var d in services.Where(s => s.ServiceType == typeof(INutritionInputReader)).ToList())
            {
                services.Remove(d);
            }

            services.AddScoped<INutritionInputReader, ThrowingReader>();
        });
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);
        var (_, author) = await SignedInAsync(RoleLevel.User);

        var id = await CreateAdminRecipeAsync(admin.AccessToken, 4);
        await UpdateAdminRecipeAsync(admin.AccessToken, id, 5);
        using var mine = await App.PostAsync("/api/v1/me/recipes", UserBody(2), author.AccessToken);
        mine.StatusCode.ShouldBe(HttpStatusCode.Created, await mine.Content.ReadAsStringAsync(Token));

        (await RowAsync(id)).ShouldBeNull(); // the write stands; the worker or the next edit calculates it
        await using var db = Database.CreateDbContext();
        (await db.Recipes.AsNoTracking().SingleAsync(r => r.Id == id, Token)).BaseServings.ShouldBe(5);
    }

    private sealed class ThrowingReader : INutritionInputReader
    {
        public Task<NutritionInputBatch> ReadAsync(IReadOnlyCollection<Guid> recipeIds, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("the calculation input could not be read");
    }
}

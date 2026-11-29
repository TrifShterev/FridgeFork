using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Api.IntegrationTests.Spins;
using FridgeFork.Application.Kitchen;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Kitchen;

/// <summary>
/// The shared plumbing of the My Kitchen integration tests: the seeded catalogue (<see cref="ShoppingSeed"/>), signed-in
/// accounts by plan, and the menu, cookbook and planner routes. Concrete classes carry the collection and trait themselves.
/// </summary>
public abstract class KitchenApiTestBase(SqlServerFixture database) : PlanApiTestBase(database)
{
    protected const string MenusUrl = "/api/v1/me/menus";
    protected const string CookbooksUrl = "/api/v1/me/cookbooks";
    protected const string PlanUrl = "/api/v1/me/meal-plan";
    protected const string EntriesUrl = "/api/v1/me/meal-plan/entries";
    protected const string PushUrl = "/api/v1/me/meal-plan/shopping-list";
    protected const string SearchUrl = "/api/v1/me/kitchen/search";
    protected const string DashboardUrl = "/api/v1/me/dashboard?lang=en";

    protected static DateOnly Today(TestApp app) => MealPlanRules.Today(app.Clock.GetUtcNow());

    protected static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Saves each recipe for the caller (asserts 204).</summary>
    protected async Task SaveRecipesAsync(string bearer, params Guid[] recipes)
    {
        foreach (var recipe in recipes)
        {
            using var response = await App.SendAsync(HttpMethod.Put, $"/api/v1/me/saved-recipes/{recipe}", bearer: bearer);
            response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Token));
        }
    }

    /// <summary>Saves the menu of three recipes (asserts 204).</summary>
    protected async Task SaveMenuAsync(string bearer, Guid starter, Guid main, Guid dessert)
    {
        using var response = await App.SendAsync(
            HttpMethod.Put,
            $"/api/v1/me/saved-menus/{MenuKey.From(starter, main, dessert)}",
            new { starterId = starter, mainId = main, dessertId = dessert, theme = (string?)null },
            bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Token));
    }

    protected static object[] Items(params (Guid Recipe, string Course)[] items) =>
        [.. items.Select(i => (object)new { recipeId = i.Recipe, course = i.Course })];

    protected Task<HttpResponseMessage> CreateMenuAsync(string bearer, string name, params (Guid Recipe, string Course)[] items) =>
        App.PostAsync(MenusUrl, new { name, items = Items(items) }, bearer);

    /// <summary>Creates a custom menu and returns its JSON (asserts 201).</summary>
    protected async Task<JsonElement> CreateMenuOkAsync(string bearer, string name, params (Guid Recipe, string Course)[] items)
    {
        using var response = await CreateMenuAsync(bearer, name, items);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    protected async Task<Guid> CreateMenuIdAsync(string bearer, string name, params (Guid Recipe, string Course)[] items) =>
        (await CreateMenuOkAsync(bearer, name, items)).GetProperty("id").GetGuid();

    protected Task<HttpResponseMessage> CreateCookbookAsync(string bearer, string name, string? description = null, params (string Kind, Guid Id)[] entries) =>
        App.PostAsync(CookbooksUrl, new { name, description, entries = entries.Select(e => new { kind = e.Kind, id = e.Id }).ToArray() }, bearer);

    /// <summary>Creates a cookbook and returns its JSON (asserts 201).</summary>
    protected async Task<JsonElement> CreateCookbookOkAsync(string bearer, string name, params (string Kind, Guid Id)[] entries)
    {
        using var response = await CreateCookbookAsync(bearer, name, null, entries);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    protected Task<HttpResponseMessage> AddEntryAsync(
        string bearer,
        DateOnly date,
        string slot,
        string kind,
        Guid id,
        int? position = null,
        int? servings = null,
        string? time = null) =>
        App.PostAsync(EntriesUrl, new { date = Iso(date), slot, target = new { kind, id }, position, servings, time }, bearer);

    /// <summary>Adds an entry and returns its JSON (asserts 201).</summary>
    protected async Task<JsonElement> AddEntryOkAsync(string bearer, DateOnly date, string slot, string kind, Guid id, int? position = null, string? time = null)
    {
        using var response = await AddEntryAsync(bearer, date, slot, kind, id, position, time: time);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    protected async Task<JsonElement> PlanAsync(string bearer, DateOnly from, DateOnly to)
    {
        using var response = await App.GetAsync($"{PlanUrl}?from={Iso(from)}&to={Iso(to)}", bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    /// <summary>A SuperAdmin, signed in with the second factor (role changes are administered by one).</summary>
    protected async Task<ApiSession> SuperAdminAsync()
    {
        var admin = await App.CreateUserAsync(Roles.Admin);
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
        {
            (await roles.CreateAsync(new IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
        }

        (await users.AddToRoleAsync((await users.FindByIdAsync(admin.Id.ToString())).ShouldNotBeNull(), Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        return await App.LoginAdminAsync(admin);
    }

    protected async Task ChangeRoleAsync(Guid user, string role, string superAdminBearer)
    {
        using var response = await App.SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{user}/role", new { role, proExpiresAt = (DateTimeOffset?)null }, superAdminBearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    /// <summary>Runs <paramref name="action"/> on a context over the administrator connection (arrange and assert).</summary>
    protected async Task<T> WithDbAsync<T>(Func<FridgeForkDbContext, Task<T>> action)
    {
        await using var db = Database.CreateDbContext();
        return await action(db);
    }

    /// <summary>
    /// A recipe the caller wrote (<see cref="Origin.User"/>), inserted directly with the given publication state. A
    /// <see cref="Visibility.Public"/> one is listed only after <see cref="ReloadCatalogueAsync"/> (the index is in memory).
    /// </summary>
    protected async Task<Guid> AddOwnRecipeAsync(Guid authorId, string slug, Visibility visibility = Visibility.Pending)
    {
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await WithDbAsync(async db =>
        {
            db.Recipes.Add(new Recipe
            {
                Id = id,
                Slug = slug,
                Minutes = 15,
                BaseServings = 2,
                Difficulty = Difficulty.Easy,
                Course = Course.Main,
                Cuisine = "bulgarian",
                ClassificationStatus = ClassificationStatus.Confirmed,
                Origin = Origin.User,
                AuthorId = authorId,
                Visibility = visibility,
                CreatedAt = now,
                UpdatedAt = now,
                Translations =
                [
                    new RecipeTranslation { RecipeId = id, Lang = Language.En, Title = slug, Description = "Own.", Status = TranslationStatus.Source, UpdatedAt = now },
                ],
            });
            // The catalogue index lists only recipes with at least one required ingredient, so a listed one needs a line.
            db.RecipeIngredients.Add(new RecipeIngredient
            {
                Id = Guid.NewGuid(),
                RecipeId = id,
                Position = 0,
                ProductId = ShoppingSeed.Tomato,
                Quantity = Quantity.Of(200, Unit.Gram),
                IsOptional = false,
            });
            await db.SaveChangesAsync(Token);
            return 0;
        });
        return id;
    }

    /// <summary>Changes a recipe's publication state in the database (what a moderator's action leaves behind).</summary>
    protected async Task SetVisibilityAsync(Guid recipeId, Visibility visibility) =>
        await WithDbAsync(db => db.Recipes.Where(r => r.Id == recipeId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Visibility, visibility), Token));

    /// <summary>Rebuilds the in-memory catalogue index from the database, as the admin reload does, in the app under test.</summary>
    protected async Task ReloadCatalogueAsync()
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CatalogueIndexRefresher>().ReloadAsync(Token);
    }
}

using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Api.IntegrationTests.Spins;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Nutrition;

/// <summary>
/// <c>Recipe.ServingsSource</c> through the real handlers and stores (nutrition plan section 5.6): an admin create stores
/// Admin; an admin update stores Admin only when the base servings change and keeps the stored source otherwise; a user
/// recipe write stores Source. The migration backfill is checked in <see cref="NutritionMigrationTests"/>.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class ServingsSourceApiTests(SqlServerFixture database) : PlanApiTestBase(database)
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
            new { lang = "bg", title = "Рецепта за порции", description = "Описание.", approve = false },
            new { lang = "en", title = "Servings recipe", description = "Description.", approve = false },
            new { lang = "fi", title = "Annosresepti", description = "Kuvaus.", approve = false },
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
        title = "My servings soup",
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

    private async Task<(Guid Id, string Etag)> CreateAdminRecipeAsync(string bearer, int servings)
    {
        using var response = await App.PostAsync("/api/v1/admin/recipes", AdminBody(servings), bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(response);
        return (json.GetProperty("id").GetGuid(), json.GetProperty("etag").GetString()!);
    }

    private async Task<string> UpdateAdminRecipeAsync(string bearer, Guid id, string etag, int servings)
    {
        using var response = await App.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/recipes/{id}",
            AdminBody(servings),
            bearer,
            headers: new Dictionary<string, string> { ["If-Match"] = etag });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return (await TestApp.JsonAsync(response)).GetProperty("etag").GetString()!;
    }

    private async Task<string> CurrentAdminEtagAsync(string bearer, Guid id)
    {
        using var response = await App.GetAsync($"/api/v1/admin/recipes/{id}", bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await TestApp.JsonAsync(response)).GetProperty("etag").GetString()!;
    }

    private async Task<(ServingsSource Source, int Servings)> StoredAsync(Guid id)
    {
        await using var db = Database.CreateDbContext();
        var row = await db.Recipes.AsNoTracking().Where(r => r.Id == id).Select(r => new { r.ServingsSource, r.BaseServings }).SingleAsync(Token);
        return (row.ServingsSource, row.BaseServings);
    }

    private async Task SetSourceAsync(Guid id, ServingsSource source)
    {
        await using var db = Database.CreateDbContext();
        (await db.Recipes.Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.ServingsSource, source), Token)).ShouldBe(1);
    }

    [Fact]
    public async Task AdminCreate_StoresServingsSourceAdmin()
    {
        await StartSeededAsync();
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);

        var (id, _) = await CreateAdminRecipeAsync(admin.AccessToken, 4);

        (await StoredAsync(id)).ShouldBe((ServingsSource.Admin, 4));
    }

    [Fact]
    public async Task AdminUpdate_ChangedServings_StoreAdmin_EvenOverAnAiVerifiedValue()
    {
        await StartSeededAsync();
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);
        var (id, _) = await CreateAdminRecipeAsync(admin.AccessToken, 4);
        await SetSourceAsync(id, ServingsSource.AiVerified);

        await UpdateAdminRecipeAsync(admin.AccessToken, id, await CurrentAdminEtagAsync(admin.AccessToken, id), 6);

        (await StoredAsync(id)).ShouldBe((ServingsSource.Admin, 6));
    }

    [Theory]
    [InlineData(ServingsSource.AiVerified)]
    [InlineData(ServingsSource.AiCorrected)]
    [InlineData(ServingsSource.SourceText)]
    [InlineData(ServingsSource.AiEstimated)]
    [InlineData(ServingsSource.Source)]
    public async Task AdminUpdate_UnchangedServings_KeepTheStoredSource(ServingsSource stored)
    {
        await StartSeededAsync();
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);
        var (id, _) = await CreateAdminRecipeAsync(admin.AccessToken, 4);
        await SetSourceAsync(id, stored);

        await UpdateAdminRecipeAsync(admin.AccessToken, id, await CurrentAdminEtagAsync(admin.AccessToken, id), 4);

        (await StoredAsync(id)).ShouldBe((stored, 4));
    }

    [Fact]
    public async Task UserRecipeSubmit_AndUpdate_StoreServingsSourceSource()
    {
        await StartSeededAsync();
        var (_, author) = await SignedInAsync(RoleLevel.User);

        using var created = await App.PostAsync("/api/v1/me/recipes", UserBody(2), author.AccessToken);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Token));
        var id = (await TestApp.JsonAsync(created)).GetProperty("id").GetGuid();
        (await StoredAsync(id)).ShouldBe((ServingsSource.Source, 2));

        // Something else set it, then the author edits the recipe (still waiting for approval): the author's value is the source again.
        await SetSourceAsync(id, ServingsSource.Admin);
        var etag = await MyEtagAsync(author.AccessToken, id);

        using var updated = await App.SendAsync(
            HttpMethod.Put,
            $"/api/v1/me/recipes/{id}",
            UserBody(5),
            author.AccessToken,
            headers: new Dictionary<string, string> { ["If-Match"] = etag });

        updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync(Token));
        (await StoredAsync(id)).ShouldBe((ServingsSource.Source, 5));
    }

    private async Task<string> MyEtagAsync(string bearer, Guid id)
    {
        using var response = await App.GetAsync("/api/v1/me/recipes", bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(response);
        return json.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == id).GetProperty("etag").GetString()!;
    }
}

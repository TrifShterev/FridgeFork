using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Api.IntegrationTests.Spins;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Nutrition;

/// <summary>
/// <c>Recipe.FinalWeightGrams</c> ("Final weight after cooking (g)", nutrition plan section 9) through the admin and the
/// author's recipe routes: stored and returned on create/submit and update/edit, null clears it, 0 / negative / 20,001 are 400,
/// someone else's recipe is 404, a stored weight gives the recipe page its per 100 g values (switch on) and clearing it removes
/// them, and the admin update audit lists <c>finalWeightGrams</c> only when it changed. Tomato 300 g at 20 kcal per 100 g is 60 kcal in
/// all, so a 600 g dish is 10 kcal per 100 g.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class FinalWeightApiTests(SqlServerFixture database) : PlanApiTestBase(database)
{
    private static readonly Dictionary<string, string?> On = new() { ["Nutrition:Enabled"] = "true" };

    private static object AdminBody(int? finalWeight, int minutes = 30, string title = "Final weight recipe") => new
    {
        baseServings = 4,
        minutes,
        prepMinutes = 10,
        cookMinutes = 20,
        difficulty = "easy",
        course = "main",
        cuisine = "bulgarian",
        visibility = "public",
        sourceUrl = "https://example.test/recipe",
        finalWeightGrams = finalWeight,
        translations = new[]
        {
            new { lang = "bg", title = "Рецепта с тегло", description = "Описание.", approve = true },
            new { lang = "en", title = title, description = "Description.", approve = true },
            new { lang = "fi", title = "Painoresepti", description = "Kuvaus.", approve = true },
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

    private static object UserBody(int? finalWeight, string title = "My final weight soup") => new
    {
        lang = "en",
        title,
        description = (string?)null,
        baseServings = 2,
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
        finalWeightGrams = finalWeight,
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

    private static bool IsNull(JsonElement parent, string name) =>
        !parent.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null;

    private async Task<JsonElement> CreateAdminAsync(string bearer, int? finalWeight, string title = "Final weight recipe")
    {
        using var response = await App.PostAsync("/api/v1/admin/recipes", AdminBody(finalWeight, title: title), bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private async Task<HttpResponseMessage> PutAdminAsync(string bearer, Guid id, object body)
    {
        using var current = await App.GetAsync($"/api/v1/admin/recipes/{id}", bearer);
        var etag = (await TestApp.JsonAsync(current)).GetProperty("etag").GetString()!;
        return await App.SendAsync(
            HttpMethod.Put, $"/api/v1/admin/recipes/{id}", body, bearer,
            headers: new Dictionary<string, string> { ["If-Match"] = etag });
    }

    private async Task<int?> StoredWeightAsync(Guid id)
    {
        await using var db = Database.CreateDbContext();
        return await db.Recipes.AsNoTracking().Where(r => r.Id == id).Select(r => r.FinalWeightGrams).SingleAsync(Token);
    }

    private async Task<JsonElement> PublicPageAsync(string slug)
    {
        using var response = await App.GetAsync($"/api/v1/recipes/{slug}?lang=en");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private async Task<(Guid Id, string Etag)> SubmitUserAsync(string bearer, int? finalWeight, string title = "My final weight soup")
    {
        using var response = await App.PostAsync("/api/v1/me/recipes", UserBody(finalWeight, title), bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(response);
        return (json.GetProperty("id").GetGuid(), json.GetProperty("etag").GetString()!);
    }

    private Task<HttpResponseMessage> PutUserAsync(string? bearer, Guid id, string etag, object body) =>
        App.SendAsync(HttpMethod.Put, $"/api/v1/me/recipes/{id}", body, bearer, headers: new Dictionary<string, string> { ["If-Match"] = etag });

    // ---------------------------------------------------------------- admin

    [Fact]
    public async Task AdminCreate_StoresTheWeight_AndTheResponseAndTheReadReturnIt()
    {
        await StartAsync(SeedWithTomatoFoodAsync, On);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);

        var created = await CreateAdminAsync(admin.AccessToken, 600);

        created.GetProperty("finalWeightGrams").GetInt32().ShouldBe(600);
        var id = created.GetProperty("id").GetGuid();
        (await StoredWeightAsync(id)).ShouldBe(600);
        using var read = await App.GetAsync($"/api/v1/admin/recipes/{id}", admin.AccessToken);
        (await TestApp.JsonAsync(read)).GetProperty("finalWeightGrams").GetInt32().ShouldBe(600);
    }

    [Fact]
    public async Task AdminCreate_WithoutAWeight_StoresNull()
    {
        await StartAsync(SeedWithTomatoFoodAsync, On);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);

        var created = await CreateAdminAsync(admin.AccessToken, null);

        IsNull(created, "finalWeightGrams").ShouldBeTrue();
        (await StoredWeightAsync(created.GetProperty("id").GetGuid())).ShouldBeNull();
    }

    [Fact]
    public async Task AdminUpdate_ChangesTheWeight_AndNullClearsIt()
    {
        await StartAsync(SeedWithTomatoFoodAsync, On);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);
        var id = (await CreateAdminAsync(admin.AccessToken, 600)).GetProperty("id").GetGuid();

        using var changed = await PutAdminAsync(admin.AccessToken, id, AdminBody(900));
        changed.StatusCode.ShouldBe(HttpStatusCode.OK, await changed.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(changed)).GetProperty("finalWeightGrams").GetInt32().ShouldBe(900);
        (await StoredWeightAsync(id)).ShouldBe(900);

        using var cleared = await PutAdminAsync(admin.AccessToken, id, AdminBody(null));
        cleared.StatusCode.ShouldBe(HttpStatusCode.OK, await cleared.Content.ReadAsStringAsync(Token));
        IsNull(await TestApp.JsonAsync(cleared), "finalWeightGrams").ShouldBeTrue();
        (await StoredWeightAsync(id)).ShouldBeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(20001)]
    public async Task AdminWrite_RejectsAnOutOfRangeWeight_AndStoresNothing(int grams)
    {
        await StartAsync(SeedWithTomatoFoodAsync, On);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);
        var id = (await CreateAdminAsync(admin.AccessToken, 600)).GetProperty("id").GetGuid();

        using var create = await App.PostAsync("/api/v1/admin/recipes", AdminBody(grams, title: "Another recipe"), admin.AccessToken);
        await create.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");
        using var update = await PutAdminAsync(admin.AccessToken, id, AdminBody(grams));
        await update.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");

        (await StoredWeightAsync(id)).ShouldBe(600);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20000)]
    public async Task AdminWrite_AcceptsTheBounds(int grams)
    {
        await StartAsync(SeedWithTomatoFoodAsync, On);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);

        var created = await CreateAdminAsync(admin.AccessToken, grams);

        created.GetProperty("finalWeightGrams").GetInt32().ShouldBe(grams);
    }

    // ---------------------------------------------------------------- per 100 g follows the weight

    [Fact]
    public async Task AWeight_GivesTheRecipePagePer100G_AndClearingItRemovesThem()
    {
        await StartAsync(SeedWithTomatoFoodAsync, On);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);
        var created = await CreateAdminAsync(admin.AccessToken, null);
        var id = created.GetProperty("id").GetGuid();
        var slug = created.GetProperty("slug").GetString()!;

        IsNull((await PublicPageAsync(slug)).GetProperty("nutrition"), "per100G").ShouldBeTrue(); // no weight yet

        using var set = await PutAdminAsync(admin.AccessToken, id, AdminBody(600));
        set.StatusCode.ShouldBe(HttpStatusCode.OK, await set.Content.ReadAsStringAsync(Token));
        var per100 = (await PublicPageAsync(slug)).GetProperty("nutrition").GetProperty("per100G");
        per100.ValueKind.ShouldBe(JsonValueKind.Object);
        per100.GetProperty("energyKcal").GetInt32().ShouldBe(10); // 60 kcal in 600 g

        using var heavier = await PutAdminAsync(admin.AccessToken, id, AdminBody(300));
        heavier.StatusCode.ShouldBe(HttpStatusCode.OK, await heavier.Content.ReadAsStringAsync(Token));
        (await PublicPageAsync(slug)).GetProperty("nutrition").GetProperty("per100G").GetProperty("energyKcal").GetInt32().ShouldBe(20);

        using var cleared = await PutAdminAsync(admin.AccessToken, id, AdminBody(null));
        cleared.StatusCode.ShouldBe(HttpStatusCode.OK, await cleared.Content.ReadAsStringAsync(Token));
        IsNull((await PublicPageAsync(slug)).GetProperty("nutrition"), "per100G").ShouldBeTrue();
    }

    [Fact]
    public async Task AWeightOnACreate_GivesPer100G_WithoutASecondWrite()
    {
        await StartAsync(SeedWithTomatoFoodAsync, On);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);

        var created = await CreateAdminAsync(admin.AccessToken, 600);

        (await PublicPageAsync(created.GetProperty("slug").GetString()!)).GetProperty("nutrition").GetProperty("per100G")
            .GetProperty("energyKcal").GetInt32().ShouldBe(10);
    }

    // ---------------------------------------------------------------- user recipes

    [Fact]
    public async Task UserSubmit_AndEdit_StoreTheWeight_AndReturnIt_AndNullClearsIt()
    {
        await StartAsync(SeedWithTomatoFoodAsync, On);
        var (_, author) = await SignedInAsync(RoleLevel.User);

        var (id, etag) = await SubmitUserAsync(author.AccessToken, 750);
        (await StoredWeightAsync(id)).ShouldBe(750);
        using (var read = await App.GetAsync($"/api/v1/me/recipes/{id}", author.AccessToken))
        {
            (await TestApp.JsonAsync(read)).GetProperty("finalWeightGrams").GetInt32().ShouldBe(750);
        }

        using var edited = await PutUserAsync(author.AccessToken, id, etag, UserBody(900));
        edited.StatusCode.ShouldBe(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync(Token));
        var editedJson = await TestApp.JsonAsync(edited);
        editedJson.GetProperty("finalWeightGrams").GetInt32().ShouldBe(900);
        (await StoredWeightAsync(id)).ShouldBe(900);

        using var cleared = await PutUserAsync(author.AccessToken, id, editedJson.GetProperty("etag").GetString()!, UserBody(null));
        cleared.StatusCode.ShouldBe(HttpStatusCode.OK, await cleared.Content.ReadAsStringAsync(Token));
        IsNull(await TestApp.JsonAsync(cleared), "finalWeightGrams").ShouldBeTrue();
        (await StoredWeightAsync(id)).ShouldBeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(20001)]
    public async Task UserWrite_RejectsAnOutOfRangeWeight(int grams)
    {
        await StartAsync(SeedWithTomatoFoodAsync, On);
        var (_, author) = await SignedInAsync(RoleLevel.User);
        var (id, etag) = await SubmitUserAsync(author.AccessToken, 750);

        using var submit = await App.PostAsync("/api/v1/me/recipes", UserBody(grams, "Second soup"), author.AccessToken);
        await submit.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");
        using var edit = await PutUserAsync(author.AccessToken, id, etag, UserBody(grams));
        await edit.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");

        (await StoredWeightAsync(id)).ShouldBe(750);
    }

    [Fact]
    public async Task AnotherUsersPut_Gets404_AndTheWeightIsUnchanged()
    {
        await StartAsync(SeedWithTomatoFoodAsync, On);
        var (_, author) = await SignedInAsync(RoleLevel.User);
        var (_, stranger) = await SignedInAsync(RoleLevel.User);
        var (id, etag) = await SubmitUserAsync(author.AccessToken, 750);

        using var put = await PutUserAsync(stranger.AccessToken, id, etag, UserBody(1234));
        put.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        using var get = await App.GetAsync($"/api/v1/me/recipes/{id}", stranger.AccessToken);
        get.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await StoredWeightAsync(id)).ShouldBe(750);
    }

    [Fact]
    public async Task AGuestPut_Gets401()
    {
        await StartAsync(SeedWithTomatoFoodAsync, On);
        var (_, author) = await SignedInAsync(RoleLevel.User);
        var (id, etag) = await SubmitUserAsync(author.AccessToken, 750);

        using var put = await PutUserAsync(null, id, etag, UserBody(1234));

        put.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await StoredWeightAsync(id)).ShouldBe(750);
    }

    // ---------------------------------------------------------------- audit

    private async Task<List<string>> UpdateAuditFieldsAsync(Guid recipeId)
    {
        await using var db = Database.CreateDbContext();
        var rows = await db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == AuditActions.RecipeUpdate && a.TargetId == recipeId.ToString())
            .OrderBy(a => a.Id)
            .Select(a => a.DetailsJson)
            .ToListAsync(Token);
        rows.ShouldNotBeEmpty();
        using var json = JsonDocument.Parse(rows[^1]!);
        return json.RootElement.GetProperty("fields").EnumerateArray().Select(f => f.GetString()!).ToList();
    }

    [Fact]
    public async Task TheAdminUpdateAudit_ListsFinalWeightGrams_OnlyWhenItChanged()
    {
        await StartAsync(SeedWithTomatoFoodAsync, On);
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);
        var id = (await CreateAdminAsync(admin.AccessToken, 600)).GetProperty("id").GetGuid();

        // Only the minutes change: the weight stays 600.
        using var minutes = await PutAdminAsync(admin.AccessToken, id, AdminBody(600, minutes: 45));
        minutes.StatusCode.ShouldBe(HttpStatusCode.OK, await minutes.Content.ReadAsStringAsync(Token));
        var minutesFields = await UpdateAuditFieldsAsync(id);
        minutesFields.ShouldContain("minutes");
        minutesFields.ShouldNotContain("finalWeightGrams");

        // The weight changes (minutes stay 45).
        using var weight = await PutAdminAsync(admin.AccessToken, id, AdminBody(700, minutes: 45));
        weight.StatusCode.ShouldBe(HttpStatusCode.OK, await weight.Content.ReadAsStringAsync(Token));
        var weightFields = await UpdateAuditFieldsAsync(id);
        weightFields.ShouldContain("finalWeightGrams");
        weightFields.ShouldNotContain("minutes");

        // Clearing is a change too.
        using var cleared = await PutAdminAsync(admin.AccessToken, id, AdminBody(null, minutes: 45));
        cleared.StatusCode.ShouldBe(HttpStatusCode.OK, await cleared.Content.ReadAsStringAsync(Token));
        (await UpdateAuditFieldsAsync(id)).ShouldContain("finalWeightGrams");
    }
}

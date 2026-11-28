using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Admin;

/// <summary>PATCH /admin/recipes/{id} (classification), POST /admin/catalogue/reload and GET /admin/go-live-status.</summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class ClassifyReloadAndGoLiveTests(SqlServerFixture database) : DatabaseTest(database)
{
    private SeededRecipe _soup = null!;
    private SeededRecipe _stew = null!;
    private string _token = null!;
    private TestUser _admin = null!;

    private async Task StartSeededAsync()
    {
        await StartAsync(async db =>
        {
            _soup = await CatalogueSeed.AddRecipeAsync(db, "tomato-soup");
            _stew = await CatalogueSeed.AddRecipeAsync(db, "bean-stew", TranslationStatus.Reviewed, TranslationStatus.Reviewed);
        });
        _admin = await App.CreateUserAsync(Roles.Admin);
        _token = (await App.LoginAdminAsync(_admin)).AccessToken;
    }

    // ---------------------------------------------------------------- classification

    [Fact]
    public async Task Classify_SetsCourseAndCuisine_AndConfirmsThem()
    {
        await StartSeededAsync();

        using var response = await App.SendAsync(HttpMethod.Patch, $"/api/v1/admin/recipes/{_soup.Id}", new { course = "dessert", cuisine = "greek" }, _token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var recipe = await TestApp.JsonAsync(response);
        recipe.GetProperty("course").GetString().ShouldBe("dessert");
        recipe.GetProperty("cuisine").GetString().ShouldBe("greek");
        recipe.GetProperty("classification").GetString().ShouldBe("confirmed");
    }

    [Fact]
    public async Task Classify_Audits_TheChange()
    {
        await StartSeededAsync();
        using var response = await App.SendAsync(HttpMethod.Patch, $"/api/v1/admin/recipes/{_soup.Id}", new { course = "starter", cuisine = "turkish" }, _token);

        var row = (await App.AuditAsync("recipes.classify")).ShouldHaveSingleItem();

        row.ActorId.ShouldBe(_admin.Id);
        row.TargetType.ShouldBe("Recipe");
        row.TargetId.ShouldBe(_soup.Id.ToString());
        row.DetailsJson.ShouldNotBeNull().ShouldContain("turkish");
    }

    [Fact]
    public async Task Classify_ShowsOnTheRecipePage_AtOnce()
    {
        await StartSeededAsync();
        async Task<string?> CuisineOf(string slug)
        {
            using var response = await App.GetAsync($"/api/v1/recipes/{slug}?lang=en");
            return (await TestApp.JsonAsync(response)).GetProperty("cuisine").GetString();
        }

        (await CuisineOf("bean-stew")).ShouldBe("bulgarian");
        using var patch = await App.SendAsync(HttpMethod.Patch, $"/api/v1/admin/recipes/{_stew.Id}", new { course = "main", cuisine = "greek" }, _token);
        patch.StatusCode.ShouldBe(HttpStatusCode.OK);

        (await CuisineOf("bean-stew")).ShouldBe("greek");
    }

    [Theory]
    [InlineData("""{"course":"main","cuisine":""}""", "cuisine")]
    [InlineData("""{"course":"main","cuisine":"Not A Code"}""", "cuisine")]
    [InlineData("""{"course":"main","cuisine":"Greek"}""", "cuisine")]
    [InlineData("""{"course":"brunch","cuisine":"greek"}""", "course")]
    public async Task Classify_ValidatesTheBody_With400(string json, string field)
    {
        await StartSeededAsync();
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/admin/recipes/{_soup.Id}")
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await App.Client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        if (field == "cuisine")
        {
            (await response.ShouldBeValidationProblemAsync()).ShouldContain(field);
        }
    }

    [Fact]
    public async Task Classify_AnUnknownRecipe_Is404_AndWritesNoAudit()
    {
        await StartSeededAsync();

        using var response = await App.SendAsync(HttpMethod.Patch, $"/api/v1/admin/recipes/{Guid.NewGuid()}", new { course = "main", cuisine = "greek" }, _token);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        (await App.AuditAsync("recipes.classify")).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- reload

    [Fact]
    public async Task Reload_RereadsTheCatalogue_AfterRowsChangedBehindTheApisBack()
    {
        await StartSeededAsync();
        using (var before = await App.GetAsync("/api/v1/recipes/bean-stew?lang=en"))
        {
            before.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        // An importer run changes the data directly: the in-memory index (the suggestions) knows nothing about it.
        await using (var db = Database.CreateDbContext())
        {
            await db.RecipeTranslations.Where(t => t.RecipeId == _stew.Id && t.Lang != Language.Bg)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TranslationStatus.Draft), TestContext.Current.CancellationToken);
        }

        using var reload = await App.PostAsync("/api/v1/admin/catalogue/reload", bearer: _token);

        reload.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(reload);
        json.GetProperty("recipes").GetInt32().ShouldBe(0, "no recipe is listed any more");
        json.GetProperty("products").GetInt32().ShouldBe(2);
        json.GetProperty("loadedAt").GetDateTimeOffset().ShouldBe(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Reload_Audits_TheCounts()
    {
        await StartSeededAsync();
        using var reload = await App.PostAsync("/api/v1/admin/catalogue/reload", bearer: _token);

        var row = (await App.AuditAsync("catalogue.reload")).ShouldHaveSingleItem();

        row.ActorId.ShouldBe(_admin.Id);
        row.TargetType.ShouldBe("Catalogue");
        using var details = JsonDocument.Parse(row.DetailsJson!);
        details.RootElement.GetProperty("recipes").GetInt32().ShouldBe(1);
        details.RootElement.GetProperty("products").GetInt32().ShouldBe(2);
    }

    // ---------------------------------------------------------------- go-live

    [Fact]
    public async Task GoLive_ReportsReviewedAgainstTotalPerLanguage()
    {
        await StartSeededAsync();

        using var response = await App.GetAsync("/api/v1/admin/go-live-status", _token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("totalRecipes").GetInt32().ShouldBe(2);
        json.GetProperty("launchGateMet").GetBoolean().ShouldBeFalse();
        var languages = json.GetProperty("languages").EnumerateArray().ToList();
        languages.Select(l => l.GetProperty("lang").GetString()).ShouldBe(["en", "fi"]);
        foreach (var language in languages)
        {
            language.GetProperty("reviewed").GetInt32().ShouldBe(1);
            language.GetProperty("total").GetInt32().ShouldBe(2);
            language.GetProperty("remaining").GetInt32().ShouldBe(1);
            language.GetProperty("percentReviewed").GetDouble().ShouldBe(50.0);
            language.GetProperty("approvalsPerWeek").GetArrayLength().ShouldBe(8);
        }
    }

    [Fact]
    public async Task GoLive_MovesWhenTranslationsAreApproved_AndWhenUndone()
    {
        await StartSeededAsync();
        async Task<JsonElement> StatusAsync()
        {
            using var response = await App.GetAsync("/api/v1/admin/go-live-status", _token);
            return await TestApp.JsonAsync(response);
        }

        using var approve = await App.PostAsync(
            "/api/v1/admin/translations/approve", new { scope = "all", langs = new[] { "en", "fi" }, expectedCount = 2 }, _token);
        approve.StatusCode.ShouldBe(HttpStatusCode.OK);
        var batchId = (await TestApp.JsonAsync(approve)).GetProperty("batchId").GetGuid();

        var done = await StatusAsync();
        done.GetProperty("launchGateMet").GetBoolean().ShouldBeTrue();
        var en = done.GetProperty("languages").EnumerateArray().First();
        en.GetProperty("reviewed").GetInt32().ShouldBe(2);
        en.GetProperty("percentReviewed").GetDouble().ShouldBe(100.0);
        en.GetProperty("approvalsPerWeek").EnumerateArray().Last().GetProperty("count").GetInt32().ShouldBe(1);
        done.GetProperty("estimatedFinishDate").GetString().ShouldBe(DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd"));

        using var undo = await App.PostAsync($"/api/v1/admin/approval-batches/{batchId}/undo", bearer: _token);
        undo.StatusCode.ShouldBe(HttpStatusCode.OK);
        var undone = await StatusAsync();
        undone.GetProperty("launchGateMet").GetBoolean().ShouldBeFalse();
        undone.GetProperty("languages").EnumerateArray().First().GetProperty("reviewed").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task GoLive_NeverMeetsTheGate_ForAnEmptyCatalogue()
    {
        await StartAsync();
        var token = (await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin))).AccessToken;

        using var response = await App.GetAsync("/api/v1/admin/go-live-status", token);

        var json = await TestApp.JsonAsync(response);
        json.GetProperty("totalRecipes").GetInt32().ShouldBe(0);
        json.GetProperty("launchGateMet").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task GoLive_ForTheDeployPipeline_IsNotCached()
    {
        await StartSeededAsync();

        using var response = await App.GetAsync(
            "/api/v1/admin/go-live-status", headers: new Dictionary<string, string> { ["X-Ops-Key"] = DbApiFactory.OpsKey });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store");
    }
}

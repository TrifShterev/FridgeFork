using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Admin;

/// <summary>Integration coverage for the admin recipe create/update lifecycle.</summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class AdminRecipeManagementTests(SqlServerFixture database) : DatabaseTest(database)
{
    private TestUser _admin = null!;
    private SeededRecipe _seed = null!;
    private string _token = null!;

    private async Task StartSeededAsync()
    {
        await StartAsync(async db => _seed = await CatalogueSeed.AddRecipeAsync(db, "admin-product"));
        _admin = await App.CreateUserAsync(Roles.Admin);
        _token = (await App.LoginAdminAsync(_admin)).AccessToken;
    }

    private object Request(string bgTitle, bool approve = false) => new
    {
        baseServings = 4,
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
            new { lang = "bg", title = bgTitle, description = "Описание.", approve = false },
            new { lang = "en", title = "Admin recipe", description = "Description.", approve },
            new { lang = "fi", title = "Ylläpitäjän resepti", description = "Kuvaus.", approve },
        },
        ingredients = new[]
        {
            new
            {
                productId = _seed.ProductId,
                quantity = new { unit = "gram", amount = 300m },
                isOptional = false,
                notes = (object?)null,
            },
        },
        steps = new[]
        {
            new
            {
                texts = new[]
                {
                    new { lang = "bg", text = "Нарежете." },
                    new { lang = "en", text = "Chop." },
                    new { lang = "fi", text = "Pilko." },
                },
            },
        },
    };

    [Fact]
    public async Task CreateRecipe_ReturnsLocationAndRecipeEtag_AndCanBeReadBack()
    {
        await StartSeededAsync();

        using var response = await App.PostAsync("/api/v1/admin/recipes", Request("Нова рецепта"), _token);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var body = await TestApp.JsonAsync(response);
        var id = body.GetProperty("id").GetGuid();
        var etag = body.GetProperty("etag").GetString()!;
        etag.ShouldNotBeNullOrWhiteSpace();
        response.Headers.Location?.ToString().ShouldBe($"/api/v1/admin/recipes/{id}");
        response.Headers.ETag?.Tag.ShouldBe(etag);
        body.GetProperty("origin").GetString().ShouldBe("catalogue");
        body.GetProperty("translations").GetArrayLength().ShouldBe(3);

        using var read = await App.GetAsync($"/api/v1/admin/recipes/{id}", _token);

        read.StatusCode.ShouldBe(HttpStatusCode.OK);
        var readBody = await TestApp.JsonAsync(read);
        readBody.GetProperty("id").GetGuid().ShouldBe(id);
        readBody.GetProperty("slug").GetString().ShouldNotBeNullOrWhiteSpace();
        readBody.GetProperty("ingredients").GetArrayLength().ShouldBe(1);
        readBody.GetProperty("steps").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task UpdateRecipe_UsesIfMatch_AndRejectsTheStaleVersion()
    {
        await StartSeededAsync();

        using var created = await App.PostAsync("/api/v1/admin/recipes", Request("Първа рецепта"), _token);
        var createdBody = await TestApp.JsonAsync(created);
        var id = createdBody.GetProperty("id").GetGuid();
        var originalEtag = createdBody.GetProperty("etag").GetString()!;

        using var updated = await App.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/recipes/{id}",
            Request("Обновена рецепта", approve: true),
            _token,
            headers: new Dictionary<string, string> { ["If-Match"] = originalEtag });

        updated.StatusCode.ShouldBe(HttpStatusCode.OK);
        var updatedBody = await TestApp.JsonAsync(updated);
        updatedBody.GetProperty("etag").GetString().ShouldNotBe(originalEtag);
        updatedBody.GetProperty("translations").EnumerateArray()
            .Where(t => t.GetProperty("lang").GetString() is "en" or "fi")
            .Select(t => t.GetProperty("status").GetString())
            .ShouldBe(["reviewed", "reviewed"]);

        using var stale = await App.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/recipes/{id}",
            Request("Стара версия"),
            _token,
            headers: new Dictionary<string, string> { ["If-Match"] = originalEtag });

        await stale.ShouldBeProblemAsync(HttpStatusCode.PreconditionFailed, "precondition-failed");
    }
}

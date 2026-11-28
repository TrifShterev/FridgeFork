using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Admin;

/// <summary>PUT /admin/recipes/{id}/translations/{lang}: If-Match concurrency, validation, approval and audit.</summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class TranslationEditTests(SqlServerFixture database) : DatabaseTest(database)
{
    private SeededRecipe _recipe = null!;
    private string _token = null!;
    private TestUser _admin = null!;

    private async Task StartSeededAsync()
    {
        await StartAsync(async db => _recipe = await CatalogueSeed.AddRecipeAsync(db, "tomato-soup"));
        _admin = await App.CreateUserAsync(Roles.Admin);
        _token = (await App.LoginAdminAsync(_admin)).AccessToken;
    }

    private string Url(string lang = "en") => $"/api/v1/admin/recipes/{_recipe.Id}/translations/{lang}";

    private async Task<JsonElement> GetRecipeAsync()
    {
        using var response = await App.GetAsync($"/api/v1/admin/recipes/{_recipe.Id}", _token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await TestApp.JsonAsync(response);
    }

    private async Task<string> EtagAsync(string lang = "en") =>
        (await GetRecipeAsync()).GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("lang").GetString() == lang).GetProperty("etag").GetString()!;

    private Task<HttpResponseMessage> PutAsync(object body, string? ifMatch, string lang = "en") =>
        App.SendAsync(HttpMethod.Put, Url(lang), body, _token, headers: ifMatch is null ? null : new Dictionary<string, string> { ["If-Match"] = ifMatch });

    // ---------------------------------------------------------------- the review page

    [Fact]
    public async Task TheRecipePage_ShowsTheSourceBesideEveryTranslation_WithEtags()
    {
        await StartSeededAsync();

        var recipe = await GetRecipeAsync();

        recipe.GetProperty("slug").GetString().ShouldBe("tomato-soup");
        recipe.GetProperty("classification").GetString().ShouldBe("suggested");
        var translations = recipe.GetProperty("translations").EnumerateArray().ToList();
        translations.Select(t => t.GetProperty("lang").GetString()).ShouldBe(["bg", "en", "fi"]);
        translations.Select(t => t.GetProperty("status").GetString()).ShouldBe(["source", "draft", "draft"]);
        translations.ShouldAllBe(t => t.GetProperty("etag").GetString()!.StartsWith('"') && t.GetProperty("etag").GetString()!.EndsWith('"'));
        translations.Select(t => t.GetProperty("etag").GetString()).Distinct().Count().ShouldBe(3);
        var ingredient = recipe.GetProperty("ingredients").EnumerateArray().Single();
        ingredient.GetProperty("productNames").EnumerateArray().Select(n => n.GetProperty("status").GetString()).ShouldBe(["source", "draft", "reviewed"]);
        recipe.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("order").GetInt32()).ShouldBe([1, 2]);
    }

    [Fact]
    public async Task TheRecipePage_OfAnUnknownRecipe_Is404()
    {
        await StartSeededAsync();

        using var response = await App.GetAsync($"/api/v1/admin/recipes/{Guid.NewGuid()}", _token);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    // ---------------------------------------------------------------- If-Match

    [Fact]
    public async Task Put_WithoutIfMatch_Is428PreconditionRequired_AndChangesNothing()
    {
        await StartSeededAsync();

        using var response = await PutAsync(new { title = "Tomato soup, edited", approve = false }, ifMatch: null);

        await response.ShouldBeProblemAsync(HttpStatusCode.PreconditionRequired, "precondition-required");
        (await GetRecipeAsync()).GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("lang").GetString() == "en")
            .GetProperty("title").GetString().ShouldBe("Recipe tomato-soup");
    }

    [Theory]
    [InlineData("*")]
    [InlineData("")]
    public async Task Put_WithAStarOrBlankIfMatch_Is428_YouMustNameTheVersionYouEdited(string ifMatch)
    {
        await StartSeededAsync();

        using var response = await PutAsync(new { title = "Edited", approve = false }, ifMatch);

        await response.ShouldBeProblemAsync(HttpStatusCode.PreconditionRequired, "precondition-required");
    }

    [Fact]
    public async Task Put_WithAStaleEtag_Is412_AndKeepsTheOtherAdminsEdit()
    {
        await StartSeededAsync();
        var original = await EtagAsync();
        using var firstAdmin = await PutAsync(new { title = "Edited by the first admin", approve = false }, original);
        firstAdmin.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var secondAdmin = await PutAsync(new { title = "Edited by the second admin", approve = false }, original);

        await secondAdmin.ShouldBeProblemAsync(HttpStatusCode.PreconditionFailed, "precondition-failed");
        (await GetRecipeAsync()).GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("lang").GetString() == "en")
            .GetProperty("title").GetString().ShouldBe("Edited by the first admin");
    }

    [Theory]
    [InlineData("not-an-etag")]
    [InlineData("\"!!!\"")]
    [InlineData("W/\"AAAAAAAAAAE\"")]
    public async Task Put_WithAnUnreadableEtag_Is412(string ifMatch)
    {
        await StartSeededAsync();

        using var response = await PutAsync(new { title = "Edited", approve = false }, ifMatch);

        await response.ShouldBeProblemAsync(HttpStatusCode.PreconditionFailed, "precondition-failed");
    }

    [Fact]
    public async Task Put_ReturnsTheNewEtag_InTheHeaderAndTheBody_AndTheOldOneIsStale()
    {
        await StartSeededAsync();
        var original = await EtagAsync();

        using var response = await PutAsync(new { title = "Edited", approve = false }, original);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var header = response.Header("ETag").ShouldNotBeNull();
        var recipe = await TestApp.JsonAsync(response);
        var inBody = recipe.GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("lang").GetString() == "en").GetProperty("etag").GetString();
        header.ShouldBe(inBody);
        header.ShouldNotBe(original);

        using var stale = await PutAsync(new { title = "Edited again", approve = false }, original);
        stale.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
        using var fresh = await PutAsync(new { title = "Edited again", approve = false }, header);
        fresh.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task EditingOneLanguage_DoesNotInvalidateTheOtherLanguagesEtag()
    {
        await StartSeededAsync();
        var fi = await EtagAsync("fi");
        using var enEdit = await PutAsync(new { title = "Edited", approve = false }, await EtagAsync("en"));
        enEdit.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var fiEdit = await PutAsync(new { title = "Muokattu", approve = false }, fi, "fi");

        fiEdit.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TwoParallelEditsWithTheSameEtag_OnlyOneWins()
    {
        await StartSeededAsync();
        var etag = await EtagAsync();

        var responses = await Task.WhenAll(
            PutAsync(new { title = "Edit A", approve = false }, etag),
            PutAsync(new { title = "Edit B", approve = false }, etag));

        try
        {
            responses.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
            responses.Count(r => r.StatusCode == HttpStatusCode.PreconditionFailed).ShouldBe(1);
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }
    }

    [Fact]
    public async Task Put_ForAnUnknownRecipe_Is404()
    {
        await StartSeededAsync();

        using var response = await App.SendAsync(
            HttpMethod.Put, $"/api/v1/admin/recipes/{Guid.NewGuid()}/translations/en", new { title = "x", approve = false }, _token,
            headers: new Dictionary<string, string> { ["If-Match"] = "\"AAAAAAAAAAE\"" });

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    // ---------------------------------------------------------------- the edit itself

    [Fact]
    public async Task Put_ReplacesTitleAndDescription_AndEditsTheListedStepsNotesAndProductNames()
    {
        await StartSeededAsync();

        using var response = await PutAsync(
            new
            {
                title = "Tomato soup",
                description = "A warm soup.",
                steps = new[] { new { order = 2, text = "Serve hot." } },
                ingredientNotes = new[] { new { ingredientId = _recipe.IngredientId, note = "ripe" } },
                productNames = new[] { new { productId = _recipe.ProductId, name = "Tomatoes" } },
                approve = false,
            },
            await EtagAsync());

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var recipe = await TestApp.JsonAsync(response);
        var en = recipe.GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("lang").GetString() == "en");
        en.GetProperty("title").GetString().ShouldBe("Tomato soup");
        en.GetProperty("description").GetString().ShouldBe("A warm soup.");
        en.GetProperty("status").GetString().ShouldBe("draft", "an edit alone does not approve");
        var steps = recipe.GetProperty("steps").EnumerateArray().ToList();
        string StepText(int order, string lang) => steps.Single(s => s.GetProperty("order").GetInt32() == order).GetProperty("texts").EnumerateArray()
            .Single(t => t.GetProperty("lang").GetString() == lang).GetProperty("text").GetString()!;
        StepText(1, "en").ShouldBe("Chop.", "unlisted steps stay as they were");
        StepText(2, "en").ShouldBe("Serve hot.");
        StepText(2, "fi").ShouldBe("Tarjoile.", "other languages are untouched");
        var ingredient = recipe.GetProperty("ingredients").EnumerateArray().Single();
        ingredient.GetProperty("notes").EnumerateArray().Single(n => n.GetProperty("lang").GetString() == "en").GetProperty("text").GetString().ShouldBe("ripe");
        ingredient.GetProperty("productNames").EnumerateArray().Single(n => n.GetProperty("lang").GetString() == "en").GetProperty("name").GetString().ShouldBe("Tomatoes");
    }

    [Fact]
    public async Task Put_ABlankIngredientNote_DeletesTheNote()
    {
        await StartSeededAsync();
        using var add = await PutAsync(
            new { title = "T", ingredientNotes = new[] { new { ingredientId = _recipe.IngredientId, note = "ripe" } }, approve = false }, await EtagAsync());
        add.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var remove = await PutAsync(
            new { title = "T", ingredientNotes = new[] { new { ingredientId = _recipe.IngredientId, note = "" } }, approve = false }, await EtagAsync());

        remove.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(remove)).GetProperty("ingredients")[0].GetProperty("notes").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Put_StoresMarkupAsPlainText_NeverInterpretedNeverRejected()
    {
        await StartSeededAsync();

        using var response = await PutAsync(new { title = "<script>alert(1)</script> & <b>soup</b>", approve = false }, await EtagAsync());

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var en = (await TestApp.JsonAsync(response)).GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("lang").GetString() == "en");
        en.GetProperty("title").GetString().ShouldBe("<script>alert(1)</script> & <b>soup</b>");
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/json");
    }

    [Fact]
    public async Task Put_UnknownStepOrder_Is400_ForTheRecipeNotAnyStepNumber()
    {
        await StartSeededAsync();

        using var response = await PutAsync(new { title = "T", steps = new[] { new { order = 99, text = "Ghost step" } }, approve = false }, await EtagAsync());

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("steps[0].order");
        (await GetRecipeAsync()).GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("lang").GetString() == "en")
            .GetProperty("title").GetString().ShouldBe("Recipe tomato-soup");
    }

    [Fact]
    public async Task Put_AnIngredientLineOrProductOfAnotherRecipe_Is400()
    {
        await StartSeededAsync();

        using var line = await PutAsync(
            new { title = "T", ingredientNotes = new[] { new { ingredientId = Guid.NewGuid(), note = "x" } }, approve = false }, await EtagAsync());
        using var product = await PutAsync(
            new { title = "T", productNames = new[] { new { productId = Guid.NewGuid(), name = "x" } }, approve = false }, await EtagAsync());

        (await line.ShouldBeValidationProblemAsync()).ShouldContain("ingredientNotes[0].ingredientId");
        (await product.ShouldBeValidationProblemAsync()).ShouldContain("productNames[0].productId");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Put_ATitleIsRequired(string title)
    {
        await StartSeededAsync();

        using var response = await PutAsync(new { title, approve = false }, await EtagAsync());

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("title");
    }

    [Fact]
    public async Task Put_RejectsControlCharactersInTheTitle()
    {
        await StartSeededAsync();

        using var response = await PutAsync(new { title = "bell\u0007", approve = false }, await EtagAsync());

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("title");
    }

    [Fact]
    public async Task Put_ABodyWithoutTitle_Is400()
    {
        await StartSeededAsync();

        using var response = await PutAsync(new { approve = false }, await EtagAsync());

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ---------------------------------------------------------------- approval and audit

    [Fact]
    public async Task Put_WithApprove_ReviewsTheTranslation_ItsDraftProductNames_AndConfirmsTheClassification()
    {
        await StartSeededAsync();

        using var response = await PutAsync(new { title = "Tomato soup", approve = true }, await EtagAsync());

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var recipe = await TestApp.JsonAsync(response);
        var en = recipe.GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("lang").GetString() == "en");
        en.GetProperty("status").GetString().ShouldBe("reviewed");
        en.GetProperty("reviewedBy").GetGuid().ShouldBe(_admin.Id);
        en.GetProperty("reviewedAt").GetDateTimeOffset().ShouldBe(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
        recipe.GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("lang").GetString() == "fi").GetProperty("status").GetString().ShouldBe("draft");
        recipe.GetProperty("classification").GetString().ShouldBe("confirmed");
        recipe.GetProperty("ingredients")[0].GetProperty("productNames").EnumerateArray()
            .Single(n => n.GetProperty("lang").GetString() == "en").GetProperty("status").GetString().ShouldBe("reviewed");
    }

    [Fact]
    public async Task Put_Audits_AnEdit_AndAnApproval_WithTheAdminAndTheRecipe()
    {
        await StartSeededAsync();
        using var edit = await PutAsync(new { title = "Edited", approve = false }, await EtagAsync());
        using var approve = await PutAsync(new { title = "Edited and approved", approve = true }, await EtagAsync());

        var edits = await App.AuditAsync("translations.edit");
        var approvals = await App.AuditAsync("translations.approve");

        var editRow = edits.ShouldHaveSingleItem();
        editRow.ActorId.ShouldBe(_admin.Id);
        editRow.TargetType.ShouldBe("Recipe");
        editRow.TargetId.ShouldBe(_recipe.Id.ToString());
        editRow.DetailsJson.ShouldNotBeNull().ShouldContain("en");
        approvals.ShouldHaveSingleItem().TargetId.ShouldBe(_recipe.Id.ToString());
    }

    [Fact]
    public async Task AFailedEdit_WritesNoAuditRow()
    {
        await StartSeededAsync();
        using var stale = await PutAsync(new { title = "Edited", approve = false }, "\"AAAAAAAAAAE\"");

        stale.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
        (await App.AuditAsync("translations.edit")).ShouldBeEmpty();
    }

    [Fact]
    public async Task AnEditedTranslation_IsStillHiddenFromGuests_UntilItIsApproved()
    {
        await StartSeededAsync();
        using var edit = await PutAsync(new { title = "Edited", approve = true }, await EtagAsync("en"));
        edit.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var guest = await App.GetAsync("/api/v1/recipes/tomato-soup?lang=en");

        // FI is still a draft, so a catalogue recipe stays unlisted for everybody.
        guest.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TheDatabaseRowVersion_ChangesOnEveryEdit()
    {
        await StartSeededAsync();
        byte[] Version()
        {
            using var db = Database.CreateDbContext();
            return db.RecipeTranslations.AsNoTracking().Single(t => t.RecipeId == _recipe.Id && t.Lang == Language.En).RowVersion;
        }

        var before = Version();
        using var edit = await PutAsync(new { title = "Edited", approve = false }, await EtagAsync());

        edit.StatusCode.ShouldBe(HttpStatusCode.OK);
        Version().ShouldNotBe(before);
    }
}

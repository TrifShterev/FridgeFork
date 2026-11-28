using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Admin;

/// <summary>Bulk approve and unapprove, the count confirmation, and undo of a batch.</summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class BulkApprovalTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string Approve = "/api/v1/admin/translations/approve";
    private const string Unapprove = "/api/v1/admin/translations/unapprove";

    private SeededRecipe _soup = null!;
    private SeededRecipe _stew = null!;
    private SeededRecipe _cake = null!;
    private SeededRecipe _reviewed = null!;
    private string _token = null!;
    private TestUser _admin = null!;

    /// <summary>Three recipes with EN and FI both Draft (soup, stew: Bulgarian; cake: Greek dessert) and one fully reviewed.</summary>
    private async Task StartSeededAsync()
    {
        await StartAsync(async db =>
        {
            _soup = await CatalogueSeed.AddRecipeAsync(db, "tomato-soup");
            _stew = await CatalogueSeed.AddRecipeAsync(db, "bean-stew");
            _cake = await CatalogueSeed.AddRecipeAsync(db, "honey-cake", cuisine: "greek", course: Course.Dessert);
            _reviewed = await CatalogueSeed.AddRecipeAsync(db, "ready-salad", TranslationStatus.Reviewed, TranslationStatus.Reviewed);
        });
        _admin = await App.CreateUserAsync(Roles.Admin);
        _token = (await App.LoginAdminAsync(_admin)).AccessToken;
    }

    private Task<HttpResponseMessage> SelectionAsync(string path, int expected, string[] langs, params SeededRecipe[] recipes) =>
        App.PostAsync(path, new { scope = "selection", langs, recipeIds = recipes.Select(r => r.Id), expectedCount = expected }, _token);

    private async Task<HttpStatusCode> GuestStatusAsync(string slug, string lang = "en")
    {
        using var response = await App.GetAsync($"/api/v1/recipes/{slug}?lang={lang}");
        return response.StatusCode;
    }

    private (TranslationStatus En, TranslationStatus Fi) Statuses(SeededRecipe recipe)
    {
        using var db = Database.CreateDbContext();
        var rows = db.RecipeTranslations.AsNoTracking().Where(t => t.RecipeId == recipe.Id).ToList();
        return (rows.Single(t => t.Lang == Language.En).Status, rows.Single(t => t.Lang == Language.Fi).Status);
    }

    // ---------------------------------------------------------------- approve

    [Fact]
    public async Task ApprovingASelection_ReviewsBothLanguages_AsOneBatch()
    {
        await StartSeededAsync();

        using var response = await SelectionAsync(Approve, 4, ["en", "fi"], _soup, _stew);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("count").GetInt32().ShouldBe(4);
        json.GetProperty("recipeCount").GetInt32().ShouldBe(2);
        json.GetProperty("catalogueUpdated").GetBoolean().ShouldBeTrue();
        var batchId = json.GetProperty("batchId").GetGuid();
        Statuses(_soup).ShouldBe((TranslationStatus.Reviewed, TranslationStatus.Reviewed));
        Statuses(_stew).ShouldBe((TranslationStatus.Reviewed, TranslationStatus.Reviewed));
        Statuses(_cake).ShouldBe((TranslationStatus.Draft, TranslationStatus.Draft));

        await using var db = Database.CreateDbContext();
        var batch = db.ApprovalBatches.AsNoTracking().Single();
        batch.Id.ShouldBe(batchId);
        batch.AdminId.ShouldBe(_admin.Id);
        batch.Count.ShouldBe(4);
        batch.UndoneAt.ShouldBeNull();
        db.RecipeTranslations.Where(t => t.ApprovalBatchId == batchId).Count().ShouldBe(4);
        db.RecipeTranslations.Where(t => t.ApprovalBatchId == batchId).ShouldAllBe(t => t.ReviewedBy == _admin.Id && t.ReviewedAt != null);
    }

    [Fact]
    public async Task ApprovingOneLanguage_LeavesTheOtherAsADraft()
    {
        await StartSeededAsync();

        using var response = await SelectionAsync(Approve, 2, ["fi"], _soup, _stew);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Statuses(_soup).ShouldBe((TranslationStatus.Draft, TranslationStatus.Reviewed));
    }

    [Fact]
    public async Task Approval_MakesTheRecipePublicAtOnce_WithoutAReload()
    {
        await StartSeededAsync();
        (await GuestStatusAsync("tomato-soup")).ShouldBe(HttpStatusCode.NotFound);
        (await GuestStatusAsync("tomato-soup", "fi")).ShouldBe(HttpStatusCode.NotFound);

        using var response = await SelectionAsync(Approve, 2, ["en", "fi"], _soup);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GuestStatusAsync("tomato-soup", "en")).ShouldBe(HttpStatusCode.OK);
        (await GuestStatusAsync("tomato-soup", "fi")).ShouldBe(HttpStatusCode.OK);
        (await GuestStatusAsync("tomato-soup", "bg")).ShouldBe(HttpStatusCode.OK);
        (await GuestStatusAsync("bean-stew")).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ApprovingOnlyEnglish_KeepsACatalogueRecipeHidden_BecauseItNeedsBothLanguages()
    {
        await StartSeededAsync();

        using var response = await SelectionAsync(Approve, 1, ["en"], _soup);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await GuestStatusAsync("tomato-soup", "en")).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ApprovedRecipes_AppearInSuggestions_WithoutAReload()
    {
        await StartSeededAsync();
        // Three products open the suggestion gate; each recipe uses exactly one of them.
        var fridge = new { items = new[] { _soup.ProductId, _stew.ProductId, _reviewed.ProductId }.Select(id => new { productId = id }) };

        using var before = await App.PostAsync("/api/v1/suggestions", fridge);
        string[] Slugs(JsonElement json) => [.. json.GetProperty("recipes").EnumerateArray().Select(r => r.GetProperty("slug").GetString()!).Order()];
        Slugs(await TestApp.JsonAsync(before)).ShouldBe(["ready-salad"], "only the reviewed recipe is public");

        using var approve = await SelectionAsync(Approve, 4, ["en", "fi"], _soup, _stew);
        approve.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var after = await App.PostAsync("/api/v1/suggestions", fridge);

        Slugs(await TestApp.JsonAsync(after)).ShouldBe(["bean-stew", "ready-salad", "tomato-soup"]);
    }

    [Fact]
    public async Task Approval_ApprovesTheDraftProductNames_OfTheApprovedRecipes_OnlyInTheApprovedLanguage()
    {
        await StartSeededAsync();

        using var response = await SelectionAsync(Approve, 2, ["en", "fi"], _soup);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        await using var db = Database.CreateDbContext();
        ProductStatus(db, _soup, Language.En).ShouldBe(TranslationStatus.Reviewed);
        ProductStatus(db, _stew, Language.En).ShouldBe(TranslationStatus.Draft);
    }

    [Fact]
    public async Task ApprovingOnlyFinnish_DoesNotApproveTheEnglishProductName()
    {
        await StartSeededAsync();

        using var response = await SelectionAsync(Approve, 1, ["fi"], _soup);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        await using var db = Database.CreateDbContext();
        ProductStatus(db, _soup, Language.En).ShouldBe(TranslationStatus.Draft);
    }

    [Fact]
    public async Task ApprovingBulgarianAndFinnish_OfAnEnglishSourceRecipe_ListsItForGuests()
    {
        SeededRecipe lemon = null!;
        await StartAsync(async db =>
        {
            lemon = await CatalogueSeed.AddEnglishSourceRecipeAsync(db, "lemon-pasta");
        });
        _admin = await App.CreateUserAsync(Roles.Admin);
        _token = (await App.LoginAdminAsync(_admin)).AccessToken;
        (await GuestStatusAsync("lemon-pasta", "en")).ShouldBe(HttpStatusCode.NotFound, "the Bulgarian and Finnish drafts keep it hidden");

        using var preview = await App.PostAsync(
            "/api/v1/admin/translations/preview", new { action = "approve", scope = "selection", langs = new[] { "bg", "fi" }, recipeIds = new[] { lemon.Id } }, _token);
        var count = (await TestApp.JsonAsync(preview)).GetProperty("count").GetInt32();

        using var response = await SelectionAsync(Approve, count, ["bg", "fi"], lemon);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        count.ShouldBe(2, "the Bulgarian and the Finnish recipe drafts");
        (await GuestStatusAsync("lemon-pasta", "en")).ShouldBe(HttpStatusCode.OK);
        (await GuestStatusAsync("lemon-pasta", "bg")).ShouldBe(HttpStatusCode.OK);
        (await GuestStatusAsync("lemon-pasta", "fi")).ShouldBe(HttpStatusCode.OK);
        await using var db = Database.CreateDbContext();
        var rows = db.RecipeTranslations.AsNoTracking().Where(t => t.RecipeId == lemon.Id).ToList();
        rows.Single(t => t.Lang == Language.En).Status.ShouldBe(TranslationStatus.Source, "the English source is never changed by approval");
        rows.Single(t => t.Lang == Language.Bg).Status.ShouldBe(TranslationStatus.Reviewed);
        rows.Single(t => t.Lang == Language.Fi).Status.ShouldBe(TranslationStatus.Reviewed);
    }

    private static TranslationStatus ProductStatus(FridgeFork.Infrastructure.Persistence.FridgeForkDbContext db, SeededRecipe recipe, Language lang) =>
        db.ProductTranslations.AsNoTracking().Single(p => p.ProductId == recipe.ProductId && p.Lang == lang).Status;

    [Fact]
    public async Task Approval_ConfirmsTheCourseAndCuisine()
    {
        await StartSeededAsync();

        using var response = await SelectionAsync(Approve, 2, ["en", "fi"], _soup);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        await using var db = Database.CreateDbContext();
        db.Recipes.AsNoTracking().Single(r => r.Id == _soup.Id).ClassificationStatus.ShouldBe(ClassificationStatus.Confirmed);
        db.Recipes.AsNoTracking().Single(r => r.Id == _stew.Id).ClassificationStatus.ShouldBe(ClassificationStatus.Suggested);
    }

    [Fact]
    public async Task ApprovingFilterMatches_UsesTheFilter_AndTheScopeAllTakesEverything()
    {
        await StartSeededAsync();
        using var greek = await App.PostAsync(Approve, new { scope = "filter", langs = new[] { "en", "fi" }, filter = new { cuisine = "greek" }, expectedCount = 2 }, _token);
        greek.StatusCode.ShouldBe(HttpStatusCode.OK);
        Statuses(_cake).ShouldBe((TranslationStatus.Reviewed, TranslationStatus.Reviewed));
        Statuses(_soup).ShouldBe((TranslationStatus.Draft, TranslationStatus.Draft));

        using var all = await App.PostAsync(Approve, new { scope = "all", langs = new[] { "en", "fi" }, expectedCount = 4 }, _token);

        all.StatusCode.ShouldBe(HttpStatusCode.OK);
        Statuses(_soup).ShouldBe((TranslationStatus.Reviewed, TranslationStatus.Reviewed));
        Statuses(_stew).ShouldBe((TranslationStatus.Reviewed, TranslationStatus.Reviewed));
        await using var db = Database.CreateDbContext();
        var batch = db.ApprovalBatches.AsNoTracking().OrderBy(b => b.CreatedAt).ToList();
        batch.Select(b => b.Scope).ShouldBe([FridgeFork.Domain.Moderation.ApprovalScope.Filter, FridgeFork.Domain.Moderation.ApprovalScope.All]);
        batch[0].FilterJson.ShouldNotBeNull().ShouldContain("greek");
    }

    [Fact]
    public async Task ApprovingNothing_WithExpectedCountZero_IsAnEmptyOutcome_NotABatch()
    {
        await StartSeededAsync();
        using var first = await App.PostAsync(Approve, new { scope = "all", langs = new[] { "en", "fi" }, expectedCount = 6 }, _token);
        first.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var second = await App.PostAsync(Approve, new { scope = "all", langs = new[] { "en", "fi" }, expectedCount = 0 }, _token);

        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(second);
        json.GetProperty("count").GetInt32().ShouldBe(0);
        json.GetProperty("batchId").ValueKind.ShouldBe(JsonValueKind.Null);
        await using var db = Database.CreateDbContext();
        db.ApprovalBatches.Count().ShouldBe(1);
    }

    [Fact]
    public async Task Approval_Audits_TheBatch_WithTheAdmin()
    {
        await StartSeededAsync();
        using var response = await SelectionAsync(Approve, 4, ["en", "fi"], _soup, _stew);
        var batchId = (await TestApp.JsonAsync(response)).GetProperty("batchId").GetGuid();

        var row = (await App.AuditAsync("translations.approve")).ShouldHaveSingleItem();

        row.ActorId.ShouldBe(_admin.Id);
        row.TargetType.ShouldBe("ApprovalBatch");
        row.TargetId.ShouldBe(batchId.ToString());
        row.DetailsJson.ShouldNotBeNull().ShouldContain("\"count\":4");
    }

    // ---------------------------------------------------------------- the count confirmation

    [Fact]
    public async Task AnExpectedCountMismatch_Is409_WithBothCounts_AndChangesNothing()
    {
        await StartSeededAsync();

        using var response = await SelectionAsync(Approve, 3, ["en", "fi"], _soup, _stew);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "count-mismatch");
        problem.GetProperty("expectedCount").GetInt32().ShouldBe(3);
        problem.GetProperty("actualCount").GetInt32().ShouldBe(4);
        Statuses(_soup).ShouldBe((TranslationStatus.Draft, TranslationStatus.Draft));
        Statuses(_stew).ShouldBe((TranslationStatus.Draft, TranslationStatus.Draft));
        await using var db = Database.CreateDbContext();
        db.ApprovalBatches.Count().ShouldBe(0);
        (await App.AuditAsync("translations.approve")).ShouldBeEmpty();
        (await GuestStatusAsync("tomato-soup")).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TheCountGoesStale_WhenAnotherAdminApprovedInTheMeantime()
    {
        await StartSeededAsync();
        using var other = await SelectionAsync(Approve, 2, ["en", "fi"], _soup);
        other.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var response = await SelectionAsync(Approve, 4, ["en", "fi"], _soup, _stew);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "count-mismatch");
        problem.GetProperty("actualCount").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task Preview_GivesTheCountToConfirm_ThatTheApprovalThenAccepts()
    {
        await StartSeededAsync();
        using var preview = await App.PostAsync(
            "/api/v1/admin/translations/preview", new { action = "approve", scope = "filter", langs = new[] { "en", "fi" }, filter = new { course = "dessert" } }, _token);
        var count = (await TestApp.JsonAsync(preview)).GetProperty("count").GetInt32();

        using var response = await App.PostAsync(Approve, new { scope = "filter", langs = new[] { "en", "fi" }, filter = new { course = "dessert" }, expectedCount = count }, _token);

        count.ShouldBe(2);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---------------------------------------------------------------- request validation

    [Fact]
    public async Task ASelectionOfMoreThan500Recipes_Is400()
    {
        await StartSeededAsync();
        var ids = Enumerable.Range(0, 501).Select(_ => Guid.NewGuid());

        using var response = await App.PostAsync(Approve, new { scope = "selection", langs = new[] { "en" }, recipeIds = ids, expectedCount = 0 }, _token);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("recipeIds");
    }

    [Theory]
    [InlineData("""{"scope":"selection","langs":["en"],"expectedCount":0}""", "recipeIds")]
    [InlineData("""{"scope":"filter","langs":["en"],"expectedCount":0}""", "filter")]
    [InlineData("""{"scope":"all","langs":[],"expectedCount":0}""", "langs")]
    [InlineData("""{"scope":"all","langs":["en"],"expectedCount":-1}""", "expectedCount")]
    [InlineData("""{"scope":"all","langs":["en"],"recipeIds":["11111111-2222-3333-4444-555555555555"],"expectedCount":0}""", "recipeIds")]
    public async Task AnInvalidApprovalRequest_Is400_NamingTheField(string json, string field)
    {
        await StartSeededAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, Approve) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await App.Client.SendAsync(request, TestContext.Current.CancellationToken);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain(field);
    }

    [Fact]
    public async Task AnUnknownScopeOrLanguage_InTheBody_Is400_NotAServerError()
    {
        await StartSeededAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, Approve)
        {
            Content = new StringContent("""{"scope":"everything","langs":["klingon"],"expectedCount":0}""", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _token);

        using var response = await App.Client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
    }

    // ---------------------------------------------------------------- undo

    [Fact]
    public async Task UndoingABatch_PutsItsTranslationsBackToDraft_AndHidesTheRecipesAgain()
    {
        await StartSeededAsync();
        using var approve = await SelectionAsync(Approve, 4, ["en", "fi"], _soup, _stew);
        var batchId = (await TestApp.JsonAsync(approve)).GetProperty("batchId").GetGuid();
        (await GuestStatusAsync("tomato-soup")).ShouldBe(HttpStatusCode.OK);

        using var undo = await App.PostAsync($"/api/v1/admin/approval-batches/{batchId}/undo", bearer: _token);

        undo.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(undo);
        json.GetProperty("count").GetInt32().ShouldBe(4);
        json.GetProperty("recipeCount").GetInt32().ShouldBe(2);
        json.GetProperty("catalogueUpdated").GetBoolean().ShouldBeTrue();
        Statuses(_soup).ShouldBe((TranslationStatus.Draft, TranslationStatus.Draft));
        (await GuestStatusAsync("tomato-soup")).ShouldBe(HttpStatusCode.NotFound);
        (await GuestStatusAsync("ready-salad")).ShouldBe(HttpStatusCode.OK, "recipes outside the batch are untouched");
        await using var db = Database.CreateDbContext();
        var batch = db.ApprovalBatches.AsNoTracking().Single();
        batch.UndoneAt.ShouldNotBeNull();
        batch.UndoneBy.ShouldBe(_admin.Id);
        db.RecipeTranslations.Where(t => t.ApprovalBatchId == batchId).Count().ShouldBe(0);
        db.RecipeTranslations.Where(t => t.ReviewedBy == _admin.Id).Count().ShouldBe(0);
    }

    [Fact]
    public async Task UndoingABatchTwice_Is409_BatchAlreadyUndone()
    {
        await StartSeededAsync();
        using var approve = await SelectionAsync(Approve, 2, ["en", "fi"], _soup);
        var batchId = (await TestApp.JsonAsync(approve)).GetProperty("batchId").GetGuid();
        using var first = await App.PostAsync($"/api/v1/admin/approval-batches/{batchId}/undo", bearer: _token);
        first.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var second = await App.PostAsync($"/api/v1/admin/approval-batches/{batchId}/undo", bearer: _token);

        var problem = await second.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("batch-already-undone");
        (await App.AuditAsync("translations.undo-batch")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task UndoingAnUnknownBatch_Is404()
    {
        await StartSeededAsync();

        using var response = await App.PostAsync($"/api/v1/admin/approval-batches/{Guid.NewGuid()}/undo", bearer: _token);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task UndoOnlyRevertsTheTranslationsStillInTheBatch()
    {
        await StartSeededAsync();
        using var approve = await SelectionAsync(Approve, 4, ["en", "fi"], _soup, _stew);
        var batchId = (await TestApp.JsonAsync(approve)).GetProperty("batchId").GetGuid();
        // The stew is unapproved by hand afterwards and re-approved one by one: it no longer belongs to the batch.
        using var unapprove = await SelectionAsync(Unapprove, 2, ["en", "fi"], _stew);
        unapprove.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var reapprove = await SelectionAsync(Approve, 2, ["en", "fi"], _stew);
        reapprove.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var undo = await App.PostAsync($"/api/v1/admin/approval-batches/{batchId}/undo", bearer: _token);

        undo.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(undo)).GetProperty("count").GetInt32().ShouldBe(2, "the stew moved to a newer batch");
        Statuses(_soup).ShouldBe((TranslationStatus.Draft, TranslationStatus.Draft));
        Statuses(_stew).ShouldBe((TranslationStatus.Reviewed, TranslationStatus.Reviewed));
    }

    [Fact]
    public async Task UndoAudits_TheBatch()
    {
        await StartSeededAsync();
        using var approve = await SelectionAsync(Approve, 2, ["en", "fi"], _soup);
        var batchId = (await TestApp.JsonAsync(approve)).GetProperty("batchId").GetGuid();
        using var undo = await App.PostAsync($"/api/v1/admin/approval-batches/{batchId}/undo", bearer: _token);

        var row = (await App.AuditAsync("translations.undo-batch")).ShouldHaveSingleItem();

        row.ActorId.ShouldBe(_admin.Id);
        row.TargetType.ShouldBe("ApprovalBatch");
        row.TargetId.ShouldBe(batchId.ToString());
    }

    [Fact]
    public async Task Undo_WithABadBatchId_Is404_NotAServerError()
    {
        await StartSeededAsync();

        using var response = await App.PostAsync("/api/v1/admin/approval-batches/not-a-guid/undo", bearer: _token);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---------------------------------------------------------------- unapprove

    [Fact]
    public async Task Unapproving_PutsReviewedTranslationsBackToDraft_AndHidesTheRecipeAtOnce()
    {
        await StartSeededAsync();
        (await GuestStatusAsync("ready-salad")).ShouldBe(HttpStatusCode.OK);

        using var response = await SelectionAsync(Unapprove, 2, ["en", "fi"], _reviewed);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("count").GetInt32().ShouldBe(2);
        json.GetProperty("batchId").ValueKind.ShouldBe(JsonValueKind.Null);
        Statuses(_reviewed).ShouldBe((TranslationStatus.Draft, TranslationStatus.Draft));
        (await GuestStatusAsync("ready-salad")).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Unapproving_Audits_TheRecipe_WhenItIsASingleOne()
    {
        await StartSeededAsync();
        using var response = await SelectionAsync(Unapprove, 2, ["en", "fi"], _reviewed);

        var row = (await App.AuditAsync("translations.unapprove")).ShouldHaveSingleItem();

        row.ActorId.ShouldBe(_admin.Id);
        row.TargetType.ShouldBe("Recipe");
        row.TargetId.ShouldBe(_reviewed.Id.ToString());
    }

    [Fact]
    public async Task Unapproving_WithAWrongExpectedCount_Is409_AndChangesNothing()
    {
        await StartSeededAsync();

        using var response = await SelectionAsync(Unapprove, 1, ["en", "fi"], _reviewed);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "count-mismatch");
        problem.GetProperty("expectedCount").GetInt32().ShouldBe(1);
        problem.GetProperty("actualCount").GetInt32().ShouldBe(2);
        Statuses(_reviewed).ShouldBe((TranslationStatus.Reviewed, TranslationStatus.Reviewed));
        (await App.AuditAsync("translations.unapprove")).ShouldBeEmpty();
    }

    [Fact]
    public async Task UnapprovingASelectionOfMoreThan90Recipes_Is400()
    {
        await StartSeededAsync();
        var ids = Enumerable.Range(0, 91).Select(_ => Guid.NewGuid());

        using var response = await App.PostAsync(Unapprove, new { scope = "selection", langs = new[] { "en" }, recipeIds = ids, expectedCount = 0 }, _token);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("recipeIds");
    }
}

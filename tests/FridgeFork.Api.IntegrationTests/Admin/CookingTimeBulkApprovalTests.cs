using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Admin;

/// <summary>
/// Bulk approve, unapprove, preview and undo with <c>scope: filter</c> plus a cooking-time range
/// (<c>TranslationApprovalStore</c>), against a real SQL Server.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class CookingTimeBulkApprovalTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string Approve = "/api/v1/admin/translations/approve";
    private const string Unapprove = "/api/v1/admin/translations/unapprove";
    private const string Preview = "/api/v1/admin/translations/preview";

    private SeededRecipe _quick = null!;     // 10 min, draft x2
    private SeededRecipe _fifteen = null!;   // 15 min, draft x2
    private SeededRecipe _slow = null!;      // 30 min, draft x2, dessert
    private SeededRecipe _unknown = null!;   // 0 min, draft x2
    private SeededRecipe _reviewed = null!;  // 20 min, already reviewed x2
    private string _token = null!;
    private TestUser _admin = null!;

    private async Task StartSeededAsync()
    {
        await StartAsync(async db =>
        {
            _quick = await CatalogueSeed.AddRecipeAsync(db, "quick-soup", minutes: 10);
            _fifteen = await CatalogueSeed.AddRecipeAsync(db, "fifteen-stew", minutes: 15);
            _slow = await CatalogueSeed.AddRecipeAsync(db, "slow-cake", cuisine: "greek", course: Course.Dessert, minutes: 30);
            _unknown = await CatalogueSeed.AddRecipeAsync(db, "unknown-time", minutes: 0);
            _reviewed = await CatalogueSeed.AddRecipeAsync(db, "ready-salad", TranslationStatus.Reviewed, TranslationStatus.Reviewed, minutes: 20);
        });
        _admin = await App.CreateUserAsync(Roles.Admin);
        _token = (await App.LoginAdminAsync(_admin)).AccessToken;
    }

    private static string[] BothLangs => ["en", "fi"];

    private Task<HttpResponseMessage> FilterAsync(string path, int expected, object filter, string[]? langs = null) =>
        App.PostAsync(path, new { scope = "filter", langs = langs ?? BothLangs, filter, expectedCount = expected }, _token);

    private async Task<int> PreviewAsync(string action, object filter, string[]? langs = null)
    {
        using var response = await App.PostAsync(Preview, new { action, scope = "filter", langs = langs ?? BothLangs, filter }, _token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await TestApp.JsonAsync(response)).GetProperty("count").GetInt32();
    }

    private (TranslationStatus En, TranslationStatus Fi) Statuses(SeededRecipe recipe)
    {
        using var db = Database.CreateDbContext();
        var rows = db.RecipeTranslations.AsNoTracking().Where(t => t.RecipeId == recipe.Id).ToList();
        return (rows.Single(t => t.Lang == Language.En).Status, rows.Single(t => t.Lang == Language.Fi).Status);
    }

    private static readonly (TranslationStatus, TranslationStatus) Draft = (TranslationStatus.Draft, TranslationStatus.Draft);
    private static readonly (TranslationStatus, TranslationStatus) Reviewed = (TranslationStatus.Reviewed, TranslationStatus.Reviewed);

    // ---------------------------------------------------------------- preview

    [Fact]
    public async Task Preview_CountsOnlyInRangeDraftRows()
    {
        await StartSeededAsync();

        (await PreviewAsync("approve", new { maxMinutes = 15 })).ShouldBe(4, "quick + fifteen, EN and FI; the 0-minute recipe is out");
        (await PreviewAsync("approve", new { minMinutes = 15 })).ShouldBe(4, "fifteen + slow");
        (await PreviewAsync("approve", new { minMinutes = 10, maxMinutes = 15 })).ShouldBe(4);
        (await PreviewAsync("approve", new { minMinutes = 15, maxMinutes = 15 })).ShouldBe(2);
        (await PreviewAsync("approve", new { maxMinutes = 15 }, ["en"])).ShouldBe(2);
        (await PreviewAsync("approve", new { maxMinutes = 5 })).ShouldBe(0);
        (await PreviewAsync("approve", new { course = "dessert", maxMinutes = 15 })).ShouldBe(0, "course and time both apply");
        (await PreviewAsync("approve", new { course = "dessert", minMinutes = 15 })).ShouldBe(2);
        (await PreviewAsync("approve", new { cuisine = "bulgarian" })).ShouldBe(6, "no time bound: the 0-minute recipe counts");
        (await PreviewAsync("unapprove", new { minMinutes = 20, maxMinutes = 20 })).ShouldBe(2, "the reviewed salad");
        (await PreviewAsync("unapprove", new { maxMinutes = 15 })).ShouldBe(0);
    }

    // ---------------------------------------------------------------- approve

    [Fact]
    public async Task ApprovingWithARange_ChangesOnlyInRangeDraftRows_AndRecordsTheBoundsInTheBatch()
    {
        await StartSeededAsync();

        using var response = await FilterAsync(Approve, 4, new { maxMinutes = 15 });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("count").GetInt32().ShouldBe(4);
        json.GetProperty("recipeCount").GetInt32().ShouldBe(2);
        var batchId = json.GetProperty("batchId").GetGuid();
        Statuses(_quick).ShouldBe(Reviewed);
        Statuses(_fifteen).ShouldBe(Reviewed);
        Statuses(_slow).ShouldBe(Draft);
        Statuses(_unknown).ShouldBe(Draft);
        Statuses(_reviewed).ShouldBe(Reviewed);

        await using var db = Database.CreateDbContext();
        var batch = db.ApprovalBatches.AsNoTracking().Single();
        batch.Id.ShouldBe(batchId);
        batch.Scope.ShouldBe(ApprovalScope.Filter);
        batch.Count.ShouldBe(4);
        var filter = JsonDocument.Parse(batch.FilterJson.ShouldNotBeNull()).RootElement;
        var props = filter.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.OrdinalIgnoreCase);
        props["maxMinutes"].GetInt32().ShouldBe(15);
        (!props.TryGetValue("minMinutes", out var min) || min.ValueKind == JsonValueKind.Null).ShouldBeTrue("an unset bound is absent or null");
        db.RecipeTranslations.Where(t => t.ApprovalBatchId == batchId).Count().ShouldBe(4);
    }

    [Fact]
    public async Task ApprovingWithBothBounds_RecordsBoth()
    {
        await StartSeededAsync();

        using var response = await FilterAsync(Approve, 2, new { minMinutes = 15, maxMinutes = 15 });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Statuses(_fifteen).ShouldBe(Reviewed);
        Statuses(_quick).ShouldBe(Draft);
        await using var db = Database.CreateDbContext();
        var props = JsonDocument.Parse(db.ApprovalBatches.AsNoTracking().Single().FilterJson!).RootElement
            .EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.OrdinalIgnoreCase);
        props["minMinutes"].GetInt32().ShouldBe(15);
        props["maxMinutes"].GetInt32().ShouldBe(15);
    }

    [Fact]
    public async Task ApprovingWithAMinimumOnly_LeavesTheShortRecipesAlone()
    {
        await StartSeededAsync();

        using var response = await FilterAsync(Approve, 4, new { minMinutes = 15 });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Statuses(_fifteen).ShouldBe(Reviewed);
        Statuses(_slow).ShouldBe(Reviewed);
        Statuses(_quick).ShouldBe(Draft);
        Statuses(_unknown).ShouldBe(Draft);
    }

    [Fact]
    public async Task ACountMismatch_WithARange_Is409_AndChangesNothing()
    {
        await StartSeededAsync();

        // 8 draft rows exist in all; the range leaves 4 of them.
        using var response = await FilterAsync(Approve, 8, new { maxMinutes = 15 });

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "count-mismatch");
        problem.GetProperty("expectedCount").GetInt32().ShouldBe(8);
        problem.GetProperty("actualCount").GetInt32().ShouldBe(4);
        Statuses(_quick).ShouldBe(Draft);
        Statuses(_fifteen).ShouldBe(Draft);
        await using var db = Database.CreateDbContext();
        db.ApprovalBatches.Count().ShouldBe(0);
        (await App.AuditAsync("translations.approve")).ShouldBeEmpty();
    }

    [Fact]
    public async Task APreviewCount_IsAcceptedByTheApproval_WithTheSameRange()
    {
        await StartSeededAsync();
        var filter = new { minMinutes = 10, maxMinutes = 20 };
        var count = await PreviewAsync("approve", filter);

        using var response = await FilterAsync(Approve, count, filter);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(response)).GetProperty("count").GetInt32().ShouldBe(count);
    }

    [Fact]
    public async Task ARangeThatMatchesNothing_WithExpectedCountZero_IsAnEmptyOutcome()
    {
        await StartSeededAsync();

        using var response = await FilterAsync(Approve, 0, new { maxMinutes = 5 });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("count").GetInt32().ShouldBe(0);
        json.GetProperty("batchId").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    // ---------------------------------------------------------------- unapprove

    [Fact]
    public async Task UnapprovingWithARange_ChangesOnlyInRangeReviewedRows()
    {
        await StartSeededAsync();
        using var all = await App.PostAsync(Approve, new { scope = "all", langs = BothLangs, expectedCount = 8 }, _token);
        all.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var response = await FilterAsync(Unapprove, 4, new { minMinutes = 10, maxMinutes = 15 });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(response)).GetProperty("count").GetInt32().ShouldBe(4);
        Statuses(_quick).ShouldBe(Draft);
        Statuses(_fifteen).ShouldBe(Draft);
        Statuses(_slow).ShouldBe(Reviewed);
        Statuses(_unknown).ShouldBe(Reviewed, "an unknown time never matches a range");
        Statuses(_reviewed).ShouldBe(Reviewed);
    }

    [Fact]
    public async Task UnapproveCountMismatch_WithARange_Is409()
    {
        await StartSeededAsync();
        using var all = await App.PostAsync(Approve, new { scope = "all", langs = BothLangs, expectedCount = 8 }, _token);
        all.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var response = await FilterAsync(Unapprove, 8, new { maxMinutes = 15 });

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "count-mismatch");
        problem.GetProperty("actualCount").GetInt32().ShouldBe(4);
        Statuses(_quick).ShouldBe(Reviewed);
    }

    // ---------------------------------------------------------------- undo

    [Fact]
    public async Task UndoingARangeBatch_RevertsExactlyThatBatch()
    {
        await StartSeededAsync();
        using var slow = await App.PostAsync(Approve, new { scope = "selection", langs = BothLangs, recipeIds = new[] { _slow.Id }, expectedCount = 2 }, _token);
        slow.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var ranged = await FilterAsync(Approve, 4, new { maxMinutes = 15 });
        ranged.StatusCode.ShouldBe(HttpStatusCode.OK);
        var batchId = (await TestApp.JsonAsync(ranged)).GetProperty("batchId").GetGuid();

        using var undo = await App.PostAsync($"/api/v1/admin/approval-batches/{batchId}/undo", bearer: _token);

        undo.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(undo)).GetProperty("count").GetInt32().ShouldBe(4);
        Statuses(_quick).ShouldBe(Draft);
        Statuses(_fifteen).ShouldBe(Draft);
        Statuses(_slow).ShouldBe(Reviewed, "approved in a different batch");
        Statuses(_reviewed).ShouldBe(Reviewed);
        await using var db = Database.CreateDbContext();
        db.ApprovalBatches.AsNoTracking().Count(b => b.UndoneAt != null).ShouldBe(1);
        db.RecipeTranslations.AsNoTracking().Count(t => t.ApprovalBatchId == batchId).ShouldBe(0);
    }

    // ---------------------------------------------------------------- invalid

    [Theory]
    [InlineData(0, null, "filter.minMinutes")]
    [InlineData(null, 1441, "filter.maxMinutes")]
    [InlineData(30, 15, "filter.maxMinutes")]
    public async Task BadBounds_AreRejected_OnPreviewApproveAndUnapprove(int? min, int? max, string key)
    {
        await StartSeededAsync();
        var filter = new { minMinutes = min, maxMinutes = max };

        using var preview = await App.PostAsync(Preview, new { action = "approve", scope = "filter", langs = BothLangs, filter }, _token);
        using var approve = await FilterAsync(Approve, 0, filter);
        using var unapprove = await FilterAsync(Unapprove, 0, filter);

        (await preview.ShouldBeValidationProblemAsync()).ShouldBe([key]);
        (await approve.ShouldBeValidationProblemAsync()).ShouldBe([key]);
        (await unapprove.ShouldBeValidationProblemAsync()).ShouldBe([key]);
        await using var db = Database.CreateDbContext();
        db.ApprovalBatches.Count().ShouldBe(0);
    }
}

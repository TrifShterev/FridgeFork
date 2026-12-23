using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Nutrition;

/// <summary>
/// The recipe nutrition review against SQL Server (docs/nutrition-recipe-review-plan.md): the acceptance through
/// <see cref="RecipeNutritionStore.UpsertAsync"/>, and <see cref="RecipeNutritionReviewStore"/>'s accept/undo, list, export
/// and import.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class RecipeNutritionReviewStoreTests(SqlServerFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // 7 decimals, so a rounded value does not match.
    private static readonly DateTime T0 = new DateTime(2026, 12, 20, 8, 0, 0, DateTimeKind.Utc).AddTicks(1234567);

    private static readonly Guid Admin = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid OtherAdmin = Guid.Parse("10000000-0000-0000-0000-000000000002");

    private const RecipeReviewRules Dominant = RecipeReviewRules.DominantLine;

    public async ValueTask InitializeAsync() => await database.ResetAsync(Token);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ---------------------------------------------------------------- seeding

    private async Task<Guid> RecipeAsync(
        string slug,
        string? title = null,
        string? externalId = null,
        Visibility visibility = Visibility.Public,
        bool deleted = false,
        string? english = null)
    {
        var id = Guid.NewGuid();
        await using var db = database.CreateDbContext();
        var translations = new List<RecipeTranslation>
        {
            new() { RecipeId = id, Lang = Language.Bg, Title = title ?? slug, Description = "d", Status = TranslationStatus.Source, UpdatedAt = T0 },
        };
        if (english is not null)
        {
            translations.Add(new() { RecipeId = id, Lang = Language.En, Title = english, Description = "d", Status = TranslationStatus.Reviewed, UpdatedAt = T0 });
        }

        db.Recipes.Add(new Recipe
        {
            Id = id,
            Slug = slug,
            ExternalId = externalId,
            Minutes = 10,
            BaseServings = 4,
            Difficulty = Difficulty.Easy,
            Course = Course.Main,
            Cuisine = "italian",
            ClassificationStatus = ClassificationStatus.Confirmed,
            Origin = Origin.Catalogue,
            Visibility = visibility,
            ContentSource = ContentSource.Gotvach,
            CreatedAt = T0,
            UpdatedAt = T0,
            DeletedAt = deleted ? T0 : null,
            Translations = translations,
        });
        await db.SaveChangesAsync(Token);
        return id;
    }

    /// <summary>A result as the calculation writes it: <paramref name="total"/> kcal in 4 servings.</summary>
    private static RecipeNutritionWrite Write(
        Guid recipe,
        decimal? total = 2400m,
        RecipeReviewRules rules = Dominant,
        NutritionStatus status = NutritionStatus.High,
        int version = 5,
        byte hash = 1,
        DateTime? at = null) =>
        new(
            recipe,
            version,
            Enumerable.Repeat(hash, 32).ToArray(),
            status,
            total is null ? null : new NutrientValues(total, 10m, 20m, 5m, 2m, 3m, 0.5m),
            4,
            null,
            3,
            3,
            rules != RecipeReviewRules.None,
            NutritionTrigger.Import,
            at ?? T0)
        {
            ReviewRules = rules,
        };

    private async Task UpsertAsync(params RecipeNutritionWrite[] writes)
    {
        await using var db = database.CreateDbContext();
        await new RecipeNutritionStore(db).UpsertAsync(writes, Token);
    }

    private async Task<Guid> FlaggedAsync(
        string slug,
        decimal? total = 2400m,
        RecipeReviewRules rules = Dominant,
        NutritionStatus status = NutritionStatus.High,
        string? externalId = null,
        Visibility visibility = Visibility.Public,
        bool deleted = false,
        string? title = null,
        string? english = null)
    {
        var id = await RecipeAsync(slug, title, externalId, visibility, deleted, english);
        await UpsertAsync(Write(id, total, rules, status));
        return id;
    }

    private async Task<RecipeNutrition> RowAsync(Guid recipe)
    {
        await using var db = database.CreateDbContext();
        return await db.RecipeNutrition.AsNoTracking().SingleAsync(n => n.RecipeId == recipe, Token);
    }

    private static RecipeNutritionReviewChange Change(
        Guid recipe,
        bool accept = true,
        DateTime? expected = null,
        decimal kcal = 600m,
        Guid? actor = null,
        DateTime? at = null) =>
        new(
            recipe,
            accept ? new RecipeReviewAcceptance(Dominant, kcal) : null,
            accept ? expected ?? T0 : null,
            actor ?? Admin,
            at ?? T0.AddHours(1),
            new AuditEntry(actor ?? Admin, AuditActions.NutritionRecipeReview, "Recipe", recipe.ToString(), "127.0.0.1", "{}"));

    private async Task<RecipeNutritionReviewOutcome> SetAsync(RecipeNutritionReviewChange change)
    {
        await using var db = database.CreateDbContext();
        return await new RecipeNutritionReviewStore(db).SetReviewAsync(change, Token);
    }

    private async Task<int> AuditCountAsync()
    {
        await using var db = database.CreateDbContext();
        return await db.AuditLogs.CountAsync(a => a.Action == AuditActions.NutritionRecipeReview, Token);
    }

    // ---------------------------------------------------------------- recalculation

    [Fact]
    public async Task AnAcceptance_SurvivesAVersionBump_Lapses_AndCountsAgainWhenTheValuesReturn()
    {
        var recipe = await FlaggedAsync("vinaigrette");
        (await SetAsync(Change(recipe))).ShouldBe(RecipeNutritionReviewOutcome.Changed);

        async Task ShouldBeAsync(bool needsReview, decimal total)
        {
            var row = await RowAsync(recipe);
            row.NeedsReview.ShouldBe(needsReview);
            row.EnergyKcal.ShouldBe(total);
            row.ReviewAcceptedRules.ShouldBe(Dominant);
            row.ReviewAcceptedKcalPerServing.ShouldBe(600m);
            row.ReviewAcceptedAt.ShouldBe(T0.AddHours(1));
            row.ReviewAcceptedBy.ShouldBe(Admin);
        }

        // A new calculator version alone.
        await UpsertAsync(Write(recipe, version: 6, at: T0.AddDays(1)));
        await ShouldBeAsync(false, 2400m);

        // Same version and hash.
        await UpsertAsync(Write(recipe, version: 6, at: T0.AddDays(2)));
        await ShouldBeAsync(false, 2400m);

        // +10 % per serving is still covered; more is not.
        await UpsertAsync(Write(recipe, 2640m, version: 6, hash: 2, at: T0.AddDays(3)));
        await ShouldBeAsync(false, 2640m);
        await UpsertAsync(Write(recipe, 2644m, version: 6, hash: 3, at: T0.AddDays(4)));
        await ShouldBeAsync(true, 2644m);

        // Back into range, then a new reason.
        await UpsertAsync(Write(recipe, 2400m, version: 6, hash: 4, at: T0.AddDays(5)));
        await ShouldBeAsync(false, 2400m);
        await UpsertAsync(Write(recipe, 2400m, Dominant | RecipeReviewRules.EnergyDensity, version: 6, hash: 5, at: T0.AddDays(6)));
        await ShouldBeAsync(true, 2400m);

        // No rule any more: nothing to review, the decision stays stored.
        await UpsertAsync(Write(recipe, 2400m, RecipeReviewRules.None, version: 6, hash: 6, at: T0.AddDays(7)));
        await ShouldBeAsync(false, 2400m);
    }

    // ---------------------------------------------------------------- accept and undo

    [Fact]
    public async Task SetReview_UnknownRecipe_OrNoRow_WritesNothing()
    {
        var bare = await RecipeAsync("bare");

        (await SetAsync(Change(Guid.NewGuid()))).ShouldBe(RecipeNutritionReviewOutcome.RecipeNotFound);
        (await SetAsync(Change(bare))).ShouldBe(RecipeNutritionReviewOutcome.NotCalculated);
        (await SetAsync(Change(bare, accept: false))).ShouldBe(RecipeNutritionReviewOutcome.NotCalculated);

        (await AuditCountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Accept_OfOtherOrStaleValues_IsRefused_WithoutAnAuditRow()
    {
        var recipe = await FlaggedAsync("flagged");

        // Cut to milliseconds.
        var truncated = new DateTime(T0.Ticks - (T0.Ticks % TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);
        (await SetAsync(Change(recipe, expected: truncated))).ShouldBe(RecipeNutritionReviewOutcome.ValuesChanged);
        (await SetAsync(Change(recipe, expected: T0.AddTicks(1)))).ShouldBe(RecipeNutritionReviewOutcome.ValuesChanged);

        await using (var db = database.CreateDbContext())
        {
            await db.RecipeNutrition.Where(n => n.RecipeId == recipe).ExecuteUpdateAsync(s => s.SetProperty(n => n.IsStale, true), Token);
        }

        (await SetAsync(Change(recipe))).ShouldBe(RecipeNutritionReviewOutcome.ValuesChanged);

        var row = await RowAsync(recipe);
        row.NeedsReview.ShouldBeTrue();
        row.ReviewAcceptedAt.ShouldBeNull();
        row.ReviewAcceptedBy.ShouldBeNull();
        (await AuditCountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Accept_KeepsTheFirstAcceptance_AndUndoIsIdempotent_EveryCallAudited()
    {
        var recipe = await FlaggedAsync("flagged");

        (await SetAsync(Change(recipe))).ShouldBe(RecipeNutritionReviewOutcome.Changed);
        (await SetAsync(Change(recipe, actor: OtherAdmin, at: T0.AddHours(5)))).ShouldBe(RecipeNutritionReviewOutcome.Unchanged);

        var accepted = await RowAsync(recipe);
        accepted.NeedsReview.ShouldBeFalse();
        accepted.ReviewAcceptedBy.ShouldBe(Admin);
        accepted.ReviewAcceptedAt.ShouldBe(T0.AddHours(1));
        accepted.CalculatedAt.ShouldBe(T0);
        accepted.EnergyKcal.ShouldBe(2400m);
        (await AuditCountAsync()).ShouldBe(2);

        (await SetAsync(Change(recipe, accept: false))).ShouldBe(RecipeNutritionReviewOutcome.Changed);
        (await SetAsync(Change(recipe, accept: false))).ShouldBe(RecipeNutritionReviewOutcome.Unchanged);

        var undone = await RowAsync(recipe);
        undone.NeedsReview.ShouldBeTrue();
        undone.ReviewRules.ShouldBe(Dominant);
        undone.ReviewAcceptedRules.ShouldBeNull();
        undone.ReviewAcceptedKcalPerServing.ShouldBeNull();
        undone.ReviewAcceptedAt.ShouldBeNull();
        undone.ReviewAcceptedBy.ShouldBeNull();
        (await AuditCountAsync()).ShouldBe(4);
    }

    [Fact]
    public async Task Undo_WorksOnAStaleRow()
    {
        var recipe = await FlaggedAsync("flagged");
        await SetAsync(Change(recipe));
        await using (var db = database.CreateDbContext())
        {
            await db.RecipeNutrition.Where(n => n.RecipeId == recipe).ExecuteUpdateAsync(s => s.SetProperty(n => n.IsStale, true), Token);
        }

        (await SetAsync(Change(recipe, accept: false))).ShouldBe(RecipeNutritionReviewOutcome.Changed);

        var row = await RowAsync(recipe);
        row.NeedsReview.ShouldBeTrue();
        row.IsStale.ShouldBeTrue();
    }

    [Fact]
    public async Task TheAccountEraser_ClearsOnlyTheReviewerId()
    {
        var mine = await FlaggedAsync("mine");
        var theirs = await FlaggedAsync("theirs");
        await SetAsync(Change(mine));
        await SetAsync(Change(theirs, actor: OtherAdmin));

        await using (var db = database.CreateDbContext())
        {
            await new UserContentEraser(db).EraseUserContentAsync(Admin, Token);
        }

        var erased = await RowAsync(mine);
        erased.ReviewAcceptedBy.ShouldBeNull();
        erased.ReviewAcceptedRules.ShouldBe(Dominant);
        erased.ReviewAcceptedKcalPerServing.ShouldBe(600m);
        erased.ReviewAcceptedAt.ShouldNotBeNull();
        erased.NeedsReview.ShouldBeFalse();
        (await RowAsync(theirs)).ReviewAcceptedBy.ShouldBe(OtherAdmin);
    }

    // ---------------------------------------------------------------- list

    private async Task<RecipeNutritionReviewPage> ListAsync(
        NutritionStatus[]? statuses = null,
        RecipeReviewRules rule = RecipeReviewRules.None,
        RecipeReviewStateFilter state = RecipeReviewStateFilter.All,
        string? search = null,
        Language lang = Language.En,
        int page = 1,
        int size = 50)
    {
        await using var db = database.CreateDbContext();
        return await new RecipeNutritionReviewStore(db).ListAsync(
            new RecipeNutritionReviewFilter(statuses ?? [], rule, state, lang, search, page, size), Token);
    }

    private static string[] Slugs(RecipeNutritionReviewPage page) => [.. page.Items.Select(i => i.Slug)];

    [Fact]
    public async Task List_HasOnlyFlaggedPublicLiveRecipes_HighFirstThenBySlug_AndPages()
    {
        await FlaggedAsync("b-low", status: NutritionStatus.Low);
        await FlaggedAsync("z-high");
        await FlaggedAsync("a-medium", status: NutritionStatus.Medium);
        await FlaggedAsync("a-high");
        await FlaggedAsync("a-unavailable", total: null, rules: RecipeReviewRules.OutOfRange, status: NutritionStatus.Unavailable);
        await FlaggedAsync("private", visibility: Visibility.Private);
        await FlaggedAsync("deleted", deleted: true);
        await FlaggedAsync("clean", rules: RecipeReviewRules.None);
        await RecipeAsync("uncalculated");

        var all = await ListAsync();

        Slugs(all).ShouldBe(["a-high", "z-high", "a-medium", "b-low", "a-unavailable"]);
        all.TotalCount.ShouldBe(5);
        var second = await ListAsync(page: 2, size: 2);
        Slugs(second).ShouldBe(["a-medium", "b-low"]);
        second.TotalCount.ShouldBe(5);
        var beyond = await ListAsync(page: 4, size: 2);
        beyond.Items.ShouldBeEmpty();
        beyond.TotalCount.ShouldBe(5);
    }

    [Fact]
    public async Task List_FiltersByStatus_Rule_AndReviewState()
    {
        await FlaggedAsync("dominant");
        await FlaggedAsync("energy", rules: RecipeReviewRules.EnergyPerServing, status: NutritionStatus.Medium);
        await FlaggedAsync("both", rules: RecipeReviewRules.EnergyPerServing | Dominant, status: NutritionStatus.Low);
        var accepted = await FlaggedAsync("accepted");
        await SetAsync(Change(accepted));

        Slugs(await ListAsync([NutritionStatus.High, NutritionStatus.Medium])).ShouldBe(["accepted", "dominant", "energy"]);
        Slugs(await ListAsync([NutritionStatus.Low])).ShouldBe(["both"]);
        Slugs(await ListAsync(rule: RecipeReviewRules.EnergyPerServing)).ShouldBe(["energy", "both"]);
        Slugs(await ListAsync(rule: Dominant)).ShouldBe(["accepted", "dominant", "both"]);
        (await ListAsync(rule: RecipeReviewRules.EnergyDensity)).TotalCount.ShouldBe(0);
        Slugs(await ListAsync(state: RecipeReviewStateFilter.NeedsReview)).ShouldBe(["dominant", "energy", "both"]);
        var only = await ListAsync(state: RecipeReviewStateFilter.Accepted);
        Slugs(only).ShouldBe(["accepted"]);
        only.Items[0].NeedsReview.ShouldBeFalse();
        only.Items[0].ReviewAcceptedAt.ShouldBe(T0.AddHours(1));
        only.Items[0].CalculatedAt.Ticks.ShouldBe(T0.Ticks);
    }

    [Fact]
    public async Task List_ShowsAndSearchesTheTitleOfTheLanguage_FallingBackToTheSource_AndTheSlug()
    {
        await FlaggedAsync("one", title: "Пърженки", english: "French toast");
        await FlaggedAsync("two", title: "Баница");

        (await ListAsync()).Items.Select(i => i.Title).ShouldBe(["French toast", "Баница"]);
        (await ListAsync(lang: Language.Bg)).Items.Select(i => i.Title).ShouldBe(["Пърженки", "Баница"]);
        Slugs(await ListAsync(search: "french")).ShouldBe(["one"]);
        Slugs(await ListAsync(search: "  Баница ")).ShouldBe(["two"]);
        Slugs(await ListAsync(search: "TWO")).ShouldBe(["two"]);
        // The other language's title is not searched.
        (await ListAsync(search: "Пърженки")).TotalCount.ShouldBe(0);
    }

    [Theory]
    [InlineData("%", "percent")]
    [InlineData("_", "under")]
    [InlineData("[", "bracket")]
    [InlineData("[a]", "bracket")]
    [InlineData("0%", "percent")]
    [InlineData("\\", "slash")]
    public async Task List_TreatsLikeCharactersLiterally(string search, string expected)
    {
        await FlaggedAsync("percent", title: "100% rye");
        await FlaggedAsync("under", title: "snake_case");
        await FlaggedAsync("bracket", title: "[a] soup");
        await FlaggedAsync("slash", title: "one\\two");
        await FlaggedAsync("plain", title: "a plain soup 100");

        Slugs(await ListAsync(search: search)).ShouldBe([expected]);
    }

    // ---------------------------------------------------------------- export and import

    private static RecipeReviewTransfer Transfer(string id, decimal kcal = 600m, RecipeReviewRules rules = Dominant) =>
        new(id, rules, kcal, T0.AddDays(-1));

    private async Task<RecipeReviewImportResult> ImportAsync(bool dryRun, params RecipeReviewTransfer[] items)
    {
        await using var db = database.CreateDbContext();
        return await new RecipeNutritionReviewStore(db).ImportAcceptedAsync(items, dryRun, Token);
    }

    private async Task<IReadOnlyList<RecipeReviewTransfer>> ExportAsync()
    {
        await using var db = database.CreateDbContext();
        return await new RecipeNutritionReviewStore(db).ReadAcceptedAsync(Token);
    }

    [Fact]
    public async Task Export_HasOnlyValidAcceptances_OfLiveRecipesWithAnExternalId_InOrdinalOrder()
    {
        var second = await FlaggedAsync("second", externalId: "epi:2");
        var first = await FlaggedAsync("first", externalId: "epi:10");
        var lapsed = await FlaggedAsync("lapsed", externalId: "epi:3");
        var local = await FlaggedAsync("local");
        var deleted = await FlaggedAsync("gone", externalId: "epi:4");
        await FlaggedAsync("open", externalId: "epi:5");
        foreach (var id in new[] { second, first, lapsed, local, deleted })
        {
            await SetAsync(Change(id));
        }

        await UpsertAsync(Write(lapsed, 4000m, hash: 2, at: T0.AddDays(1)));
        await using (var db = database.CreateDbContext())
        {
            await db.Recipes.Where(r => r.Id == deleted).ExecuteUpdateAsync(s => s.SetProperty(r => r.DeletedAt, T0), Token);
        }

        var items = await ExportAsync();

        items.ShouldBe([new("epi:10", Dominant, 600m, T0.AddHours(1)), new("epi:2", Dominant, 600m, T0.AddHours(1))]);

        // A dry-run import of a fresh export changes nothing.
        var result = await ImportAsync(dryRun: true, [.. items]);
        (result.Changed, result.Unchanged).ShouldBe((0, 2));
        result.NotFound.ShouldBeEmpty();
        result.StillNeedsReview.ShouldBeEmpty();
    }

    [Fact]
    public async Task Import_DryRunWritesNothing_ThenApplies_AndASecondRunChangesNothing()
    {
        var recipe = await FlaggedAsync("target", externalId: "epi:1");

        var dry = await ImportAsync(dryRun: true, Transfer("epi:1"));
        (dry.Changed, dry.Unchanged).ShouldBe((1, 0));
        var untouched = await RowAsync(recipe);
        untouched.NeedsReview.ShouldBeTrue();
        untouched.ReviewAcceptedRules.ShouldBeNull();
        untouched.ReviewAcceptedAt.ShouldBeNull();

        var real = await ImportAsync(dryRun: false, Transfer("epi:1"));
        real.Changed.ShouldBe(1);
        real.StillNeedsReview.ShouldBeEmpty();
        var row = await RowAsync(recipe);
        row.NeedsReview.ShouldBeFalse();
        row.ReviewAcceptedRules.ShouldBe(Dominant);
        row.ReviewAcceptedKcalPerServing.ShouldBe(600m);
        row.ReviewAcceptedAt.ShouldBe(T0.AddDays(-1));
        row.ReviewAcceptedBy.ShouldBeNull();
        row.CalculatedAt.ShouldBe(T0);

        var again = await ImportAsync(dryRun: false, Transfer("epi:1"));
        (again.Changed, again.Unchanged).ShouldBe((0, 1));
        (await AuditCountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Import_AValidLocalAcceptance_Stays()
    {
        var recipe = await FlaggedAsync("target", externalId: "epi:1");
        await SetAsync(Change(recipe));

        var result = await ImportAsync(dryRun: false, Transfer("epi:1", 620m));

        (result.Changed, result.Unchanged).ShouldBe((0, 1));
        var row = await RowAsync(recipe);
        row.ReviewAcceptedKcalPerServing.ShouldBe(600m);
        row.ReviewAcceptedBy.ShouldBe(Admin);
        row.ReviewAcceptedAt.ShouldBe(T0.AddHours(1));
    }

    [Fact]
    public async Task Import_ReportsUnknown_NotCalculated_Invalid_AndStillNeedingReview()
    {
        var far = await FlaggedAsync("far", externalId: "epi:far");
        await FlaggedAsync("gone", externalId: "epi:gone", deleted: true);
        await RecipeAsync("bare", externalId: "epi:bare");
        var old = await FlaggedAsync("old", externalId: "epi:old");
        await FlaggedAsync("bad", externalId: "epi:bad");
        await using (var db = database.CreateDbContext())
        {
            // Flagged before the rules were stored.
            await db.RecipeNutrition.Where(n => n.RecipeId == old)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReviewRules, RecipeReviewRules.None), Token);
        }

        var result = await ImportAsync(
            dryRun: false,
            Transfer("epi:nowhere"),
            Transfer("epi:gone"),
            Transfer("epi:bare"),
            Transfer("epi:old"),
            Transfer("epi:bad", rules: RecipeReviewRules.OutOfRange),
            Transfer("epi:far", 300m));

        result.NotFound.ShouldBe(["epi:gone", "epi:nowhere"]);
        result.NotCalculated.ShouldBe(["epi:bare", "epi:old"]);
        result.Invalid.ShouldBe(["epi:bad"]);
        result.Changed.ShouldBe(1);
        result.StillNeedsReview.ShouldBe(["epi:far"]);
        var row = await RowAsync(far);
        row.NeedsReview.ShouldBeTrue();
        row.ReviewAcceptedKcalPerServing.ShouldBe(300m);
    }
}

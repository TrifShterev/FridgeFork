using System.Text;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Servings;
using FridgeFork.Importer.Tests.Support;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Tests.Servings;

/// <summary>
/// <c>apply-servings</c>, <c>import-servings</c> and <c>export-servings</c> against a real SQL Server (nutrition plan section 5.6):
/// the rule table, the 50 % guard, the protected recipes, idempotence and the stale marking.
/// </summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class ServingsApplyAndTransferTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTime Old = new(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);

    private readonly TempDirectory _temp = new();

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync()
    {
        _temp.Dispose();
        return ValueTask.CompletedTask;
    }

    private ServingsStaging Staging() => new(new Staging(_temp.Path));

    private static ServingsAnswer Ai(string key, int servings, int current) =>
        new(key, servings, "estimated", "medium", "r", ServingsAnswer.OriginAi, ServingsScope.Kaggle, current, "T " + key);

    private static ServingsAnswer FromText(string key, int servings, int current) =>
        new(key, servings, "explicit", "high", "serves " + servings, ServingsAnswer.OriginText, ServingsScope.Kaggle, current, "T " + key);

    private static async Task<Guid> AddRecipeAsync(
        FridgeForkDbContext db,
        string externalId,
        int servings,
        ServingsSource source = ServingsSource.AiEstimated,
        ContentSource content = ContentSource.Kaggle,
        bool adminEdited = false,
        bool deleted = false,
        bool withNutrition = true)
    {
        var id = Guid.NewGuid();
        db.Recipes.Add(new Recipe
        {
            Id = id,
            Slug = "r-" + externalId.Replace(':', '-'),
            ExternalId = externalId,
            BaseServings = servings,
            ServingsSource = source,
            ContentSource = content,
            AdminEditedAt = adminEdited ? Old : null,
            DeletedAt = deleted ? Old : null,
            CreatedAt = Old,
            UpdatedAt = Old,
        });
        if (withNutrition)
        {
            db.RecipeNutrition.Add(new RecipeNutrition
            {
                RecipeId = id,
                CalcVersion = 1,
                InputHash = new byte[32],
                Status = NutritionStatus.High,
                EnergyKcal = 100m,
                BaseServings = servings,
                LinesTotal = 1,
                LinesCalculated = 1,
                CalculatedAt = Old,
            });
        }

        await db.SaveChangesAsync(Token);
        return id;
    }

    private async Task<(int Servings, ServingsSource Source, DateTime UpdatedAt, bool Stale, DateTime? StaleSince)> StateAsync(Guid id)
    {
        await using var db = database.CreateDbContext();
        var r = await db.Recipes.AsNoTracking().SingleAsync(x => x.Id == id, Token);
        var n = await db.RecipeNutrition.AsNoTracking().SingleOrDefaultAsync(x => x.RecipeId == id, Token);
        return (r.BaseServings, r.ServingsSource, r.UpdatedAt, n?.IsStale ?? false, n?.StaleSince);
    }

    private async Task<ServingsApplySummary> ApplyAsync(ServingsStaging staging, bool dryRun = false, bool highOnly = false)
    {
        await using var db = database.CreateDbContext();
        return await ServingsApplyStage.RunAsync(db, staging, dryRun, TextWriter.Null, Token, highOnly);
    }

    private static ServingsAnswer WithConfidence(string key, int servings, int current, string confidence) =>
        new(key, servings, "estimated", confidence, "r", ServingsAnswer.OriginAi, ServingsScope.Kaggle, current, "T " + key);

    // ---------------------------------------------------------------- apply-servings

    [Fact]
    public async Task Apply_TheRuleTable_ExplicitVerifiedCorrected_AndAFailedRecipeIsLeftAlone()
    {
        Guid explicitId, verifiedId, correctedId, failedId, agreeId;
        await using (var db = database.CreateDbContext())
        {
            explicitId = await AddRecipeAsync(db, "epi:1", 4);
            verifiedId = await AddRecipeAsync(db, "epi:2", 4);
            correctedId = await AddRecipeAsync(db, "epi:3", 4);
            failedId = await AddRecipeAsync(db, "epi:4", 4); // verification failed: no answer staged
            agreeId = await AddRecipeAsync(db, "epi:5", 6);
        }

        var staging = Staging();
        staging.Answers.Append(
        [
            FromText("epi:1", 6, 4),   // explicit yield differs from the stored value
            Ai("epi:2", 4, 4),         // model agrees
            Ai("epi:3", 8, 4),         // model differs
            FromText("epi:5", 6, 6),   // explicit yield equals the stored value
        ]);

        var summary = await ApplyAsync(staging);

        summary.Written.ShouldBeTrue();
        summary.Refused.ShouldBeFalse();
        (summary.SourceText, summary.Verified, summary.Corrected).ShouldBe((2, 1, 1));
        (await StateAsync(explicitId)).ShouldSatisfyAllConditions(s => s.Servings.ShouldBe(6), s => s.Source.ShouldBe(ServingsSource.SourceText));
        (await StateAsync(verifiedId)).ShouldSatisfyAllConditions(s => s.Servings.ShouldBe(4), s => s.Source.ShouldBe(ServingsSource.AiVerified));
        (await StateAsync(correctedId)).ShouldSatisfyAllConditions(s => s.Servings.ShouldBe(8), s => s.Source.ShouldBe(ServingsSource.AiCorrected));
        (await StateAsync(agreeId)).ShouldSatisfyAllConditions(s => s.Servings.ShouldBe(6), s => s.Source.ShouldBe(ServingsSource.SourceText));
        (await StateAsync(failedId)).ShouldSatisfyAllConditions(s => s.Servings.ShouldBe(4), s => s.Source.ShouldBe(ServingsSource.AiEstimated), s => s.UpdatedAt.ShouldBe(Old));
    }

    [Fact]
    public async Task Apply_OnlyRowsWhoseServingsChanged_AreMarkedStale()
    {
        Guid changed, same, correctedSame;
        await using (var db = database.CreateDbContext())
        {
            changed = await AddRecipeAsync(db, "epi:1", 4);
            same = await AddRecipeAsync(db, "epi:2", 4);
            correctedSame = await AddRecipeAsync(db, "epi:3", 4);
        }

        var staging = Staging();
        staging.Answers.Append([Ai("epi:1", 8, 4), Ai("epi:2", 4, 4), FromText("epi:3", 4, 4)]);

        await ApplyAsync(staging);

        var a = await StateAsync(changed);
        a.Stale.ShouldBeTrue();
        a.StaleSince.ShouldNotBeNull();
        (await StateAsync(same)).Stale.ShouldBeFalse();
        (await StateAsync(correctedSame)).Stale.ShouldBeFalse();
    }

    [Fact]
    public async Task Apply_SkipsAdminEditedRecipes_AdminServings_AndRecipesAlreadyApplied_AndMissingOnes()
    {
        Guid edited, admin, applied, deleted, other;
        await using (var db = database.CreateDbContext())
        {
            edited = await AddRecipeAsync(db, "epi:1", 5, adminEdited: true);
            admin = await AddRecipeAsync(db, "epi:2", 5, ServingsSource.Admin);
            applied = await AddRecipeAsync(db, "epi:3", 5, ServingsSource.AiVerified);
            deleted = await AddRecipeAsync(db, "epi:4", 5, deleted: true);
            other = await AddRecipeAsync(db, "epi:5", 5, content: ContentSource.User);
        }

        var staging = Staging();
        staging.Answers.Append([Ai("epi:1", 5, 5), Ai("epi:2", 5, 5), Ai("epi:3", 5, 5), Ai("epi:4", 5, 5), Ai("epi:5", 5, 5), Ai("epi:ghost", 5, 5)]);

        var summary = await ApplyAsync(staging);

        summary.SkippedProtected.ShouldBe(3);
        summary.SkippedMissing.ShouldBe(3); // deleted, not a catalogue recipe, unknown key
        summary.Verified.ShouldBe(0);
        (await StateAsync(edited)).Source.ShouldBe(ServingsSource.AiEstimated);
        (await StateAsync(admin)).Source.ShouldBe(ServingsSource.Admin);
        (await StateAsync(applied)).Source.ShouldBe(ServingsSource.AiVerified);
        (await StateAsync(deleted)).Source.ShouldBe(ServingsSource.AiEstimated);
        (await StateAsync(other)).Source.ShouldBe(ServingsSource.AiEstimated);
    }

    [Fact]
    public async Task Apply_Refuses_AndWritesNothing_WhenMoreThanHalfOfTheAnswersDiffer()
    {
        Guid a, b, c;
        await using (var db = database.CreateDbContext())
        {
            a = await AddRecipeAsync(db, "epi:1", 4);
            b = await AddRecipeAsync(db, "epi:2", 4);
            c = await AddRecipeAsync(db, "epi:3", 4);
        }

        var staging = Staging();
        staging.Answers.Append([Ai("epi:1", 8, 4), Ai("epi:2", 9, 4), Ai("epi:3", 4, 4)]); // 2 of 3

        var summary = await ApplyAsync(staging);

        summary.Refused.ShouldBeTrue();
        summary.Written.ShouldBeFalse();
        foreach (var id in new[] { a, b, c })
        {
            (await StateAsync(id)).ShouldSatisfyAllConditions(s => s.Servings.ShouldBe(4), s => s.Source.ShouldBe(ServingsSource.AiEstimated), s => s.Stale.ShouldBeFalse());
        }
    }

    [Fact]
    public async Task Apply_ExactlyHalfDiffering_IsNotRefused()
    {
        await using (var db = database.CreateDbContext())
        {
            await AddRecipeAsync(db, "epi:1", 4);
            await AddRecipeAsync(db, "epi:2", 4);
        }

        var staging = Staging();
        staging.Answers.Append([Ai("epi:1", 8, 4), Ai("epi:2", 4, 4)]);

        (await ApplyAsync(staging)).Refused.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- --min-confidence high

    [Fact]
    public async Task ApplyHigh_SkipsLowConfidence_AppliesTheRest_ReportsIt_AndALaterDefaultRunAppliesTheSkipped()
    {
        var ids = new Dictionary<string, Guid>();
        await using (var db = database.CreateDbContext())
        {
            foreach (var k in new[] { "epi:1", "epi:2", "epi:3", "epi:4", "epi:5", "epi:6", "epi:7" })
            {
                ids[k] = await AddRecipeAsync(db, k, 4);
            }
        }

        var staging = Staging();
        staging.Answers.Append(
        [
            WithConfidence("epi:1", 8, 4, "low"),     // low, differs: skipped
            WithConfidence("epi:2", 4, 4, "medium"),  // not high, equal: skipped
            FromText("epi:3", 6, 4),                  // explicit: still applies
            WithConfidence("epi:4", 4, 4, "high"),    // AiVerified
            WithConfidence("epi:5", 8, 4, "high"),    // AiCorrected
            WithConfidence("epi:6", 4, 4, "high"),
            WithConfidence("epi:7", 4, 4, "high"),
        ]);

        var summary = await ApplyAsync(staging, highOnly: true);

        summary.Refused.ShouldBeFalse();
        (summary.SkippedLowConfidence, summary.SkippedLowConfidenceDiffer).ShouldBe((2, 1));
        (summary.SourceText, summary.Verified, summary.Corrected).ShouldBe((1, 3, 1));
        foreach (var k in new[] { "epi:1", "epi:2" })
        {
            (await StateAsync(ids[k])).ShouldSatisfyAllConditions(s => s.Servings.ShouldBe(4), s => s.Source.ShouldBe(ServingsSource.AiEstimated), s => s.UpdatedAt.ShouldBe(Old), s => s.Stale.ShouldBeFalse());
        }

        (await StateAsync(ids["epi:3"])).Source.ShouldBe(ServingsSource.SourceText);
        (await StateAsync(ids["epi:4"])).Source.ShouldBe(ServingsSource.AiVerified);
        (await StateAsync(ids["epi:5"])).ShouldSatisfyAllConditions(s => s.Servings.ShouldBe(8), s => s.Source.ShouldBe(ServingsSource.AiCorrected));
        File.ReadAllText(staging.ReportPath).ShouldContain("skipped_low_confidence");

        var second = await ApplyAsync(staging);

        second.Refused.ShouldBeFalse();
        (await StateAsync(ids["epi:1"])).ShouldSatisfyAllConditions(s => s.Servings.ShouldBe(8), s => s.Source.ShouldBe(ServingsSource.AiCorrected));
        (await StateAsync(ids["epi:2"])).Source.ShouldBe(ServingsSource.AiVerified);
        File.ReadAllText(staging.ReportPath).ShouldNotContain("skipped_low_confidence");
    }

    [Fact]
    public async Task ApplyHigh_TheRefusalCountsOnlyEligibleAnswers()
    {
        var ids = new List<Guid>();
        await using (var db = database.CreateDbContext())
        {
            for (var i = 1; i <= 6; i++)
            {
                ids.Add(await AddRecipeAsync(db, "epi:" + i, 4));
            }
        }

        var staging = Staging();
        staging.Answers.Append(
        [
            WithConfidence("epi:1", 8, 4, "low"), WithConfidence("epi:2", 8, 4, "low"),
            WithConfidence("epi:3", 8, 4, "low"), WithConfidence("epi:4", 8, 4, "low"), // 4 of 6 differ: refused by default
            WithConfidence("epi:5", 4, 4, "high"), WithConfidence("epi:6", 4, 4, "high"),
        ]);

        (await ApplyAsync(staging, dryRun: true)).Refused.ShouldBeTrue();

        var high = await ApplyAsync(staging, highOnly: true);

        high.Refused.ShouldBeFalse();
        high.Written.ShouldBeTrue();
        high.Verified.ShouldBe(2);
        (await StateAsync(ids[0])).Source.ShouldBe(ServingsSource.AiEstimated);
        (await StateAsync(ids[4])).Source.ShouldBe(ServingsSource.AiVerified);
    }

    [Fact]
    public async Task Apply_ADryRun_ReportsButWritesNothing()
    {
        Guid id;
        await using (var db = database.CreateDbContext())
        {
            id = await AddRecipeAsync(db, "epi:1", 4);
            await AddRecipeAsync(db, "epi:2", 4);
        }

        var staging = Staging();
        staging.Answers.Append([Ai("epi:1", 8, 4), Ai("epi:2", 4, 4)]);

        var summary = await ApplyAsync(staging, dryRun: true);

        summary.Corrected.ShouldBe(1);
        summary.Written.ShouldBeFalse();
        (await StateAsync(id)).ShouldSatisfyAllConditions(s => s.Servings.ShouldBe(4), s => s.Source.ShouldBe(ServingsSource.AiEstimated), s => s.Stale.ShouldBeFalse());
        File.Exists(staging.ReportPath).ShouldBeTrue();
    }

    [Fact]
    public async Task Apply_NoStagedAnswers_DoesNothing()
    {
        var summary = await ApplyAsync(Staging());

        summary.Answers.ShouldBe(0);
        summary.Written.ShouldBeFalse();
        summary.Refused.ShouldBeFalse();
    }

    [Fact]
    public async Task Apply_AReRun_ChangesNothing()
    {
        Guid a, b;
        await using (var db = database.CreateDbContext())
        {
            a = await AddRecipeAsync(db, "epi:1", 4);
            b = await AddRecipeAsync(db, "epi:2", 4);
        }

        var staging = Staging();
        staging.Answers.Append([Ai("epi:1", 8, 4), Ai("epi:2", 4, 4)]);
        await ApplyAsync(staging);
        var before = (await StateAsync(a), await StateAsync(b));

        var second = await ApplyAsync(staging);

        (await StateAsync(a), await StateAsync(b)).ShouldBe(before);
        second.SkippedProtected.ShouldBe(2);
        (second.SourceText + second.Verified + second.Corrected).ShouldBe(0);
    }

    // ---------------------------------------------------------------- import-servings / export-servings

    private async Task<string> WriteFileAsync(IReadOnlyList<ServingsFileEntry> entries)
    {
        var path = _temp.File("servings.json");
        await ServingsTransfer.WriteFileAsync(path, new ServingsFile(1, entries.Count, [.. entries]), Token);
        return path;
    }

    private async Task<ServingsTransfer.ImportSummary> ImportAsync(string path, bool dryRun = false)
    {
        await using var db = database.CreateDbContext();
        return await ServingsTransfer.ImportAsync(db, path, dryRun, Token);
    }

    [Fact]
    public async Task Import_AppliesTheRules_CountsEachOutcome_AndMarksOnlyChangedServingsStale()
    {
        Guid updated, sourceOnly, same, admin, edited;
        await using (var db = database.CreateDbContext())
        {
            updated = await AddRecipeAsync(db, "epi:1", 4);
            sourceOnly = await AddRecipeAsync(db, "epi:2", 4);
            same = await AddRecipeAsync(db, "epi:3", 4, ServingsSource.AiVerified);
            admin = await AddRecipeAsync(db, "epi:4", 4, ServingsSource.Admin);
            edited = await AddRecipeAsync(db, "epi:5", 4, adminEdited: true);
        }

        var path = await WriteFileAsync(
        [
            new("epi:1", 8, "AiCorrected", 4),
            new("epi:2", 4, "AiVerified", null),
            new("epi:3", 4, "AiVerified", null),
            new("epi:4", 9, "SourceText", null),
            new("epi:5", 9, "SourceText", null),
            new("epi:ghost", 3, "AiVerified", null),
            new("epi:1", 3, "Source", null),        // not a carried source
            new("epi:2", 3, "Bogus", null),         // unknown source
            new("epi:2", 0, "AiVerified", null),    // below the range
            new("epi:2", 51, "AiVerified", null),   // above the range
        ]);

        var summary = await ImportAsync(path);

        summary.ShouldBe(new ServingsTransfer.ImportSummary(10, 2, 1, 1, 2, 4));
        (await StateAsync(updated)).ShouldSatisfyAllConditions(s => s.Servings.ShouldBe(8), s => s.Source.ShouldBe(ServingsSource.AiCorrected), s => s.Stale.ShouldBeTrue());
        (await StateAsync(sourceOnly)).ShouldSatisfyAllConditions(s => s.Servings.ShouldBe(4), s => s.Source.ShouldBe(ServingsSource.AiVerified), s => s.Stale.ShouldBeFalse());
        (await StateAsync(same)).UpdatedAt.ShouldBe(Old);
        (await StateAsync(admin)).ShouldSatisfyAllConditions(s => s.Servings.ShouldBe(4), s => s.Source.ShouldBe(ServingsSource.Admin));
        (await StateAsync(edited)).Servings.ShouldBe(4);
    }

    [Fact]
    public async Task Import_ADryRun_CountsButWritesNothing_AndAReRunIsUnchanged()
    {
        Guid id;
        await using (var db = database.CreateDbContext())
        {
            id = await AddRecipeAsync(db, "epi:1", 4);
        }

        var path = await WriteFileAsync([new("epi:1", 8, "AiCorrected", 4)]);

        (await ImportAsync(path, dryRun: true)).Updated.ShouldBe(1);
        (await StateAsync(id)).ShouldSatisfyAllConditions(s => s.Servings.ShouldBe(4), s => s.Source.ShouldBe(ServingsSource.AiEstimated), s => s.Stale.ShouldBeFalse());

        (await ImportAsync(path)).Updated.ShouldBe(1);
        var again = await ImportAsync(path);
        again.Updated.ShouldBe(0);
        again.Unchanged.ShouldBe(1);
    }

    [Fact]
    public async Task Export_IsDeterministic_Ordinal_CarriesWas_AndLeavesOutUncheckedAndDeletedRecipes()
    {
        await using (var db = database.CreateDbContext())
        {
            await AddRecipeAsync(db, "epi:10", 6, ServingsSource.AiCorrected);
            await AddRecipeAsync(db, "epi:2", 4, ServingsSource.SourceText);
            await AddRecipeAsync(db, "1500", 4, ServingsSource.AiVerified, ContentSource.Gotvach);
            await AddRecipeAsync(db, "epi:3", 4);                                   // AiEstimated: not carried
            await AddRecipeAsync(db, "epi:4", 4, ServingsSource.Admin);              // admin: not carried
            await AddRecipeAsync(db, "epi:5", 4, ServingsSource.AiVerified, deleted: true);
            await AddRecipeAsync(db, "epi:6", 4, ServingsSource.AiVerified, ContentSource.User);
        }

        var staging = Staging();
        staging.Answers.Append([Ai("epi:10", 6, 3)]);

        async Task<string> ExportToAsync(string name)
        {
            await using var db = database.CreateDbContext();
            var file = await ServingsTransfer.ExportAsync(db, staging, Token);
            var path = _temp.File(name);
            await ServingsTransfer.WriteFileAsync(path, file, Token);
            return await File.ReadAllTextAsync(path, Encoding.UTF8, Token);
        }

        var first = await ExportToAsync("a.json");
        var second = await ExportToAsync("b.json");

        second.ShouldBe(first);
        await using var read = database.CreateDbContext();
        var file = await ServingsTransfer.ExportAsync(read, staging, Token);
        file.Recipes.Select(e => e.ExternalId).ShouldBe(["1500", "epi:10", "epi:2"]);
        file.Count.ShouldBe(3);
        file.Recipes.Single(e => e.ExternalId == "epi:10").ShouldBe(new ServingsFileEntry("epi:10", 6, "AiCorrected", 3));
        file.Recipes.Single(e => e.ExternalId == "epi:2").Was.ShouldBeNull();
        first.ShouldNotContain("epi:3");
    }

    [Fact]
    public async Task ExportThenImport_RoundTripsToAnEmptyDatabase()
    {
        await using (var db = database.CreateDbContext())
        {
            await AddRecipeAsync(db, "epi:1", 8, ServingsSource.AiCorrected);
        }

        var path = _temp.File("round.json");
        await using (var db = database.CreateDbContext())
        {
            await ServingsTransfer.WriteFileAsync(path, await ServingsTransfer.ExportAsync(db, Staging(), Token), Token);
        }

        await database.ResetAsync();
        Guid id;
        await using (var db = database.CreateDbContext())
        {
            id = await AddRecipeAsync(db, "epi:1", 4);
        }

        (await ImportAsync(path)).Updated.ShouldBe(1);
        (await StateAsync(id)).ShouldSatisfyAllConditions(s => s.Servings.ShouldBe(8), s => s.Source.ShouldBe(ServingsSource.AiCorrected));
    }
}

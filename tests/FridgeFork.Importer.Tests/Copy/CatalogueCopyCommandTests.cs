using Dapper;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Features;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Retailers;
using FridgeFork.Domain.Users;
using FridgeFork.Importer.Copy;
using FridgeFork.Importer.Tests.Support;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Tests.Copy;

/// <summary>Two throwaway migrated databases: the source and the target of <c>copy-catalogue</c>.</summary>
public sealed class CopyDatabases : IAsyncLifetime
{
    private bool _used;

    public ImporterDatabaseFixture Source { get; } = new();

    public ImporterDatabaseFixture Target { get; } = new();

    public async ValueTask InitializeAsync()
    {
        await Source.InitializeAsync();
        await Target.InitializeAsync();
    }

    /// <summary>Empties both (not before the first test, so one copy runs into a freshly migrated target).</summary>
    public async Task ResetAsync()
    {
        if (!_used)
        {
            _used = true;
            return;
        }

        await Source.ResetAsync();
        await Target.ResetAsync();
        await using var connection = new SqlConnection(Target.ConnectionString);
        await connection.ExecuteAsync(
            "IF EXISTS (SELECT 1 FROM sys.extended_properties WHERE class = 0 AND name = 'FridgeFork_CopyCatalogue') "
            + "EXEC sys.sp_dropextendedproperty @name = 'FridgeFork_CopyCatalogue'");
    }

    public async ValueTask DisposeAsync()
    {
        await Source.DisposeAsync();
        await Target.DisposeAsync();
    }
}

[Trait("Category", "Database")]
public sealed class CatalogueCopyCommandTests(CopyDatabases databases) : IClassFixture<CopyDatabases>, IAsyncLifetime
{
    private static readonly DateTime At = new(2026, 11, 3, 8, 30, 15, DateTimeKind.Utc);
    private static readonly Guid Admin = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await databases.ResetAsync();
        await SeedAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ------------------------------------------------------------------ helpers

    private sealed record Run(int ExitCode, string Output, string Error)
    {
        public string All => Output + Error;
    }

    private async Task<Run> CopyAsync(bool dryRun = false, bool resume = false, string? source = null, string? target = null)
    {
        source ??= databases.Source.ConnectionString;
        target ??= databases.Target.ConnectionString;
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await CatalogueCopyCommand.RunAsync(source, target, dryRun, resume, output, error, Token);
        var run = new Run(exit, output.ToString(), error.ToString());
        AssertNoSecrets(run.All, source, target);
        return run;
    }

    private static void AssertNoSecrets(string text, params string[] connectionStrings)
    {
        foreach (var connectionString in connectionStrings)
        {
            text.ShouldNotContain(connectionString, Case.Insensitive);
            foreach (var word in new[] { "Password=", "Data Source=", "Initial Catalog=", "Integrated Security", "TrustServerCertificate" })
            {
                text.ShouldNotContain(word, Case.Insensitive);
            }

            var password = new SqlConnectionStringBuilder(connectionString).Password;
            if (password.Length > 0)
            {
                text.ShouldNotContain(password);
            }
        }
    }

    private static async Task<T> ScalarAsync<T>(ImporterDatabaseFixture database, string sql)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        return (await connection.ExecuteScalarAsync<T>(sql))!;
    }

    private static async Task ExecuteAsync(ImporterDatabaseFixture database, string sql)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.ExecuteAsync(sql);
    }

    private static async Task<Dictionary<string, long>> RowCountsAsync(ImporterDatabaseFixture database)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        var rows = await connection.QueryAsync<(string Name, long Rows)>(
            "SELECT t.name, SUM(p.rows) FROM sys.tables AS t INNER JOIN sys.partitions AS p ON p.object_id = t.object_id AND p.index_id IN (0, 1) GROUP BY t.name");
        return rows.ToDictionary(r => r.Name, r => r.Rows);
    }

    private async Task<string?> MarkerAsync() =>
        await ScalarAsync<string?>(databases.Target, "SELECT CAST(value AS nvarchar(200)) FROM sys.extended_properties WHERE class = 0 AND name = 'FridgeFork_CopyCatalogue'");

    private async Task AssertTargetUntouchedAsync()
    {
        var counts = await RowCountsAsync(databases.Target);
        foreach (var table in CatalogueCopyPlan.Copied)
        {
            counts[table.Name].ShouldBe(0, table.Name);
        }

        (await MarkerAsync()).ShouldBeNull();
    }

    private static Recipe NewRecipe(string slug, Origin origin, Guid? authorId, Product product)
    {
        var id = Guid.NewGuid();
        var lineId = Guid.NewGuid();
        var stepId = Guid.NewGuid();
        return new Recipe
        {
            Id = id,
            Slug = slug,
            Minutes = 30,
            BaseServings = 4,
            Origin = origin,
            AuthorId = authorId,
            Visibility = Visibility.Public,
            ContentSource = origin == Origin.User ? ContentSource.User : ContentSource.Kaggle,
            ExternalId = slug,
            CreatedAt = At,
            UpdatedAt = At,
            Translations =
            [
                new RecipeTranslation { RecipeId = id, Lang = Language.Bg, Title = slug, Status = TranslationStatus.Source, UpdatedAt = At },
                new RecipeTranslation { RecipeId = id, Lang = Language.En, Title = slug + " en", Status = TranslationStatus.Reviewed, UpdatedAt = At },
            ],
            Ingredients =
            [
                new RecipeIngredient
                {
                    Id = lineId, RecipeId = id, Position = 1, ProductId = product.Id, Quantity = Quantity.Of(2, Unit.Piece),
                    Translations = [new RecipeIngredientTranslation { RecipeIngredientId = lineId, Lang = Language.En, Note = "grated" }],
                },
            ],
            Steps =
            [
                new RecipeStep
                {
                    Id = stepId, RecipeId = id, Order = 1,
                    Translations = [new RecipeStepTranslation { RecipeStepId = stepId, Lang = Language.En, Text = "Mix." }],
                },
            ],
        };
    }

    private static RecipeNutrition Nutrition(Guid recipeId) => new()
    {
        RecipeId = recipeId,
        CalcVersion = 1,
        InputHash = [.. Enumerable.Repeat((byte)7, 32)],
        Status = NutritionStatus.High,
        EnergyKcal = 512.5m,
        BaseServings = 4,
        CalculatedAt = At,
        HiddenByAdmin = true,
        HiddenAt = At,
        HiddenBy = Admin,
        ReviewAcceptedAt = At,
        ReviewAcceptedBy = Admin,
    };

    /// <summary>One catalogue recipe (with staff identities on its rows), the recipes that must be left out, and rows in never-copied tables.</summary>
    private async Task SeedAsync()
    {
        await using var db = databases.Source.CreateDbContext();

        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = "cook@example.com", Email = "cook@example.com", CreatedAt = At };
        db.Users.Add(user);
        db.Users.Add(new ApplicationUser { Id = Admin, UserName = "admin@example.com", Email = "admin@example.com", CreatedAt = At });
        var batch = new ApprovalBatch { Id = Guid.NewGuid(), AdminId = Admin, CreatedAt = At, Langs = [Language.En], Count = 1 };
        db.ApprovalBatches.Add(batch);
        db.AuditLogs.Add(new AuditLog { ActorId = Admin, Action = "test", At = At });
        db.FeatureSwitches.Add(new FeatureSwitch { Key = "copy-test", Enabled = true, UpdatedAt = At });

        var source = new NutritionSource { Code = "fineli", Name = "Fineli", AttributionText = "Fineli", ImportedAt = At };
        db.NutritionSources.Add(source);
        await db.SaveChangesAsync(Token);

        var food = new FoodNutrition { Id = Guid.NewGuid(), SourceId = source.Id, SourceFoodId = "1", EnergyKcal = 20m, ImportedAt = At, UpdatedAt = At };
        food.Names.Add(new FoodNutritionName { Id = Guid.NewGuid(), Lang = Language.En, Name = "Tomato" });
        food.Portions.Add(new FoodPortion { Id = Guid.NewGuid(), Description = "1 piece", Unit = Unit.Piece, Amount = 1, GramWeight = 120 });
        db.FoodNutrition.Add(food);

        var product = new Product
        {
            Id = Guid.NewGuid(),
            ExternalId = "domat",
            Category = ProductCategory.Vegetables,
            Status = ProductStatus.Active,
            AllergensReviewedBy = Admin,
            AllergensReviewedAt = At,
            CreatedAt = At,
            UpdatedAt = At,
            Translations =
            [
                new ProductTranslation { Lang = Language.Bg, Name = "домат", Status = TranslationStatus.Source, UpdatedAt = At },
                new ProductTranslation { Lang = Language.Fi, Name = "tomaatti", Synonyms = ["tomaatit"], Status = TranslationStatus.Reviewed, UpdatedAt = At },
            ],
        };
        db.Products.Add(product);
        db.ProductNutritionProfiles.Add(new ProductNutritionProfile
        {
            ProductId = product.Id, FoodNutritionId = food.Id, MatchStatus = NutritionMatchStatus.Confirmed, ReviewedBy = Admin, ReviewedAt = At, UpdatedAt = At,
        });
        db.ProductUnitWeights.Add(new ProductUnitWeight { ProductId = product.Id, Unit = Unit.Piece, GramsPerUnit = 120, Status = UnitWeightStatus.Confirmed });
        db.Retailers.Add(new Retailer
        {
            Id = Guid.NewGuid(), Code = "test-shop", Name = "Shop", CountryCode = "BG", HomeUrl = "https://example.com",
            SearchUrlTemplate = "https://example.com/?q={q}", SearchLanguage = Language.Bg, CreatedAt = At, UpdatedAt = At,
        });

        var catalogue = NewRecipe("catalogue-soup", Origin.Catalogue, null, product);
        catalogue.DeletedAt = At;
        catalogue.DeletedBy = Admin;
        catalogue.ModerationNote = "staff note";
        catalogue.Translations[1].ReviewedBy = Admin;
        catalogue.Translations[1].ReviewedAt = At;
        catalogue.Translations[1].ApprovalBatchId = batch.Id;

        var authored = NewRecipe("authored", Origin.User, user.Id, product);
        var anonymised = NewRecipe("anonymised", Origin.User, null, product);
        var submitted = NewRecipe("submitted", Origin.Catalogue, null, product);
        db.Recipes.AddRange(catalogue, authored, anonymised, submitted);
        db.RecipeNutrition.AddRange(Nutrition(catalogue.Id), Nutrition(authored.Id), Nutrition(anonymised.Id), Nutrition(submitted.Id));
        db.UserRecipeSubmissions.Add(new UserRecipeSubmission { Id = Guid.NewGuid(), UserId = user.Id, RecipeId = submitted.Id, At = At });
        db.SavedRecipes.Add(new SavedRecipe { UserId = user.Id, RecipeId = catalogue.Id, SavedAt = At });
        await db.SaveChangesAsync(Token);
    }

    // ------------------------------------------------------------------ the copy

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_TakesOnlyTheCatalogue_EmptiesIdentities_AndKeepsIdsStatusesAndDates(bool snapshot)
    {
        if (snapshot)
        {
            await ExecuteAsync(databases.Source, "ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON");
        }

        try
        {
            var run = await CopyAsync();

            run.ExitCode.ShouldBe(0, run.All);
            run.Output.ShouldContain(snapshot ? "one snapshot transaction" : "snapshot isolation is off");
            (await MarkerAsync()).ShouldNotBeNull().ShouldStartWith("complete");

            var counts = await RowCountsAsync(databases.Target);
            var expected = new Dictionary<string, long>
            {
                ["NutritionSources"] = 1, ["FoodNutrition"] = 1, ["FoodNutritionNames"] = 1, ["FoodPortions"] = 1, ["Products"] = 1,
                ["ProductTranslations"] = 2, ["ProductNutritionProfiles"] = 1, ["ProductUnitWeights"] = 1, ["Retailers"] = 1,
                ["Recipes"] = 1, ["RecipeTranslations"] = 2, ["RecipeIngredients"] = 1, ["RecipeIngredientTranslations"] = 1,
                ["RecipeSteps"] = 1, ["RecipeStepTranslations"] = 1, ["RecipeNutrition"] = 1,
            };
            expected.Keys.ShouldBe(CatalogueCopyPlan.Copied.Select(c => c.Name), ignoreOrder: true);
            foreach (var (table, rows) in expected)
            {
                counts[table].ShouldBe(rows, table);
            }

            foreach (var table in CatalogueCopyPlan.NeverCopied.Where(t => t != "__EFMigrationsHistory"))
            {
                counts[table].ShouldBe(0, table);
            }

            foreach (var (table, column) in CatalogueCopyPlan.Emptied)
            {
                (await ScalarAsync<int>(databases.Target, $"SELECT COUNT(*) FROM [{table}] WHERE [{column}] IS NOT NULL")).ShouldBe(0, $"{table}.{column}");
            }

            await using var source = databases.Source.CreateDbContext();
            await using var target = databases.Target.CreateDbContext();
            var from = await source.Recipes.IgnoreQueryFilters().AsNoTracking()
                .Include(r => r.Translations).Include(r => r.Ingredients).Include(r => r.Steps)
                .SingleAsync(r => r.Slug == "catalogue-soup", Token);
            var to = await target.Recipes.IgnoreQueryFilters().AsNoTracking()
                .Include(r => r.Translations).Include(r => r.Ingredients).Include(r => r.Steps)
                .SingleAsync(Token);
            to.Id.ShouldBe(from.Id);
            to.CreatedAt.ShouldBe(from.CreatedAt);
            to.DeletedAt.ShouldBe(At);
            to.Ingredients.ShouldHaveSingleItem().Id.ShouldBe(from.Ingredients[0].Id);
            to.Steps.ShouldHaveSingleItem().Id.ShouldBe(from.Steps[0].Id);
            var english = to.Translations.Single(t => t.Lang == Language.En);
            english.Status.ShouldBe(TranslationStatus.Reviewed);
            english.ReviewedAt.ShouldBe(At);
            (await target.RecipeNutrition.AsNoTracking().SingleAsync(Token)).ReviewAcceptedAt.ShouldBe(At);
            (await target.Products.AsNoTracking().SingleAsync(Token)).AllergensReviewedAt.ShouldBe(At);

            // The source is only read.
            (await ScalarAsync<int>(databases.Source, "SELECT COUNT(*) FROM Recipes")).ShouldBe(4);
            (await ScalarAsync<int>(databases.Source, "SELECT COUNT(*) FROM Recipes WHERE DeletedBy IS NOT NULL")).ShouldBe(1);
        }
        finally
        {
            if (snapshot)
            {
                await ExecuteAsync(databases.Source, "ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION OFF");

                // A pooled connection keeps the SNAPSHOT isolation level of the copy (the CLI is one run per process).
                SqlConnection.ClearAllPools();
            }
        }
    }

    [Fact]
    public async Task DryRun_WritesNothing_NotEvenTheMarker()
    {
        var before = await RowCountsAsync(databases.Target);

        var run = await CopyAsync(dryRun: true);

        run.ExitCode.ShouldBe(0, run.All);
        run.Output.ShouldContain("Nothing was written");
        run.Output.ShouldContain("Recipes: 1 of 4 are copied");
        (await RowCountsAsync(databases.Target)).ShouldBe(before, ignoreOrder: true);
        await AssertTargetUntouchedAsync();
    }

    [Fact]
    public async Task ASecondRun_IsRefused_AndChangesNothing()
    {
        (await CopyAsync()).ExitCode.ShouldBe(0);
        var marker = await MarkerAsync();
        var before = await RowCountsAsync(databases.Target);

        foreach (var resume in new[] { false, true })
        {
            var again = await CopyAsync(resume: resume);

            again.ExitCode.ShouldBe(2, again.All);
            again.Error.ShouldContain("already filled");
        }

        (await MarkerAsync()).ShouldBe(marker);
        (await RowCountsAsync(databases.Target)).ShouldBe(before, ignoreOrder: true);
    }

    /// <summary>A real partial copy: a constraint in the target stops the load at <c>RecipeSteps</c>.</summary>
    private async Task LeaveAPartialCopyAsync()
    {
        await ExecuteAsync(databases.Target, "ALTER TABLE RecipeSteps ADD CONSTRAINT CK_qa_stop CHECK (1 = 0)");
        try
        {
            var failed = await CopyAsync();
            failed.ExitCode.ShouldBe(1, failed.All);
        }
        finally
        {
            await ExecuteAsync(databases.Target, "ALTER TABLE RecipeSteps DROP CONSTRAINT CK_qa_stop");
        }

        (await MarkerAsync()).ShouldNotBeNull().ShouldStartWith("in-progress");
        var counts = await RowCountsAsync(databases.Target);
        counts["Recipes"].ShouldBe(1);
        counts["RecipeSteps"].ShouldBe(0);
    }

    [Fact]
    public async Task APartialCopy_NeedsResume_AndResumeCompletesIt()
    {
        await LeaveAPartialCopyAsync();

        var without = await CopyAsync();
        without.ExitCode.ShouldBe(2, without.All);
        without.Error.ShouldContain("--resume");

        var resumed = await CopyAsync(resume: true);

        resumed.ExitCode.ShouldBe(0, resumed.All);
        resumed.Output.ShouldContain("rows already there and equal");
        (await MarkerAsync()).ShouldNotBeNull().ShouldStartWith("complete");
        var counts = await RowCountsAsync(databases.Target);
        counts["RecipeSteps"].ShouldBe(1);
        counts["RecipeStepTranslations"].ShouldBe(1);
        counts["RecipeNutrition"].ShouldBe(1);
    }

    [Fact]
    public async Task Resume_WhenALoadedTableDiffers_ExitsOne_AndDeletesNothing()
    {
        await LeaveAPartialCopyAsync();
        await ExecuteAsync(databases.Target, "UPDATE Products SET ExternalId = 'edited-in-the-target'");
        var before = await RowCountsAsync(databases.Target);

        var run = await CopyAsync(resume: true);

        run.ExitCode.ShouldBe(1, run.All);
        run.Error.ShouldContain("Products");
        run.Error.ShouldContain("never deletes");
        (await RowCountsAsync(databases.Target)).ShouldBe(before, ignoreOrder: true);
        (await ScalarAsync<string>(databases.Target, "SELECT ExternalId FROM Products")).ShouldBe("edited-in-the-target");
        (await MarkerAsync()).ShouldNotBeNull().ShouldStartWith("in-progress");
    }

    // ------------------------------------------------------------------ refusals

    [Fact]
    public async Task ANonEmptyTarget_IsRefused()
    {
        await using (var db = databases.Target.CreateDbContext())
        {
            db.Products.Add(new Product { Id = Guid.NewGuid(), ExternalId = "already-there", CreatedAt = At, UpdatedAt = At });
            await db.SaveChangesAsync(Token);
        }

        var run = await CopyAsync();

        run.ExitCode.ShouldBe(2, run.All);
        run.Error.ShouldContain("not empty");
        run.Error.ShouldContain("Products");
        (await RowCountsAsync(databases.Target))["Recipes"].ShouldBe(0);
        (await MarkerAsync()).ShouldBeNull();
    }

    [Fact]
    public async Task TheSameDatabaseAsSourceAndTarget_IsRefused()
    {
        var sameDatabase = new SqlConnectionStringBuilder(databases.Source.ConnectionString) { ApplicationName = "other" }.ConnectionString;

        var run = await CopyAsync(target: sameDatabase);

        run.ExitCode.ShouldBe(2, run.All);
        run.Error.ShouldContain("same database");
    }

    [Theory]
    [InlineData("target", true)]
    [InlineData("source", true)]
    [InlineData("target", false)]
    [InlineData("source", false)]
    public async Task AMigrationMismatch_IsRefused(string side, bool pending)
    {
        var database = side == "source" ? databases.Source : databases.Target;
        var last = await ScalarAsync<string>(database, "SELECT MAX(MigrationId) FROM __EFMigrationsHistory");
        var version = await ScalarAsync<string>(database, "SELECT MAX(ProductVersion) FROM __EFMigrationsHistory");
        const string Unknown = "29990101000000_NotInThisBuild";
        await ExecuteAsync(database, pending
            ? $"DELETE FROM __EFMigrationsHistory WHERE MigrationId = '{last}'"
            : $"INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ('{Unknown}', '{version}')");
        try
        {
            var run = await CopyAsync();

            run.ExitCode.ShouldBe(2, run.All);
            run.Error.ShouldContain($"the {side} has {(pending ? "pending migrations" : "migrations this build does not know")}");
            await AssertTargetUntouchedAsync();
        }
        finally
        {
            await ExecuteAsync(database, pending
                ? $"INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ('{last}', '{version}')"
                : $"DELETE FROM __EFMigrationsHistory WHERE MigrationId = '{Unknown}'");
        }
    }

    [Theory]
    [InlineData("source")]
    [InlineData("target")]
    public async Task AnUnclassifiedTable_IsRefused(string side)
    {
        var database = side == "source" ? databases.Source : databases.Target;
        await ExecuteAsync(database, "CREATE TABLE QaUnclassified (Id int NOT NULL PRIMARY KEY)");
        try
        {
            var run = await CopyAsync();

            run.ExitCode.ShouldBe(2, run.All);
            run.Error.ShouldContain("unclassified table(s): QaUnclassified");
            await AssertTargetUntouchedAsync();
        }
        finally
        {
            await ExecuteAsync(database, "DROP TABLE QaUnclassified");
        }
    }

    [Fact]
    public async Task ANewColumnThatMayNameAPerson_IsRefused()
    {
        await ExecuteAsync(databases.Source, "ALTER TABLE Products ADD QaCreatedBy nvarchar(50) NULL");
        try
        {
            var run = await CopyAsync();

            run.ExitCode.ShouldBe(2, run.All);
            run.Error.ShouldContain("Products.QaCreatedBy");
            await AssertTargetUntouchedAsync();
        }
        finally
        {
            await ExecuteAsync(databases.Source, "ALTER TABLE Products DROP COLUMN QaCreatedBy");
        }
    }

    // ------------------------------------------------------------------ secrets

    [Theory]
    [InlineData("Server=.;Database=x;User Id=qa;Password=Qa-S3cret!;Nonsense=1")] // not a valid key
    [InlineData("Password=Qa-S3cret!")] // no server or database
    public async Task AnInvalidTargetString_IsRefused_WithoutPrintingIt(string target)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = await CatalogueCopyCommand.RunAsync(databases.Source.ConnectionString, target, false, false, output, error, Token);

        exit.ShouldBe(2);
        (output.ToString() + error).ShouldNotContain("Qa-S3cret");
    }

    [Fact]
    public async Task AFailedLogin_DoesNotPrintThePassword()
    {
        var builder = new SqlConnectionStringBuilder(databases.Target.ConnectionString)
        {
            IntegratedSecurity = false,
            UserID = "qa_no_such_login",
            Password = "Qa-S3cret!",
        };

        var run = await CopyAsync(target: builder.ConnectionString);

        run.ExitCode.ShouldBe(1, run.All);
        run.Error.ShouldContain("copy-catalogue failed");
        run.All.ShouldNotContain("Qa-S3cret");
        await AssertTargetUntouchedAsync();
    }

    [Fact]
    public async Task NoTargetVariable_IsRefused()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = await CatalogueCopyCommand.RunAsync(databases.Source.ConnectionString, "  ", false, false, output, error, Token);

        exit.ShouldBe(2);
        error.ToString().ShouldContain(CatalogueCopyCommand.TargetVariable);
    }
}

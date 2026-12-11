using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Routing;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FridgeFork.Api.IntegrationTests.Allergens;

/// <summary>
/// Allergen persistence against SQL Server, with the runtime login: the product store and catalogue projection, the two
/// migrations, the account eraser, and the AI route top-up (<c>AddMissingRoutesAsync</c>).
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class AllergenPersistenceTests(SqlServerFixture database) : IAsyncLifetime
{
    private const string BeforeAllergens = "20261206100721_20261206_Ai_ModelManagement";
    private const string ProductMigration = "20261207142543_20261207_Allergens_Product";
    private const string DraftNoteMigration = "20261207143800_20261207_Allergens_DraftNote";
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DbContextOptions<FridgeForkDbContext> _options = null!;

    public async ValueTask InitializeAsync()
    {
        await database.ResetAsync(Token);
        var builder = new DbContextOptionsBuilder<FridgeForkDbContext>();
        builder.UseFridgeForkSqlServer(database.ApiConnectionString, enableRetryOnFailure: false);
        _options = builder.Options;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private FridgeForkDbContext Ctx() => new(_options);

    // ---------------------------------------------------------------- the product store and the catalogue projection

    private static readonly DateTime At = new(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc);

    private sealed class Factory(Func<AllergenAuditFacts, AuditEntry>? build = null)
    {
        public List<AllergenAuditFacts> Calls { get; } = [];

        public Func<AllergenAuditFacts, AuditEntry> Func => facts =>
        {
            Calls.Add(facts);
            return build?.Invoke(facts) ?? new AuditEntry(null, "products.allergens-reviewed", "Product", "t", "1.2.3.4", "{}");
        };
    }

    private static AllergenConfirmation Confirm(Guid id, Allergen allergens, Guid reviewer, bool requireDraft, Factory factory) =>
        new(id, allergens, reviewer, At, requireDraft, factory.Func);

    private async Task<int> AuditCountAsync()
    {
        await using var read = Ctx();
        return await read.AuditLogs.CountAsync(a => a.Action == "products.allergens-reviewed", Token);
    }

    [Fact]
    public async Task Store_ConfirmAsync_WritesAndReturnsTheRow_InOneCommitWithItsAuditRow()
    {
        Guid id;
        await using (var db = Ctx())
        {
            id = await AllergenSeed.AddProductAsync(db, "ffq:store", "бадем", "Almond", null, ClassificationStatus.Suggested, Allergen.Nuts | Allergen.Almond, "low", "nut");
        }

        var reviewer = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var factory = new Factory(_ => new AuditEntry(actor, "products.allergens-reviewed", "Product", id.ToString(), "203.0.113.9", "{\"k\":\"verbatim\"}"));
        AllergenConfirmResult result;
        await using (var db2 = Ctx())
        {
            result = await new ProductAllergenStore(db2).ConfirmAsync(
                Confirm(id, Allergen.Gluten | Allergen.Rye | Allergen.Nuts | Allergen.Macadamia, reviewer, requireDraft: true, factory), Token);
        }

        result.Outcome.ShouldBe(AllergenConfirmOutcome.Confirmed);
        result.StatusBefore.ShouldBe(ClassificationStatus.Suggested);
        result.AllergensBefore.ShouldBe(Allergen.Nuts | Allergen.Almond);
        result.After!.Status.ShouldBe(ClassificationStatus.Confirmed);
        result.After.Allergens.ShouldBe(Allergen.Gluten | Allergen.Rye | Allergen.Nuts | Allergen.Macadamia, "bit 37 round-trips through bigint");
        result.After.DraftConfidence.ShouldBe("low");
        result.After.ReviewedAt.ShouldBe(At);

        var call = factory.Calls.ShouldHaveSingleItem();
        call.AllergensBefore.ShouldBe(Allergen.Nuts | Allergen.Almond);
        call.StatusBefore.ShouldBe(ClassificationStatus.Suggested);
        call.AllergensAfter.ShouldBe(Allergen.Gluten | Allergen.Rye | Allergen.Nuts | Allergen.Macadamia);
        call.DraftConfidence.ShouldBe("low");

        await using var read = Ctx();
        var audit = await read.AuditLogs.AsNoTracking().SingleAsync(a => a.Action == "products.allergens-reviewed", Token);
        audit.ActorId.ShouldBe(actor);
        audit.TargetType.ShouldBe("Product");
        audit.TargetId.ShouldBe(id.ToString());
        audit.Ip.ShouldBe("203.0.113.9");
        audit.DetailsJson.ShouldBe("{\"k\":\"verbatim\"}");
        audit.At.ShouldBe(At);
        var product = await read.Products.AsNoTracking().SingleAsync(p => p.Id == id, Token);
        product.UpdatedAt.ShouldBe(At);
        product.AllergensReviewedBy.ShouldBe(reviewer);
    }

    [Fact]
    public async Task Store_ConfirmAsync_UnknownProduct_IsNotFound_NoFactoryCall_NoAudit()
    {
        var factory = new Factory();
        await using var db = Ctx();

        var result = await new ProductAllergenStore(db).ConfirmAsync(Confirm(Guid.NewGuid(), Allergen.Milk, Guid.NewGuid(), requireDraft: true, factory), Token);

        result.Outcome.ShouldBe(AllergenConfirmOutcome.NotFound);
        result.AllergensBefore.ShouldBe(Allergen.None);
        result.StatusBefore.ShouldBe(ClassificationStatus.Unclassified);
        result.After.ShouldBeNull();
        factory.Calls.ShouldBeEmpty();
        (await AuditCountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task Store_ConfirmAsync_RequireDraft_OnUnclassified_IsNotDrafted_ProductUnchanged_NoAuditRow()
    {
        Guid id;
        await using (var db = Ctx())
        {
            id = await AllergenSeed.AddProductAsync(db, "ffq:undrafted", "u");
        }

        var factory = new Factory();
        AllergenConfirmResult result;
        await using (var db = Ctx())
        {
            result = await new ProductAllergenStore(db).ConfirmAsync(Confirm(id, Allergen.Milk, Guid.NewGuid(), requireDraft: true, factory), Token);
        }

        result.Outcome.ShouldBe(AllergenConfirmOutcome.NotDrafted);
        result.StatusBefore.ShouldBe(ClassificationStatus.Unclassified);
        result.AllergensBefore.ShouldBe(Allergen.None);
        result.After.ShouldBeNull();
        factory.Calls.ShouldBeEmpty();
        (await AuditCountAsync()).ShouldBe(0);
        await using var read = Ctx();
        var product = await read.Products.AsNoTracking().SingleAsync(p => p.Id == id, Token);
        product.AllergenStatus.ShouldBe(ClassificationStatus.Unclassified);
        product.Allergens.ShouldBe(Allergen.None);
        product.AllergensReviewedAt.ShouldBeNull();
        product.AllergensReviewedBy.ShouldBeNull();
    }

    [Theory]
    [InlineData(ClassificationStatus.Suggested)]
    [InlineData(ClassificationStatus.Confirmed)]
    public async Task Store_ConfirmAsync_RequireDraft_OnDraftedOrConfirmed_Proceeds(ClassificationStatus status)
    {
        Guid id;
        await using (var db = Ctx())
        {
            id = await AllergenSeed.AddProductAsync(db, "ffq:drafted", "d", status: status, allergens: Allergen.Fish, confidence: "high");
        }

        var factory = new Factory();
        AllergenConfirmResult result;
        await using (var db = Ctx())
        {
            result = await new ProductAllergenStore(db).ConfirmAsync(Confirm(id, Allergen.Eggs, Guid.NewGuid(), requireDraft: true, factory), Token);
        }

        result.Outcome.ShouldBe(AllergenConfirmOutcome.Confirmed);
        result.StatusBefore.ShouldBe(status);
        factory.Calls.ShouldHaveSingleItem().StatusBefore.ShouldBe(status);
        (await AuditCountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Store_ConfirmAsync_RequireDraftFalse_OnUnclassified_Confirms_WithOneAuditRow()
    {
        Guid id;
        await using (var db = Ctx())
        {
            id = await AllergenSeed.AddProductAsync(db, "ffq:single", "s");
        }

        var factory = new Factory();
        AllergenConfirmResult result;
        await using (var db = Ctx())
        {
            result = await new ProductAllergenStore(db).ConfirmAsync(Confirm(id, Allergen.None, Guid.NewGuid(), requireDraft: false, factory), Token);
        }

        result.Outcome.ShouldBe(AllergenConfirmOutcome.Confirmed);
        result.StatusBefore.ShouldBe(ClassificationStatus.Unclassified);
        result.After!.Status.ShouldBe(ClassificationStatus.Confirmed);
        factory.Calls.ShouldHaveSingleItem().StatusBefore.ShouldBe(ClassificationStatus.Unclassified);
        (await AuditCountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Store_ConfirmAsync_ThrowingFactory_SavesNothing_AndPropagates()
    {
        Guid id;
        await using (var db = Ctx())
        {
            id = await AllergenSeed.AddProductAsync(db, "ffq:boom", "b", status: ClassificationStatus.Suggested, allergens: Allergen.Fish);
        }

        var factory = new Factory(_ => throw new InvalidOperationException("boom"));
        await using (var db = Ctx())
        {
            await Should.ThrowAsync<InvalidOperationException>(() =>
                new ProductAllergenStore(db).ConfirmAsync(Confirm(id, Allergen.Milk, Guid.NewGuid(), requireDraft: true, factory), Token));
        }

        (await AuditCountAsync()).ShouldBe(0);
        await using var read = Ctx();
        var product = await read.Products.AsNoTracking().SingleAsync(p => p.Id == id, Token);
        product.AllergenStatus.ShouldBe(ClassificationStatus.Suggested);
        product.Allergens.ShouldBe(Allergen.Fish);
    }

    [Fact]
    public async Task Reader_ProjectsOnlyConfirmedAllergens_NeverTheDraft()
    {
        Guid draft, confirmed, none;
        await using (var db = Ctx())
        {
            draft = await AllergenSeed.AddProductAsync(db, "ffq:d", "d", status: ClassificationStatus.Suggested, allergens: Allergen.Fish, confidence: "high");
            confirmed = await AllergenSeed.AddProductAsync(db, "ffq:c", "c", status: ClassificationStatus.Confirmed, allergens: Allergen.Macadamia | Allergen.Nuts);
            none = await AllergenSeed.AddProductAsync(db, "ffq:n", "n");
        }

        await using var read = Ctx();
        var snapshot = await new CatalogueReader(read).ReadAllAsync(Token);

        CatalogueProductRow Row(Guid id) => snapshot.Products.Single(p => p.Id == id);
        Row(draft).Allergens.ShouldBe(Allergen.None);
        Row(draft).IsAllergenConfirmed.ShouldBeFalse();
        Row(confirmed).Allergens.ShouldBe(Allergen.Macadamia | Allergen.Nuts);
        Row(confirmed).IsAllergenConfirmed.ShouldBeTrue();
        Row(none).Allergens.ShouldBe(Allergen.None);
        Row(none).IsAllergenConfirmed.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- migrations

    [Fact]
    public async Task TheTwoMigrations_AreInOrder_AfterTheAiModelManagementStep()
    {
        await using var db = Ctx();
        var migrations = db.Database.GetMigrations().ToList();

        migrations.IndexOf(ProductMigration).ShouldBe(migrations.IndexOf(BeforeAllergens) + 1);
        migrations.IndexOf(DraftNoteMigration).ShouldBe(migrations.IndexOf(ProductMigration) + 1);
    }

    [Fact]
    public async Task Migrations_AddTheColumns_WithDefaults_ToExistingRows_AndTheRightLengths()
    {
        var name = "FridgeFork_Tests_Allergen_" + Guid.NewGuid().ToString("N")[..8];
        var master = new SqlConnectionStringBuilder(database.ConnectionString) { InitialCatalog = "master" }.ConnectionString;
        var scratch = new SqlConnectionStringBuilder(database.ConnectionString) { InitialCatalog = name }.ConnectionString;
        await ExecuteAsync(master, $"CREATE DATABASE [{name}] COLLATE {SqlServerFixture.Collation};");
        try
        {
            var builder = new DbContextOptionsBuilder<FridgeForkDbContext>();
            builder.UseFridgeForkSqlServer(scratch, enableRetryOnFailure: false);
            await using (var db = new FridgeForkDbContext(builder.Options))
            {
                var migrator = ((IInfrastructure<IServiceProvider>)db.Database).GetService<IMigrator>();
                await migrator.MigrateAsync(BeforeAllergens, Token);
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO [Products] ([Id], [Category], [IsPantryStaple], [Status], [DietTraits], [DietStatus], [CreatedAt], [UpdatedAt]) " +
                    "VALUES (NEWID(), 1, 0, 0, 0, 0, SYSUTCDATETIME(), SYSUTCDATETIME());",
                    Token);

                await migrator.MigrateAsync(ProductMigration, Token);
                (await ScalarAsync(scratch, "SELECT CAST([Allergens] AS bigint) FROM [Products]")).ShouldBe(0L);
                (await ScalarAsync(scratch, "SELECT COUNT(*) FROM [Products] WHERE [AllergenStatus] = N'Unclassified'")).ShouldBe(1L, "existing rows start Unclassified");
                (await ScalarAsync(scratch, "SELECT COUNT(*) FROM [Products] WHERE [AllergensReviewedAt] IS NULL AND [AllergensReviewedBy] IS NULL")).ShouldBe(1L);

                await migrator.MigrateAsync(DraftNoteMigration, Token);
                (await ScalarAsync(scratch, "SELECT COUNT(*) FROM [Products] WHERE [AllergenDraftConfidence] IS NULL AND [AllergenDraftReason] IS NULL")).ShouldBe(1L);
            }

            (await ScalarAsync(scratch, ColumnInfo("Allergens", "data_type = 'bigint' AND is_nullable = 'NO'"))).ShouldBe(1L);
            (await ScalarAsync(scratch, ColumnInfo("AllergenDraftConfidence", "data_type = 'nvarchar' AND character_maximum_length = 8 AND is_nullable = 'YES'"))).ShouldBe(1L);
            (await ScalarAsync(scratch, ColumnInfo("AllergenDraftReason", "data_type = 'nvarchar' AND character_maximum_length = 200 AND is_nullable = 'YES'"))).ShouldBe(1L);
            (await ScalarAsync(scratch, ColumnInfo("AllergensReviewedBy", "data_type = 'uniqueidentifier' AND is_nullable = 'YES'"))).ShouldBe(1L);
            (await ScalarAsync(scratch, ColumnInfo("AllergensReviewedAt", "data_type = 'datetime2' AND is_nullable = 'YES'"))).ShouldBe(1L);
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await ExecuteAsync(master, $"IF DB_ID(N'{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END;");
        }
    }

    private static string ColumnInfo(string column, string condition) =>
        $"SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Products' AND COLUMN_NAME = '{column}' AND {condition.Replace("data_type", "DATA_TYPE").Replace("is_nullable", "IS_NULLABLE").Replace("character_maximum_length", "CHARACTER_MAXIMUM_LENGTH")}";

    [Fact]
    public async Task EveryAllergenBit_RoundTripsThroughTheBigintColumn()
    {
        Guid id;
        await using (var db = Ctx())
        {
            id = await AllergenSeed.AddProductAsync(db, "ffq:all", "all", status: ClassificationStatus.Confirmed, allergens: AllergenMasks.All);
        }

        await using var read = Ctx();
        (await read.Products.AsNoTracking().SingleAsync(p => p.Id == id, Token)).Allergens.ShouldBe(AllergenMasks.All);
    }

    // ---------------------------------------------------------------- the eraser

    [Fact]
    public async Task Eraser_ClearsTheReviewerId_OnlyForThatUser_AndKeepsTheReview()
    {
        var gone = Guid.NewGuid();
        var other = Guid.NewGuid();
        Guid reviewedByGone, reviewedByOther;
        await using (var db = Ctx())
        {
            reviewedByGone = await AllergenSeed.AddProductAsync(db, "ffq:g", "g");
            reviewedByOther = await AllergenSeed.AddProductAsync(db, "ffq:o", "o");
            (await db.Products.SingleAsync(p => p.Id == reviewedByGone, Token)).ConfirmAllergens(Allergen.Eggs, gone, DateTime.UtcNow);
            (await db.Products.SingleAsync(p => p.Id == reviewedByOther, Token)).ConfirmAllergens(Allergen.Milk, other, DateTime.UtcNow);
            await db.SaveChangesAsync(Token);
        }

        await using (var db = Ctx())
        {
            await new UserContentEraser(db).EraseUserContentAsync(gone, Token);
        }

        await using var read = Ctx();
        var g = await read.Products.AsNoTracking().SingleAsync(p => p.Id == reviewedByGone, Token);
        var o = await read.Products.AsNoTracking().SingleAsync(p => p.Id == reviewedByOther, Token);
        g.AllergensReviewedBy.ShouldBeNull();
        g.AllergenStatus.ShouldBe(ClassificationStatus.Confirmed);
        g.Allergens.ShouldBe(Allergen.Eggs);
        g.AllergensReviewedAt.ShouldNotBeNull();
        o.AllergensReviewedBy.ShouldBe(other);
    }

    // ---------------------------------------------------------------- AiConfigStore.AddMissingRoutesAsync

    private static AiConfigSnapshot Seed() => AiConfigSeeder.Build(new OpenRouterOptions(), Now);

    private async Task<IReadOnlyList<AiFeatureRouteConfig>> SeedThenDropAllergenRouteAsync()
    {
        await using (var db = Ctx())
        {
            (await new AiConfigStore(db, TimeProvider.System).SeedIfEmptyAsync(Seed(), Token)).ShouldBeTrue();
        }

        await using (var db = Ctx())
        {
            (await db.AiFeatureRoutes.Where(r => r.FeatureKey == AiFeatureKeys.DraftProductAllergens).ExecuteDeleteAsync(Token)).ShouldBe(1);
        }

        await using var read = Ctx();
        var snapshot = (await new AiConfigStore(read, TimeProvider.System).LoadAsync(Token))!;
        var missing = AiConfigSeeder.MissingRoutes(new OpenRouterOptions(), snapshot, Now);
        missing.Select(r => r.FeatureKey).ShouldBe([AiFeatureKeys.DraftProductAllergens]);
        return missing;
    }

    private async Task<long> VersionAsync()
    {
        await using var db = Ctx();
        return (await new AiConfigStore(db, TimeProvider.System).GetConfigVersionAsync(Token))!.Value;
    }

    [Fact]
    public async Task AddMissingRoutes_InsertsOnce_ThenZero_BumpsTheVersionOnce_AndWritesOneAuditRow()
    {
        var missing = await SeedThenDropAllergenRouteAsync();
        var before = await VersionAsync();

        int first, second;
        await using (var db = Ctx())
        {
            first = await new AiConfigStore(db, TimeProvider.System).AddMissingRoutesAsync(missing, Token);
        }

        var afterFirst = await VersionAsync();
        await using (var db = Ctx())
        {
            second = await new AiConfigStore(db, TimeProvider.System).AddMissingRoutesAsync(missing, Token);
        }

        first.ShouldBe(1);
        second.ShouldBe(0);
        afterFirst.ShouldBe(before + 1);
        (await VersionAsync()).ShouldBe(afterFirst, "an insert-nothing call does not bump the version");
        await using var read = Ctx();
        (await read.AuditLogs.CountAsync(a => a.Action == "ai.config.routes-added", Token)).ShouldBe(1);
        (await read.AiFeatureRoutes.CountAsync(r => r.FeatureKey == AiFeatureKeys.DraftProductAllergens, Token)).ShouldBe(1);
    }

    [Fact]
    public async Task AddMissingRoutes_NeverModifiesAnExistingRoute()
    {
        var missing = await SeedThenDropAllergenRouteAsync();
        await using (var db = Ctx())
        {
            await db.AiFeatureRoutes.Where(r => r.FeatureKey == AiFeatureKeys.TranslateRecipes)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.MaxOutputTokens, 4321), Token);
        }

        var existing = Seed().Routes.Single(r => r.FeatureKey == AiFeatureKeys.TranslateRecipes) with { MaxOutputTokens = 1 };
        await using (var db = Ctx())
        {
            (await new AiConfigStore(db, TimeProvider.System).AddMissingRoutesAsync([existing, .. missing], Token)).ShouldBe(1);
        }

        await using var read = Ctx();
        (await read.AiFeatureRoutes.SingleAsync(r => r.FeatureKey == AiFeatureKeys.TranslateRecipes, Token)).MaxOutputTokens.ShouldBe(4321);
    }

    [Fact]
    public async Task AddMissingRoutes_ConcurrentCalls_InsertTheRouteExactlyOnce()
    {
        var missing = await SeedThenDropAllergenRouteAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            await using var db = Ctx();
            return await new AiConfigStore(db, TimeProvider.System).AddMissingRoutesAsync(missing, Token);
        }));

        results.Sum().ShouldBe(1);
        await using var read = Ctx();
        (await read.AiFeatureRoutes.CountAsync(r => r.FeatureKey == AiFeatureKeys.DraftProductAllergens, Token)).ShouldBe(1);
    }

    [Fact]
    public async Task AddMissingRoutes_SkipsARouteWithAnUnknownModel_AndStillInsertsTheOtherMissingRoute()
    {
        var missing = await SeedThenDropAllergenRouteAsync();
        await using (var db = Ctx())
        {
            await db.AiFeatureRoutes.Where(r => r.FeatureKey == AiFeatureKeys.TranslateRecipes).ExecuteDeleteAsync(Token);
        }

        var bad = Seed().Routes.Single(r => r.FeatureKey == AiFeatureKeys.TranslateRecipes) with { PrimaryModelId = Guid.NewGuid() };

        int inserted;
        await using (var db = Ctx())
        {
            inserted = await new AiConfigStore(db, TimeProvider.System).AddMissingRoutesAsync([bad, .. missing], Token);
        }

        inserted.ShouldBe(1);
        await using var read = Ctx();
        (await read.AiFeatureRoutes.CountAsync(r => r.FeatureKey == AiFeatureKeys.DraftProductAllergens, Token)).ShouldBe(1);
        (await read.AiFeatureRoutes.CountAsync(r => r.FeatureKey == AiFeatureKeys.TranslateRecipes, Token)).ShouldBe(0);
    }

    [Fact]
    public async Task AddMissingRoutes_OnAnUnseededDatabase_ReturnsZero_AndWritesNothing()
    {
        var snapshot = Seed();
        var routes = snapshot.Routes.Where(r => r.FeatureKey == AiFeatureKeys.DraftProductAllergens).ToArray();

        int inserted;
        await using (var db = Ctx())
        {
            inserted = await new AiConfigStore(db, TimeProvider.System).AddMissingRoutesAsync(routes, Token);
        }

        inserted.ShouldBe(0);
        await using var read = Ctx();
        (await read.AiFeatureRoutes.CountAsync(Token)).ShouldBe(0);
        (await read.AuditLogs.CountAsync(a => a.Action == "ai.config.routes-added", Token)).ShouldBe(0);
    }

    // ---------------------------------------------------------------- helpers

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Token);
    }

    private static async Task<long> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(Token));
    }
}

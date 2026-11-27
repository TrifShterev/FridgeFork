using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FridgeFork.Api.IntegrationTests.Database;

/// <summary>
/// The S1 migration (<c>SnapFridgeS1_PremiumAndFridgeFields</c>): it seeds the Premium Identity role on a clean database,
/// and on a database that already holds fridge rows it backfills <c>AddedAt</c> from <c>UpdatedAt</c> and gives every row
/// the source <c>Manual</c>. The backfill runs on a throwaway database migrated up to the step before S1.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class PremiumMigrationTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string S1Migration = "20261112142847_SnapFridgeS1_PremiumAndFridgeFields";
    private const string S2Migration = "20261112180425_SnapFridgeS2_FridgeScans";

    [Fact]
    public async Task ACleanDatabase_MigratedFromScratch_HasThePremiumRoleExactlyOnce()
    {
        // The role is data: Respawn clears it between tests, so the clean-database case gets its own empty database.
        var databaseName = "FridgeFork_Tests_Clean_" + Guid.NewGuid().ToString("N")[..8];
        var master = new SqlConnectionStringBuilder(Database.ConnectionString) { InitialCatalog = "master" }.ConnectionString;
        var scratch = new SqlConnectionStringBuilder(Database.ConnectionString) { InitialCatalog = databaseName }.ConnectionString;
        await ExecuteAsync(master, $"CREATE DATABASE [{databaseName}] COLLATE {SqlServerFixture.Collation};");

        try
        {
            var builder = new DbContextOptionsBuilder<FridgeForkDbContext>();
            builder.UseFridgeForkSqlServer(scratch, enableRetryOnFailure: false);
            await using (var db = new FridgeForkDbContext(builder.Options))
            {
                await db.Database.MigrateAsync(Token);
            }

            var count = await ScalarAsync(scratch, "SELECT COUNT(*) FROM [AspNetRoles] WHERE [NormalizedName] = N'PREMIUM';");
            count.ShouldBe(1);
        }
        finally
        {
            await DropAsync(master, databaseName);
        }
    }

    private static async Task DropAsync(string master, string databaseName)
    {
        SqlConnection.ClearAllPools();
        await ExecuteAsync(
            master,
            $"IF DB_ID(N'{databaseName}') IS NOT NULL BEGIN ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]; END;");
    }

    [Fact]
    public async Task TheS1Migration_FollowsTheRecipeImageStep_AndTheS2MigrationFollowsIt()
    {
        // Ordering only: S1 sits right after the recipe image step, and S2 right after S1. Later migrations
        // (for example the plan-limits and user-deletion step) are deliberately not pinned here.
        await using var db = Database.CreateDbContext();
        var migrations = db.Database.GetMigrations().ToList();
        var s1 = migrations.IndexOf(S1Migration);
        var s2 = migrations.IndexOf(S2Migration);

        s1.ShouldBeGreaterThan(0);
        migrations[s1 - 1].ShouldBe("20261107101248_20261107_RecipeImageSearch");
        s2.ShouldBe(s1 + 1, "S2 follows S1 directly");
    }

    [Fact]
    public async Task S1_BackfillsAddedAtFromUpdatedAt_AndSourceManual_OnExistingRows_AndSeedsPremium()
    {
        await StartAsync();
        var databaseName = "FridgeFork_Tests_S1_" + Guid.NewGuid().ToString("N")[..8];
        var master = new SqlConnectionStringBuilder(Database.ConnectionString) { InitialCatalog = "master" }.ConnectionString;
        var scratch = new SqlConnectionStringBuilder(Database.ConnectionString) { InitialCatalog = databaseName }.ConnectionString;
        await ExecuteAsync(master, $"CREATE DATABASE [{databaseName}] COLLATE {SqlServerFixture.Collation};");

        try
        {
            var builder = new DbContextOptionsBuilder<FridgeForkDbContext>();
            builder.UseFridgeForkSqlServer(scratch, enableRetryOnFailure: false);
            var options = builder.Options;

            // Up to the step before S1: the fridge has no AddedAt, Source or ExpiresOn yet.
            await using (var db = new FridgeForkDbContext(options))
            {
                var all = db.Database.GetMigrations().ToList();
                var before = all[all.IndexOf(S1Migration) - 1];
                await ((IInfrastructure<IServiceProvider>)db.Database).GetService<IMigrator>().MigrateAsync(before, Token);

                // Foreign keys are not what this test is about; the row is a plain pre-S1 fridge row.
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE [UserFridgeItems] NOCHECK CONSTRAINT ALL;", Token);
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO [UserFridgeItems] ([UserId], [ProductId], [Amount], [AmountMax], [Unit], [UpdatedAt]) " +
                    "VALUES ('11111111-1111-1111-1111-111111111111', '22222222-2222-2222-2222-222222222222', 250, NULL, 10, '2026-10-01T10:30:00');",
                    Token);
            }

            // The S1 migration itself.
            await using (var db = new FridgeForkDbContext(options))
            {
                // Only up to S1: later migrations (ExtraFridges drops an item whose user row does not exist) are not this test's subject.
                await ((IInfrastructure<IServiceProvider>)db.Database).GetService<IMigrator>().MigrateAsync(S1Migration, Token);
            }

            var row = await ReadRowAsync(scratch);
            row.AddedAt.ShouldBe(new DateTime(2026, 10, 1, 10, 30, 0));
            row.UpdatedAt.ShouldBe(row.AddedAt, "AddedAt was backfilled from UpdatedAt");
            row.Source.ShouldBe("Manual");
            row.ExpiresOn.ShouldBeNull();

            var premium = await ScalarAsync(scratch, "SELECT COUNT(*) FROM [AspNetRoles] WHERE [NormalizedName] = N'PREMIUM';");
            premium.ShouldBe(1);
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await ExecuteAsync(
                master,
                $"IF DB_ID(N'{databaseName}') IS NOT NULL BEGIN ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]; END;");
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<int> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }

    private sealed record FridgeRow(DateTime AddedAt, DateTime UpdatedAt, string Source, DateOnly? ExpiresOn);

    private static async Task<FridgeRow> ReadRowAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT [AddedAt], [UpdatedAt], [Source], [ExpiresOn] FROM [UserFridgeItems];";
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        (await reader.ReadAsync(TestContext.Current.CancellationToken)).ShouldBeTrue();
        return new FridgeRow(
            reader.GetDateTime(0),
            reader.GetDateTime(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : DateOnly.FromDateTime(reader.GetDateTime(3)));
    }
}

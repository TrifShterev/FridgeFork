using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FridgeFork.Api.IntegrationTests.Database;

/// <summary>
/// The <c>ExtraFridges</c> and <c>DropProductLists</c> migrations on a throwaway database migrated up to the step before:
/// every user (a soft-deleted one too) gets one main, active fridge; items move into their user's main fridge; an orphan
/// item is dropped; the drop of the product list tables refuses to run over data; Down for both keeps the main fridge's items.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class ExtraFridgesMigrationTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string ExtraFridges = "20261118094045_ExtraFridges";
    private const string DropProductLists = "20261118094101_DropProductLists";

    private static readonly Guid Alice = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Deleted = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly Guid Orphan = Guid.Parse("aaaaaaaa-0000-0000-0000-0000000000ff");
    private static readonly Guid Tomato = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");
    private static readonly Guid Milk = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed record Scratch(string Master, string Name, string ConnectionString, DbContextOptions<FridgeForkDbContext> Options);

    private async Task<Scratch> CreateAsync()
    {
        await StartAsync();
        var name = "FridgeFork_Tests_XF_" + Guid.NewGuid().ToString("N")[..8];
        var master = new SqlConnectionStringBuilder(Database.ConnectionString) { InitialCatalog = "master" }.ConnectionString;
        var scratch = new SqlConnectionStringBuilder(Database.ConnectionString) { InitialCatalog = name }.ConnectionString;
        await ExecuteAsync(master, $"CREATE DATABASE [{name}] COLLATE {SqlServerFixture.Collation};");
        var builder = new DbContextOptionsBuilder<FridgeForkDbContext>();
        builder.UseFridgeForkSqlServer(scratch, enableRetryOnFailure: false);
        return new Scratch(master, name, scratch, builder.Options);
    }

    private static async Task DropAsync(Scratch scratch)
    {
        SqlConnection.ClearAllPools();
        await ExecuteAsync(
            scratch.Master,
            $"IF DB_ID(N'{scratch.Name}') IS NOT NULL BEGIN ALTER DATABASE [{scratch.Name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{scratch.Name}]; END;");
    }

    private static async Task MigrateToAsync(Scratch scratch, string target)
    {
        await using var db = new FridgeForkDbContext(scratch.Options);
        await ((IInfrastructure<IServiceProvider>)db.Database).GetService<IMigrator>().MigrateAsync(target, Token);
    }

    private static async Task<string> BeforeAsync(Scratch scratch, string migration)
    {
        await using var db = new FridgeForkDbContext(scratch.Options);
        var all = db.Database.GetMigrations().ToList();
        return all[all.IndexOf(migration) - 1];
    }

    /// <summary>Inserts a user with a value for every NOT NULL column that has no default, whatever the Identity columns are.</summary>
    private static Task InsertUserAsync(string connectionString, Guid id, bool softDeleted) =>
        ExecuteAsync(connectionString, $$"""
            DECLARE @cols nvarchar(max) = N'', @vals nvarchar(max) = N'';
            SELECT @cols += N',' + QUOTENAME(c.name),
                   @vals += N',' + CASE
                       WHEN c.name = N'Id' THEN N'''{{id}}'''
                       WHEN c.name = N'DeletedAt' THEN N'SYSUTCDATETIME()'
                       WHEN t.name = N'uniqueidentifier' THEN N'NEWID()'
                       WHEN t.name IN (N'bit', N'int', N'bigint', N'smallint', N'tinyint') THEN N'0'
                       WHEN t.name IN (N'datetime2', N'datetime', N'datetimeoffset') THEN N'SYSUTCDATETIME()'
                       WHEN t.name = N'date' THEN N'SYSUTCDATETIME()'
                       ELSE N'''u' + REPLACE(CAST(NEWID() AS nvarchar(36)), N'-', N'') + N'''' END
            FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
            WHERE c.object_id = OBJECT_ID(N'AspNetUsers') AND c.is_computed = 0 AND c.is_identity = 0
              AND (c.name = N'Id' OR (c.is_nullable = 0 AND c.default_object_id = 0)
                   OR (c.name = N'DeletedAt' AND {{(softDeleted ? 1 : 0)}} = 1));
            DECLARE @sql nvarchar(max) = N'INSERT INTO AspNetUsers (' + STUFF(@cols, 1, 1, N'') + N') VALUES (' + STUFF(@vals, 1, 1, N'') + N')';
            EXEC sp_executesql @sql;
            """);

    private static Task InsertItemAsync(string connectionString, string userColumnOrFridge, Guid owner, Guid product, DateTime addedAt) =>
        ExecuteAsync(connectionString, $"""
            ALTER TABLE UserFridgeItems NOCHECK CONSTRAINT ALL;
            INSERT INTO UserFridgeItems ([{userColumnOrFridge}], [ProductId], [Amount], [AmountMax], [Unit], [UpdatedAt], [AddedAt], [Source])
            VALUES ('{owner}', '{product}', 250, NULL, 10, '{addedAt:yyyy-MM-ddTHH:mm:ss}', '{addedAt:yyyy-MM-ddTHH:mm:ss}', 'Manual');
            """);

    [Fact]
    public async Task Up_GivesEveryUserOneMainActiveFridge_MovesItemsIn_AndDropsAnOrphan()
    {
        var scratch = await CreateAsync();
        try
        {
            await MigrateToAsync(scratch, await BeforeAsync(scratch, ExtraFridges));
            await InsertUserAsync(scratch.ConnectionString, Alice, softDeleted: false);
            await InsertUserAsync(scratch.ConnectionString, Deleted, softDeleted: true);
            await InsertItemAsync(scratch.ConnectionString, "UserId", Alice, Tomato, new DateTime(2026, 10, 1, 8, 0, 0));
            await InsertItemAsync(scratch.ConnectionString, "UserId", Alice, Milk, new DateTime(2026, 10, 2, 8, 0, 0));
            await InsertItemAsync(scratch.ConnectionString, "UserId", Orphan, Tomato, new DateTime(2026, 10, 3, 8, 0, 0));

            await MigrateToAsync(scratch, ExtraFridges);

            (await ScalarAsync(scratch.ConnectionString, "SELECT COUNT(*) FROM Fridges WHERE IsMain = 1 AND IsActive = 1 AND Name IS NULL AND HiddenAt IS NULL"))
                .ShouldBe(2, "one main, active fridge for each user, the soft-deleted one included");
            (await ScalarAsync(scratch.ConnectionString, $"SELECT COUNT(*) FROM Fridges WHERE UserId = '{Deleted}'")).ShouldBe(1);
            (await ScalarAsync(scratch.ConnectionString, $"SELECT COUNT(*) FROM UserFridgeItems i JOIN Fridges f ON f.Id = i.FridgeId WHERE f.UserId = '{Alice}' AND f.IsMain = 1"))
                .ShouldBe(2);
            (await ScalarAsync(scratch.ConnectionString, "SELECT COUNT(*) FROM UserFridgeItems")).ShouldBe(2, "the orphan item is dropped");
            (await ScalarAsync(scratch.ConnectionString, $"SELECT COUNT(*) FROM Fridges WHERE UserId = '{Alice}' AND CreatedAt = '2026-10-01T08:00:00'"))
                .ShouldBe(1, "the main fridge dates from the user's oldest item");
        }
        finally
        {
            await DropAsync(scratch);
        }
    }

    [Fact]
    public async Task DropProductLists_RefusesToRunWhenAListItemExists_AndDropsTheTablesWhenEmpty()
    {
        var scratch = await CreateAsync();
        try
        {
            await MigrateToAsync(scratch, ExtraFridges);
            await ExecuteAsync(scratch.ConnectionString, """
                ALTER TABLE ProductLists NOCHECK CONSTRAINT ALL;
                ALTER TABLE ProductListItems NOCHECK CONSTRAINT ALL;
                INSERT INTO ProductLists (Id, UserId, Name, CreatedAt, UpdatedAt) VALUES (NEWID(), NEWID(), N'x', SYSUTCDATETIME(), SYSUTCDATETIME());
                """);
            var listId = await ScalarGuidAsync(scratch.ConnectionString, "SELECT TOP 1 Id FROM ProductLists");
            await ExecuteAsync(scratch.ConnectionString, $"INSERT INTO ProductListItems ([ProductListId], [ProductId], [Unit]) VALUES ('{listId}', NEWID(), 'piece')");

            var refused = await Should.ThrowAsync<Exception>(() => MigrateToAsync(scratch, DropProductLists));
            refused.ToString().ShouldContain("refusing to drop");
            (await ScalarAsync(scratch.ConnectionString, "SELECT COUNT(*) FROM ProductListItems")).ShouldBe(1, "nothing was dropped");

            await ExecuteAsync(scratch.ConnectionString, "DELETE FROM ProductListItems");
            await MigrateToAsync(scratch, DropProductLists);

            (await ScalarAsync(scratch.ConnectionString, "SELECT COUNT(*) FROM sys.tables WHERE name IN (N'ProductLists', N'ProductListItems')")).ShouldBe(0);
        }
        finally
        {
            await DropAsync(scratch);
        }
    }

    [Fact]
    public async Task Down_KeepsOnlyTheMainFridgesItems_AndRestoresTheUserColumn()
    {
        var scratch = await CreateAsync();
        try
        {
            await MigrateToAsync(scratch, await BeforeAsync(scratch, ExtraFridges));
            await InsertUserAsync(scratch.ConnectionString, Alice, softDeleted: false);
            await InsertItemAsync(scratch.ConnectionString, "UserId", Alice, Tomato, new DateTime(2026, 10, 1, 8, 0, 0));
            await MigrateToAsync(scratch, ExtraFridges);

            // An extra fridge with its own item, next to the main fridge's.
            await ExecuteAsync(scratch.ConnectionString, $"""
                INSERT INTO Fridges (Id, UserId, Name, IsMain, IsActive, CreatedAt, UpdatedAt) VALUES ('cccccccc-0000-0000-0000-000000000001', '{Alice}', N'Cottage', 0, 0, SYSUTCDATETIME(), SYSUTCDATETIME());
                INSERT INTO UserFridgeItems (FridgeId, ProductId, Amount, AmountMax, Unit, UpdatedAt, AddedAt, Source) VALUES ('cccccccc-0000-0000-0000-000000000001', '{Milk}', 1, NULL, 10, SYSUTCDATETIME(), SYSUTCDATETIME(), 'Manual');
                """);

            await MigrateToAsync(scratch, await BeforeAsync(scratch, ExtraFridges));

            (await ScalarAsync(scratch.ConnectionString, "SELECT COUNT(*) FROM sys.tables WHERE name = N'Fridges'")).ShouldBe(0);
            (await ScalarAsync(scratch.ConnectionString, $"SELECT COUNT(*) FROM UserFridgeItems WHERE UserId = '{Alice}'")).ShouldBe(1, "the extra fridge's item is gone, the main one's stays");
        }
        finally
        {
            await DropAsync(scratch);
        }
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Token);
    }

    private static async Task<int> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync(Token));
    }

    private static async Task<Guid> ScalarGuidAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (Guid)(await command.ExecuteScalarAsync(Token))!;
    }
}

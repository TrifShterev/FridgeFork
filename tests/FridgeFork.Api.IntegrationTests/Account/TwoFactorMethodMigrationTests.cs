using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// The <c>20261106_TwoFactorMethod</c> migration: the new nullable <c>TwoFactorMethod</c> column, the backfill (only users
/// whose <c>TwoFactorEnabled = 1</c> become <c>Authenticator</c>), the way back down, and the value round-trip through EF.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class TwoFactorMethodMigrationTests(SqlServerFixture database) : AccountTestBase(database)
{
    private const string MigrationSuffix = "_20261106_TwoFactorMethod";

    private sealed class ScratchDatabase(SqlServerFixture fixture, string name) : IAsyncDisposable
    {
        public string ConnectionString { get; } = new SqlConnectionStringBuilder(fixture.ConnectionString) { InitialCatalog = name }.ConnectionString;

        public static async Task<ScratchDatabase> CreateAsync(SqlServerFixture fixture, CancellationToken token)
        {
            var name = "FridgeFork_Mig_" + Guid.NewGuid().ToString("N")[..10];
            await using var master = new SqlConnection(new SqlConnectionStringBuilder(fixture.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
            await master.OpenAsync(token);
            await using var command = master.CreateCommand();
            command.CommandText = $"CREATE DATABASE [{name}] COLLATE {SqlServerFixture.Collation};";
            await command.ExecuteNonQueryAsync(token);
            return new ScratchDatabase(fixture, name);
        }

        public string Name { get; } = name;

        public FridgeForkDbContext CreateContext()
        {
            var options = new DbContextOptionsBuilder<FridgeForkDbContext>();
            options.UseFridgeForkSqlServer(ConnectionString, enableRetryOnFailure: false);
            return new FridgeForkDbContext(options.Options);
        }

        public async ValueTask DisposeAsync()
        {
            SqlConnection.ClearAllPools();
            await using var master = new SqlConnection(new SqlConnectionStringBuilder(fixture.ConnectionString) { InitialCatalog = "master" }.ConnectionString);
            await master.OpenAsync();
            await using var command = master.CreateCommand();
            command.CommandText = $"ALTER DATABASE [{Name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Name}];";
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task<List<(string Column, string Type, int? Length, string Nullable)>> ColumnInfoAsync(string connectionString, string table, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COLUMN_NAME, DATA_TYPE, CHARACTER_MAXIMUM_LENGTH, IS_NULLABLE FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = @table";
        command.Parameters.AddWithValue("@table", table);
        var rows = new List<(string, string, int?, string)>();
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetInt32(2), reader.GetString(3)));
        }

        return rows;
    }

    /// <summary>Inserts one AspNetUsers row with the given 2FA flag, filling every other required column with a harmless value.</summary>
    private static async Task<Guid> InsertUserAsync(string connectionString, bool twoFactorEnabled, CancellationToken token)
    {
        var id = Guid.NewGuid();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);

        var required = new List<(string Name, string Type)>();
        await using (var schema = connection.CreateCommand())
        {
            schema.CommandText = """
                SELECT c.COLUMN_NAME, c.DATA_TYPE
                FROM INFORMATION_SCHEMA.COLUMNS c
                WHERE c.TABLE_NAME = 'AspNetUsers' AND c.IS_NULLABLE = 'NO' AND c.COLUMN_DEFAULT IS NULL
                  AND COLUMNPROPERTY(OBJECT_ID('AspNetUsers'), c.COLUMN_NAME, 'IsComputed') = 0
                  AND COLUMNPROPERTY(OBJECT_ID('AspNetUsers'), c.COLUMN_NAME, 'IsIdentity') = 0
                """;
            await using var reader = await schema.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                required.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        var names = new List<string>();
        var values = new List<string>();
        foreach (var (name, type) in required)
        {
            names.Add($"[{name}]");
            values.Add(name switch
            {
                "Id" => "@id",
                "TwoFactorEnabled" => "@twoFactor",
                _ => type switch
                {
                    "uniqueidentifier" => "NEWID()",
                    "nvarchar" or "varchar" or "nchar" or "char" => $"N'u-' + CONVERT(nvarchar(36), @id) + N'-{name}'",
                    "bit" or "int" or "bigint" or "smallint" or "tinyint" or "decimal" => "0",
                    "datetime2" or "datetime" => "SYSUTCDATETIME()",
                    "datetimeoffset" => "SYSDATETIMEOFFSET()",
                    _ => throw new InvalidOperationException($"Unhandled required column {name} of type {type}."),
                },
            });
        }

        await using var insert = connection.CreateCommand();
        insert.CommandText = $"INSERT INTO [AspNetUsers] ({string.Join(", ", names)}) VALUES ({string.Join(", ", values)})";
        insert.Parameters.AddWithValue("@id", id);
        insert.Parameters.AddWithValue("@twoFactor", twoFactorEnabled);
        await insert.ExecuteNonQueryAsync(token);
        return id;
    }

    private static async Task<(bool TwoFactorEnabled, string? Method)> ReadAsync(string connectionString, Guid id, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT [TwoFactorEnabled], [TwoFactorMethod] FROM [AspNetUsers] WHERE [Id] = @id";
        command.Parameters.AddWithValue("@id", id);
        await using var reader = await command.ExecuteReaderAsync(token);
        (await reader.ReadAsync(token)).ShouldBeTrue();
        return (reader.GetBoolean(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    }

    [Fact]
    public async Task TheBackfill_MakesOnlyTheTwoFactorUsersAuthenticatorUsers()
    {
        await using var scratch = await ScratchDatabase.CreateAsync(Database, Token);
        await using var db = scratch.CreateContext();
        var migrations = db.Database.GetMigrations().ToList();
        var target = migrations.Single(m => m.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        var before = migrations[migrations.IndexOf(target) - 1];
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync(before, Token);
        (await ColumnInfoAsync(scratch.ConnectionString, "AspNetUsers", Token)).ShouldNotContain(c => c.Column == "TwoFactorMethod");
        var withTwoFactor = await InsertUserAsync(scratch.ConnectionString, twoFactorEnabled: true, Token);
        var withTwoFactorToo = await InsertUserAsync(scratch.ConnectionString, twoFactorEnabled: true, Token);
        var without = await InsertUserAsync(scratch.ConnectionString, twoFactorEnabled: false, Token);

        await migrator.MigrateAsync(target, Token);

        (await ReadAsync(scratch.ConnectionString, withTwoFactor, Token)).ShouldBe((true, "Authenticator"));
        (await ReadAsync(scratch.ConnectionString, withTwoFactorToo, Token)).ShouldBe((true, "Authenticator"));
        (await ReadAsync(scratch.ConnectionString, without, Token)).ShouldBe((false, null));
        var column = (await ColumnInfoAsync(scratch.ConnectionString, "AspNetUsers", Token)).Single(c => c.Column == "TwoFactorMethod");
        column.ShouldBe(("TwoFactorMethod", "varchar", 20, "YES"));

        // The EF model reads every column, so it can only run once the scratch database is at the head of the migrations.
        // Then the backfilled text maps back to the enum.
        await migrator.MigrateAsync(migrations.Last(), Token);
        var loaded = await db.Users.AsNoTracking().Where(u => u.Id == withTwoFactor || u.Id == without).ToDictionaryAsync(u => u.Id, u => u.TwoFactorMethod, Token);
        loaded[withTwoFactor].ShouldBe(TwoFactorMethod.Authenticator);
        loaded[without].ShouldBeNull();
    }

    [Fact]
    public async Task GoingBackDown_DropsTheColumn_AndKeepsTheUsers()
    {
        await using var scratch = await ScratchDatabase.CreateAsync(Database, Token);
        await using var db = scratch.CreateContext();
        var migrations = db.Database.GetMigrations().ToList();
        var target = migrations.Single(m => m.EndsWith(MigrationSuffix, StringComparison.Ordinal));
        var before = migrations[migrations.IndexOf(target) - 1];
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(target, Token);
        var id = await InsertUserAsync(scratch.ConnectionString, twoFactorEnabled: true, Token);

        await migrator.MigrateAsync(before, Token);

        (await ColumnInfoAsync(scratch.ConnectionString, "AspNetUsers", Token)).ShouldNotContain(c => c.Column == "TwoFactorMethod");
        await using var connection = new SqlConnection(scratch.ConnectionString);
        await connection.OpenAsync(Token);
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM [AspNetUsers] WHERE [Id] = @id AND [TwoFactorEnabled] = 1";
        count.Parameters.AddWithValue("@id", id);
        ((int)(await count.ExecuteScalarAsync(Token))!).ShouldBe(1);
    }

    [Fact]
    public async Task TheMethod_RoundTripsAsText_ForAuthenticator_Sms_AndNull()
    {
        await StartAccountAsync();
        var authenticator = await App.CreateUserAsync();
        var sms = await App.CreateUserAsync();
        var none = await App.CreateUserAsync();
        await WithDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.Id == authenticator.Id, Token)).TwoFactorMethod = TwoFactorMethod.Authenticator;
            (await db.Users.SingleAsync(u => u.Id == sms.Id, Token)).TwoFactorMethod = TwoFactorMethod.Sms;
            await db.SaveChangesAsync(Token);
            return 0;
        });

        (await StoredUserAsync(authenticator.Id)).TwoFactorMethod.ShouldBe(TwoFactorMethod.Authenticator);
        (await StoredUserAsync(sms.Id)).TwoFactorMethod.ShouldBe(TwoFactorMethod.Sms);
        (await StoredUserAsync(none.Id)).TwoFactorMethod.ShouldBeNull();
        (await ReadAsync(Database.ConnectionString, authenticator.Id, Token)).Method.ShouldBe("Authenticator");
        (await ReadAsync(Database.ConnectionString, sms.Id, Token)).Method.ShouldBe("Sms");
        (await ReadAsync(Database.ConnectionString, none.Id, Token)).Method.ShouldBeNull();
    }

    [Fact]
    public async Task TheModel_StillMatchesTheMigrations()
    {
        await using var db = Database.CreateDbContext();

        db.GetService<IMigrator>().HasPendingModelChanges().ShouldBeFalse("add a migration for every model change (domain-data)");
    }
}

using FridgeFork.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FridgeFork.Api.IntegrationTests.Database;

/// <summary>
/// The <c>CompanyAdmin_UserLimit</c> migration on a throwaway database migrated up to the step before it: <c>CreatedBy</c> is
/// backfilled from the audit trail (<c>company.users.create</c> and <c>users.create</c>; the earliest row per target wins; only
/// when the actor still exists and is not the target), and every company admin starts exactly full (limit = live accounts it
/// created). The check constraint is in place afterwards.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class CompanyUserLimitMigrationTests(SqlServerFixture database)
{
    private const string Migration = "20261128150346_CompanyAdmin_UserLimit";
    private const string CompanyAdminRoleId = "3e8f6a10-5b7d-4c29-a1e4-8d9c0b2f7a65";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheMigration_BackfillsCreatedBy_FromTheAuditTrail_AndStartsEveryCompanyAdminFull()
    {
        var databaseName = "FridgeFork_Tests_CAL_" + Guid.NewGuid().ToString("N")[..8];
        var master = new SqlConnectionStringBuilder(database.ConnectionString) { InitialCatalog = "master" }.ConnectionString;
        var scratch = new SqlConnectionStringBuilder(database.ConnectionString) { InitialCatalog = databaseName }.ConnectionString;
        await ExecuteAsync(master, $"CREATE DATABASE [{databaseName}] COLLATE {SqlServerFixture.Collation};");

        try
        {
            var builder = new DbContextOptionsBuilder<FridgeForkDbContext>();
            builder.UseFridgeForkSqlServer(scratch, enableRetryOnFailure: false);
            var options = builder.Options;

            // Up to the step before this migration: no CreatedBy / CompanyUserLimit columns yet.
            await using (var db = new FridgeForkDbContext(options))
            {
                var all = db.Database.GetMigrations().ToList();
                var before = all[all.IndexOf(Migration) - 1];
                await ((IInfrastructure<IServiceProvider>)db.Database).GetService<IMigrator>().MigrateAsync(before, Token);
            }

            var creator = Guid.NewGuid();      // a company admin
            var secondAdmin = Guid.NewGuid();  // a company admin with no members
            var admin = Guid.NewGuid();        // an Admin who created a user by hand (not a company admin)
            var other = Guid.NewGuid();        // an earlier creator of the same member than the later one
            var liveMember = Guid.NewGuid();
            var deletedMember = Guid.NewGuid();
            var adminMember = Guid.NewGuid();
            var orphanMember = Guid.NewGuid(); // the audit actor does not exist
            var selfMember = Guid.NewGuid();   // the audit actor is the target itself
            var twiceMember = Guid.NewGuid();  // two audit rows: the earliest wins
            var unrelatedUser = Guid.NewGuid();

            await using (var connection = new SqlConnection(scratch))
            {
                await connection.OpenAsync(Token);
                await NoCheckAsync(connection);
                foreach (var id in new[] { creator, secondAdmin, admin, other, liveMember, adminMember, orphanMember, selfMember, twiceMember, unrelatedUser })
                {
                    await InsertAsync(connection, "AspNetUsers", UserValues(id));
                }

                var deletedValues = UserValues(deletedMember);
                deletedValues["DeletedAt"] = new DateTime(2026, 11, 10, 0, 0, 0, DateTimeKind.Utc);
                await InsertAsync(connection, "AspNetUsers", deletedValues);

                foreach (var companyAdmin in new[] { creator, secondAdmin })
                {
                    await InsertAsync(connection, "AspNetUserRoles", new() { ["UserId"] = companyAdmin, ["RoleId"] = Guid.Parse(CompanyAdminRoleId) });
                }

                await AuditAsync(connection, "company.users.create", creator, liveMember);
                await AuditAsync(connection, "company.users.create", creator, deletedMember);
                await AuditAsync(connection, "users.create", admin, adminMember);
                await AuditAsync(connection, "company.users.create", Guid.NewGuid(), orphanMember);
                await AuditAsync(connection, "company.users.create", selfMember, selfMember);
                await AuditAsync(connection, "company.users.create", creator, twiceMember);
                await AuditAsync(connection, "users.create", other, twiceMember);
                await AuditAsync(connection, "auth.role-changed", admin, unrelatedUser);
            }

            await using (var db = new FridgeForkDbContext(options))
            {
                await db.Database.MigrateAsync(Token);
            }

            var createdBy = await CreatedByAsync(scratch);
            createdBy[liveMember].ShouldBe(creator);
            createdBy[deletedMember].ShouldBe(creator, "a soft-deleted account keeps its creator too");
            createdBy[adminMember].ShouldBe(admin);
            createdBy[orphanMember].ShouldBeNull("the actor does not exist");
            createdBy[selfMember].ShouldBeNull("an account is never its own creator");
            createdBy[twiceMember].ShouldBe(creator, "the earliest audit row wins");
            createdBy[unrelatedUser].ShouldBeNull("only the two create actions count");
            createdBy[creator].ShouldBeNull();

            var limits = await LimitsAsync(scratch);
            limits[creator].ShouldBe(2, "live accounts it created: liveMember and twiceMember, not the deleted one");
            limits[secondAdmin].ShouldBe(0, "a company admin with no members starts at 0");
            limits[admin].ShouldBeNull("only company admins get a limit");
            limits[liveMember].ShouldBeNull();

            var ex = await Should.ThrowAsync<SqlException>(() =>
                ExecuteAsync(scratch, $"UPDATE [AspNetUsers] SET [CompanyUserLimit] = -1 WHERE [Id] = '{creator}';"));
            ex.Message.ShouldContain("CK_AspNetUsers_CompanyUserLimit");
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await ExecuteAsync(
                master,
                $"IF DB_ID(N'{databaseName}') IS NOT NULL BEGIN ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]; END;");
        }
    }

    private static Dictionary<string, object?> UserValues(Guid id) => new()
    {
        ["Id"] = id,
        ["UserName"] = $"{id:N}@example.test",
        ["NormalizedUserName"] = $"{id:N}@EXAMPLE.TEST",
        ["Email"] = $"{id:N}@example.test",
        ["NormalizedEmail"] = $"{id:N}@EXAMPLE.TEST",
    };

    private static Task AuditAsync(SqlConnection connection, string action, Guid actor, Guid target) =>
        InsertAsync(connection, "AuditLogs", new() { ["ActorId"] = actor, ["Action"] = action, ["TargetType"] = "User", ["TargetId"] = target.ToString() });

    private static async Task NoCheckAsync(SqlConnection connection)
    {
        // Foreign keys (audit actor, organization, ...) are not what this test is about.
        foreach (var table in new[] { "AspNetUsers", "AspNetUserRoles", "AuditLogs" })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"ALTER TABLE [{table}] NOCHECK CONSTRAINT ALL;";
            await command.ExecuteNonQueryAsync(Token);
        }
    }

    /// <summary>
    /// Inserts one row: the given values, plus a neutral value for every other NOT NULL column (the table's shape at the
    /// previous migration is whatever it is; this test does not care about its other columns).
    /// </summary>
    private static async Task InsertAsync(SqlConnection connection, string table, Dictionary<string, object?> values)
    {
        var columns = new List<(string Name, string Type, bool Nullable)>();
        await using (var describe = connection.CreateCommand())
        {
            describe.CommandText =
                "SELECT c.name, t.name, c.is_nullable FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id " +
                "WHERE c.object_id = OBJECT_ID(@table) AND c.is_identity = 0 AND c.is_computed = 0 AND t.name <> 'timestamp';";
            describe.Parameters.AddWithValue("@table", "[" + table + "]");
            await using var reader = await describe.ExecuteReaderAsync(Token);
            while (await reader.ReadAsync(Token))
            {
                columns.Add((reader.GetString(0), reader.GetString(1), reader.GetBoolean(2)));
            }
        }

        var names = new List<string>();
        await using var insert = connection.CreateCommand();
        foreach (var (name, type, nullable) in columns)
        {
            object? value;
            if (values.TryGetValue(name, out var given))
            {
                value = given;
            }
            else if (nullable)
            {
                continue;
            }
            else
            {
                value = NeutralValue(type);
            }

            insert.Parameters.AddWithValue("@p" + names.Count, value ?? DBNull.Value);
            names.Add(name);
        }

        insert.CommandText =
            $"INSERT INTO [{table}] ({string.Join(", ", names.Select(n => "[" + n + "]"))}) " +
            $"VALUES ({string.Join(", ", names.Select((_, i) => "@p" + i))});";
        await insert.ExecuteNonQueryAsync(Token);
    }

    private static object NeutralValue(string sqlType) => sqlType switch
    {
        "bit" => false,
        "int" or "bigint" or "smallint" or "tinyint" => 0,
        "uniqueidentifier" => Guid.NewGuid(),
        "datetime2" or "datetime" or "smalldatetime" or "date" => new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
        "datetimeoffset" => new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero),
        "varbinary" or "binary" => Array.Empty<byte>(),
        "decimal" or "numeric" or "float" or "real" => 0m,
        _ => string.Empty,
    };

    private static async Task<Dictionary<Guid, Guid?>> CreatedByAsync(string connectionString)
    {
        var result = new Dictionary<Guid, Guid?>();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT [Id], [CreatedBy] FROM [AspNetUsers];";
        await using var reader = await command.ExecuteReaderAsync(Token);
        while (await reader.ReadAsync(Token))
        {
            result[reader.GetGuid(0)] = reader.IsDBNull(1) ? null : reader.GetGuid(1);
        }

        return result;
    }

    private static async Task<Dictionary<Guid, int?>> LimitsAsync(string connectionString)
    {
        var result = new Dictionary<Guid, int?>();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT [Id], [CompanyUserLimit] FROM [AspNetUsers];";
        await using var reader = await command.ExecuteReaderAsync(Token);
        while (await reader.ReadAsync(Token))
        {
            result[reader.GetGuid(0)] = reader.IsDBNull(1) ? null : reader.GetInt32(1);
        }

        return result;
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Token);
    }
}

using FridgeFork.Api.IntegrationTests.Hosting;
using Microsoft.Data.SqlClient;

namespace FridgeFork.Api.IntegrationTests.Database;

/// <summary>
/// Least privilege: the database user the API runs as in production reads and writes data and nothing else.
/// Schema changes are the migrator's job (a separate, privileged user).
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class RuntimeUserTests(SqlServerFixture database)
{
    private static async Task<object?> ScalarAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<SqlException> ExecuteExpectingDeniedAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await Should.ThrowAsync<SqlException>(() => command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TheRuntimeUser_IsADataReaderAndWriter_AndNothingMore()
    {
        await using var connection = await database.RuntimeConnectionAsync(TestContext.Current.CancellationToken);

        (await ScalarAsync(connection, "SELECT USER_NAME();")).ShouldBe(SqlServerFixture.RuntimeUser);
        (await ScalarAsync(connection, "SELECT IS_ROLEMEMBER('db_datareader');")).ShouldBe(1);
        (await ScalarAsync(connection, "SELECT IS_ROLEMEMBER('db_datawriter');")).ShouldBe(1);
        foreach (var role in new[] { "db_owner", "db_ddladmin", "db_securityadmin", "db_accessadmin", "db_backupoperator" })
        {
            (await ScalarAsync(connection, $"SELECT IS_ROLEMEMBER('{role}');")).ShouldBe(0, role);
        }
    }

    [Theory]
    [InlineData("CREATE TABLE dbo.RuntimeUserMustNotCreate (Id int);")]
    [InlineData("ALTER TABLE dbo.Recipes ADD RuntimeUserMustNotAlter int NULL;")]
    [InlineData("DROP TABLE dbo.AuditLogs;")]
    [InlineData("CREATE INDEX IX_RuntimeUser ON dbo.Recipes (Slug);")]
    [InlineData("TRUNCATE TABLE dbo.AuditLogs;")]
    [InlineData("CREATE SCHEMA runtimeuser;")]
    [InlineData("CREATE VIEW dbo.RuntimeUserView AS SELECT 1 AS One;")]
    [InlineData("CREATE USER intruder WITHOUT LOGIN;")]
    [InlineData("ALTER ROLE db_owner ADD MEMBER ff_runtime;")]
    public async Task TheRuntimeUser_CannotRunDdl_OrChangePermissions(string statement)
    {
        await using var connection = await database.RuntimeConnectionAsync(TestContext.Current.CancellationToken);

        var denied = await ExecuteExpectingDeniedAsync(connection, statement);

        // "CREATE TABLE permission denied in database ...", "Cannot drop the table ... or you do not have permission", ...
        denied.Message.ShouldContain("permission", Case.Insensitive);
    }

    [Fact]
    public async Task TheRuntimeUser_HoldsNoDdlPermissionsInTheDatabase()
    {
        await using var connection = await database.RuntimeConnectionAsync(TestContext.Current.CancellationToken);

        foreach (var permission in new[] { "CREATE TABLE", "ALTER ANY SCHEMA", "CREATE VIEW", "CREATE PROCEDURE", "ALTER ANY USER", "CONTROL" })
        {
            (await ScalarAsync(connection, $"SELECT HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', '{permission}');")).ShouldBe(0, permission);
        }

        (await ScalarAsync(connection, "SELECT HAS_PERMS_BY_NAME('dbo.Recipes', 'OBJECT', 'ALTER');")).ShouldBe(0);
        (await ScalarAsync(connection, "SELECT HAS_PERMS_BY_NAME('dbo.Recipes', 'OBJECT', 'SELECT');")).ShouldBe(1);
        (await ScalarAsync(connection, "SELECT HAS_PERMS_BY_NAME('dbo.Recipes', 'OBJECT', 'UPDATE');")).ShouldBe(1);
    }

    [Fact]
    public async Task TheRuntimeUser_CanDoTheDailyWork_InsertUpdateDeleteSelect()
    {
        await database.ResetAsync(TestContext.Current.CancellationToken);
        await using var connection = await database.RuntimeConnectionAsync(TestContext.Current.CancellationToken);

        await ScalarAsync(connection, "INSERT INTO dbo.AuditLogs (Action, [At]) VALUES (N'runtime.check', SYSUTCDATETIME());");
        (await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.AuditLogs WHERE Action = N'runtime.check';")).ShouldBe(1);
        await ScalarAsync(connection, "UPDATE dbo.AuditLogs SET TargetType = N'x' WHERE Action = N'runtime.check';");
        await ScalarAsync(connection, "DELETE FROM dbo.AuditLogs WHERE Action = N'runtime.check';");
        (await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.AuditLogs;")).ShouldBe(0);
    }

    [Fact]
    public async Task TheMigrationsHistory_IsAppliedAndTheSchemaIsCurrent()
    {
        await using var db = database.CreateDbContext();

        var pending = await Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions
            .GetPendingMigrationsAsync(db.Database, TestContext.Current.CancellationToken);

        pending.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenAContainerIsUsed_TheApiRunsAsTheRuntimeUser()
    {
        // In CI (Docker) every other integration test already proves the API needs no DDL. On a Windows-auth-only
        // developer instance there is no SQL login, so the API uses the administrator connection there.
        if (!database.ApiRunsAsRuntimeUser)
        {
            Assert.Skip("A SQL login needs a container or a mixed-mode instance; the API ran as the administrator in this run.");
        }

        await using var app = await TestApp.StartAsync(database);
        var user = await app.CreateUserAsync();
        var session = await app.LoginAsync(user);

        using var me = await app.GetAsync("/api/v1/me", session.AccessToken);

        me.StatusCode.ShouldBe(System.Net.HttpStatusCode.OK);
        await using var connection = new SqlConnection(database.ApiConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        (await ScalarAsync(connection, "SELECT SUSER_NAME();")).ShouldBe(SqlServerFixture.RuntimeUser);
    }
}

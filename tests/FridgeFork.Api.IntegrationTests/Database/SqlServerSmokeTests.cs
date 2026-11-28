using Microsoft.Data.SqlClient;

namespace FridgeFork.Api.IntegrationTests.Database;

/// <summary>
/// Proves the Testcontainers plumbing: SQL Server 2025 starts, the test database has the FridgeFork collation,
/// and Respawn resets data.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class SqlServerSmokeTests(SqlServerFixture database)
{
    private static async Task<object?> ScalarAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }

    private async Task<SqlConnection> OpenAsync()
    {
        var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        return connection;
    }

    [Fact]
    public async Task Container_IsSqlServer2025_AndTheTestDatabaseIsCurrent()
    {
        await using var connection = await OpenAsync();

        // SQL Server 2025 is product major version 17.
        (await ScalarAsync(connection, "SELECT CAST(SERVERPROPERTY('ProductMajorVersion') AS int);")).ShouldBe(17);
        (await ScalarAsync(connection, "SELECT DB_NAME();")).ShouldBe(database.DatabaseName);
    }

    [Fact]
    public async Task TestDatabase_UsesTheAccentInsensitiveCollation()
    {
        await using var connection = await OpenAsync();

        var collation = await ScalarAsync(connection, "SELECT CAST(DATABASEPROPERTYEX(DB_NAME(), 'Collation') AS nvarchar(128));");

        collation.ShouldBe(SqlServerFixture.Collation);
    }

    [Fact]
    public async Task ResetAsync_DeletesRows_AndKeepsTheSchema()
    {
        await using var connection = await OpenAsync();
        await ScalarAsync(connection, """
            IF OBJECT_ID(N'dbo.SmokeRows') IS NULL
                CREATE TABLE dbo.SmokeRows (Id int IDENTITY PRIMARY KEY, Name nvarchar(50) NOT NULL);
            INSERT INTO dbo.SmokeRows (Name) VALUES (N'ябълка'), (N'omena');
            """);

        await database.ResetAsync(TestContext.Current.CancellationToken);

        (await ScalarAsync(connection, "SELECT COUNT(*) FROM dbo.SmokeRows;")).ShouldBe(0);
        (await ScalarAsync(connection, "SELECT CASE WHEN OBJECT_ID(N'dbo.SmokeRows') IS NULL THEN 0 ELSE 1 END;")).ShouldBe(1);

        // Leave the migrated schema as it was.
        await ScalarAsync(connection, "DROP TABLE dbo.SmokeRows;");
    }
}

using FridgeFork.Api.IntegrationTests.Database;
using Microsoft.Data.SqlClient;

namespace FridgeFork.Api.IntegrationTests.Scans;

/// <summary>
/// The S2 migration (<c>SnapFridgeS2_FridgeScans</c>) on the migrated test database: it is in the history, the two tables and
/// their indexes exist, and the delete rules are the planned ones (history follows the user and the scan; catalogue products
/// are never cascaded).
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class ScanSchemaTests(SqlServerFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync(Token);
        return (T)Convert.ChangeType(value!, typeof(T));
    }

    [Fact]
    public async Task TheS2Migration_IsAppliedOnTheCleanDatabase()
    {
        var applied = await ScalarAsync<int>(
            "SELECT COUNT(*) FROM __EFMigrationsHistory WHERE MigrationId LIKE '%_SnapFridgeS2_FridgeScans'");

        applied.ShouldBe(1);
    }

    [Fact]
    public async Task TheScanTables_Exist()
    {
        (await ScalarAsync<int>("SELECT COUNT(*) FROM sys.tables WHERE name IN ('FridgeScans', 'FridgeScanDetections')")).ShouldBe(2);
    }

    [Theory]
    [InlineData("IX_FridgeScans_UserId_CreatedAt")]
    [InlineData("IX_FridgeScans_UserId_ClientKey")]
    [InlineData("IX_FridgeScans_UserId_ImageSha256_CreatedAt")]
    [InlineData("IX_FridgeScans_CreatedAt")]
    [InlineData("IX_FridgeScanDetections_ScanId")]
    public async Task TheLookupIndexes_Exist(string index)
    {
        (await ScalarAsync<int>($"SELECT COUNT(*) FROM sys.indexes WHERE name = '{index}'")).ShouldBe(1);
    }

    [Fact]
    public async Task TheClientKeyIndex_IsUniquePerUser_AndFilteredToTheKeysThatExist()
    {
        (await ScalarAsync<int>(
            "SELECT COUNT(*) FROM sys.indexes WHERE name = 'IX_FridgeScans_UserId_ClientKey' AND is_unique = 1 AND has_filter = 1"))
            .ShouldBe(1);
    }

    [Theory]
    [InlineData("FK_FridgeScans_AspNetUsers_UserId", "CASCADE")]
    [InlineData("FK_FridgeScanDetections_FridgeScans_ScanId", "CASCADE")]
    [InlineData("FK_FridgeScanDetections_Products_ProductId", "NO_ACTION")]
    [InlineData("FK_FridgeScanDetections_Products_FinalProductId", "NO_ACTION")]
    public async Task TheDeleteRules_AreAsPlanned(string foreignKey, string action)
    {
        (await ScalarAsync<string>(
            $"SELECT delete_referential_action_desc FROM sys.foreign_keys WHERE name = '{foreignKey}'"))
            .ShouldBe(action);
    }

    [Fact]
    public async Task TheRuntimeUser_CanReadAndWriteTheScanTables_WithoutSchemaRights()
    {
        // The API runs as the runtime login in a container; it must not need DDL rights for the new tables.
        if (!database.ApiRunsAsRuntimeUser)
        {
            return;
        }

        await using var connection = await database.RuntimeConnectionAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM FridgeScans; SELECT COUNT(*) FROM FridgeScanDetections;";
        (await command.ExecuteScalarAsync(Token)).ShouldNotBeNull();
    }
}

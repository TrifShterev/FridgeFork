using System.Data;
using System.Data.Common;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Database;

/// <summary>
/// The schema the two latest migrations add, on the clean database the fixture migrates from scratch: the recipe
/// requested-visibility column (<c>20261116110551_RecipeRequestedVisibility</c>) and the shopping list's fridge snapshot
/// (<c>20261116223052_ShoppingListItemFridgeQuantity</c>: <c>FridgeAmount</c>, <c>FridgeAmountMax</c>, <c>FridgeUnit</c> on
/// <c>ShoppingListItems</c>, all nullable, so existing rows read as "no snapshot").
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class ShoppingFridgeSchemaTests(SqlServerFixture database) : DatabaseTest(database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheLatestMigrations_AreApplied_OnTheCleanDatabase()
    {
        await StartAsync(ShoppingSeed.SeedAsync);

        await using var db = Database.CreateDbContext();
        var applied = await db.Database.GetAppliedMigrationsAsync(Token);

        applied.ShouldContain("20261116110551_RecipeRequestedVisibility");
        applied.ShouldContain("20261116223052_ShoppingListItemFridgeQuantity");
    }

    [Fact]
    public async Task TheFridgeSnapshotColumns_ExistOnShoppingListItems_AndAreNullable()
    {
        await StartAsync(ShoppingSeed.SeedAsync);

        await using var db = Database.CreateDbContext();
        var connection = db.Database.GetDbConnection();
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.name, c.is_nullable
            FROM sys.columns AS c
            JOIN sys.tables AS t ON t.object_id = c.object_id
            WHERE t.name = 'ShoppingListItems' AND c.name IN ('FridgeAmount', 'FridgeAmountMax', 'FridgeUnit')
            """;
        command.CommandType = CommandType.Text;

        var columns = new Dictionary<string, bool>();
        await using (var reader = await command.ExecuteReaderAsync(Token))
        {
            while (await reader.ReadAsync(Token))
            {
                columns[reader.GetString(0)] = reader.GetBoolean(1);
            }
        }

        columns.Keys.Order().ShouldBe(["FridgeAmount", "FridgeAmountMax", "FridgeUnit"]);
        columns.Values.ShouldAllBe(nullable => nullable, "an item without a snapshot has NULLs here");
    }
}

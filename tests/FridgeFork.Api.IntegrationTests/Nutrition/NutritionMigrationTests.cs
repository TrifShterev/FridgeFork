using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace FridgeFork.Api.IntegrationTests.Nutrition;

/// <summary>
/// The <c>Nutrition_Recipe</c> migration on a throwaway database migrated up to the step before it: every existing recipe gets
/// <c>ServingsSource</c>; the Kaggle recipes (servings estimated by the AI structuring step) become <c>AiEstimated</c> and all
/// others stay <c>Source</c> (nutrition plan section 5.6).
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class NutritionMigrationTests(SqlServerFixture database)
{
    private const string Migration = "20261219120053_20261219_Nutrition_Recipe";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheMigration_BackfillsServingsSource_KaggleIsAiEstimated_EverythingElseIsSource()
    {
        var databaseName = "FridgeFork_Tests_NUT_" + Guid.NewGuid().ToString("N")[..8];
        var master = new SqlConnectionStringBuilder(database.ConnectionString) { InitialCatalog = "master" }.ConnectionString;
        var scratch = new SqlConnectionStringBuilder(database.ConnectionString) { InitialCatalog = databaseName }.ConnectionString;
        await ExecuteAsync(master, $"CREATE DATABASE [{databaseName}] COLLATE {SqlServerFixture.Collation};");

        try
        {
            var builder = new DbContextOptionsBuilder<FridgeForkDbContext>();
            builder.UseFridgeForkSqlServer(scratch, enableRetryOnFailure: false);
            var options = builder.Options;

            // Up to the step before this migration: Recipes has no ServingsSource and no FinalWeightGrams yet.
            await using (var db = new FridgeForkDbContext(options))
            {
                var all = db.Database.GetMigrations().ToList();
                var before = all[all.IndexOf(Migration) - 1];
                await ((IInfrastructure<IServiceProvider>)db.Database).GetService<IMigrator>().MigrateAsync(before, Token);
            }

            var rows = new Dictionary<string, string>
            {
                ["kaggle-1"] = "Kaggle",
                ["kaggle-2"] = "Kaggle",
                ["gotvach"] = "Gotvach",
                ["user"] = "User",
                ["admin"] = "Admin",
            };
            await using (var connection = new SqlConnection(scratch))
            {
                await connection.OpenAsync(Token);
                foreach (var (slug, source) in rows)
                {
                    await InsertRecipeAsync(connection, slug, source);
                }
            }

            await using (var db = new FridgeForkDbContext(options))
            {
                await db.Database.MigrateAsync(Token);
            }

            var stored = await ServingsSourcesAsync(scratch);
            stored["kaggle-1"].ShouldBe("AiEstimated");
            stored["kaggle-2"].ShouldBe("AiEstimated");
            stored["gotvach"].ShouldBe("Source");
            stored["user"].ShouldBe("Source");
            stored["admin"].ShouldBe("Source");

            // The new nullable weight column exists.
            await ExecuteAsync(scratch, "SELECT TOP 1 [FinalWeightGrams] FROM [Recipes];");
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await ExecuteAsync(
                master,
                $"IF DB_ID(N'{databaseName}') IS NOT NULL BEGIN ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]; END;");
        }
    }

    [Fact]
    public async Task TheEstimatedFinalWeightMigration_AddsANullableDecimal93Column()
    {
        const string estimate = "20261222172443_20261222_Nutrition_EstimatedFinalWeight";
        var databaseName = "FridgeFork_Tests_NUT_" + Guid.NewGuid().ToString("N")[..8];
        var master = new SqlConnectionStringBuilder(database.ConnectionString) { InitialCatalog = "master" }.ConnectionString;
        var scratch = new SqlConnectionStringBuilder(database.ConnectionString) { InitialCatalog = databaseName }.ConnectionString;
        await ExecuteAsync(master, $"CREATE DATABASE [{databaseName}] COLLATE {SqlServerFixture.Collation};");

        try
        {
            var builder = new DbContextOptionsBuilder<FridgeForkDbContext>();
            builder.UseFridgeForkSqlServer(scratch, enableRetryOnFailure: false);
            await using var db = new FridgeForkDbContext(builder.Options);
            var all = db.Database.GetMigrations().ToList();
            await ((IInfrastructure<IServiceProvider>)db.Database).GetService<IMigrator>().MigrateAsync(all[all.IndexOf(estimate) - 1], Token);
            (await EstimateColumnAsync(scratch)).ShouldBeNull();

            await db.Database.MigrateAsync(Token);

            (await EstimateColumnAsync(scratch)).ShouldBe("decimal(9,3) YES");
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await ExecuteAsync(master, $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}];");
        }
    }

    private static async Task<string?> EstimateColumnAsync(string connectionString)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(Token);
        await using var command = new SqlCommand(
            "SELECT CONCAT(DATA_TYPE, '(', NUMERIC_PRECISION, ',', NUMERIC_SCALE, ') ', IS_NULLABLE) FROM INFORMATION_SCHEMA.COLUMNS " +
            "WHERE TABLE_NAME = 'RecipeNutrition' AND COLUMN_NAME = 'EstimatedFinalWeightGrams'",
            connection);
        return (string?)await command.ExecuteScalarAsync(Token);
    }

    private static async Task InsertRecipeAsync(SqlConnection connection, string slug, string contentSource)
    {
        var columns = new List<(string Name, string Type, bool Nullable)>();
        await using (var describe = connection.CreateCommand())
        {
            describe.CommandText =
                "SELECT c.name, t.name, c.is_nullable FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id " +
                "WHERE c.object_id = OBJECT_ID(N'[Recipes]') AND c.is_identity = 0 AND c.is_computed = 0 AND t.name <> 'timestamp';";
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
            object value;
            if (name == "Id")
            {
                value = Guid.NewGuid();
            }
            else if (name == "Slug")
            {
                value = slug;
            }
            else if (name == "ContentSource")
            {
                value = contentSource;
            }
            else if (nullable)
            {
                continue;
            }
            else
            {
                value = NeutralValue(type);
            }

            insert.Parameters.AddWithValue("@p" + names.Count, value);
            names.Add(name);
        }

        insert.CommandText =
            $"INSERT INTO [Recipes] ({string.Join(", ", names.Select(n => "[" + n + "]"))}) VALUES ({string.Join(", ", names.Select((_, i) => "@p" + i))});";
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

    private static async Task<Dictionary<string, string>> ServingsSourcesAsync(string connectionString)
    {
        var result = new Dictionary<string, string>();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT [Slug], [ServingsSource] FROM [Recipes];";
        await using var reader = await command.ExecuteReaderAsync(Token);
        while (await reader.ReadAsync(Token))
        {
            result[reader.GetString(0)] = reader.GetString(1);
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

using Dapper;
using Microsoft.Data.SqlClient;

namespace FridgeFork.Importer.Source;

/// <summary>Reads the restored MoiteRecepti database with Dapper. Constant SQL only; soft-deleted rows are skipped.</summary>
internal sealed class SourceReader(string connectionString)
{
    private const int CommandTimeoutSeconds = 300;

    public async Task<SourceCatalogue> ReadAllAsync(CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        var recipes = await QueryAsync<SourceRecipe>(connection, """
            SELECT Id, Name, Instructions, PreparationTime, CookingTime, PortionsCount, CategoryId, OriginalUrl
            FROM dbo.Recipes
            WHERE IsDeleted = 0
            ORDER BY Id
            """, cancellationToken);

        var categories = await QueryAsync<SourceCategory>(connection, """
            SELECT Id, Name FROM dbo.Categories WHERE IsDeleted = 0 ORDER BY Id
            """, cancellationToken);

        var ingredients = await QueryAsync<SourceIngredient>(connection, """
            SELECT Id, Name FROM dbo.Ingredients WHERE IsDeleted = 0 ORDER BY Id
            """, cancellationToken);

        var recipeIngredients = await QueryAsync<SourceRecipeIngredient>(connection, """
            SELECT Id, RecipeId, IngredientId, Quantity FROM dbo.RecipeIngredients ORDER BY RecipeId, Id
            """, cancellationToken);

        return new SourceCatalogue(recipes, categories, ingredients, recipeIngredients);
    }

    private static async Task<IReadOnlyList<T>> QueryAsync<T>(SqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        var rows = await connection.QueryAsync<T>(new CommandDefinition(
            sql, commandTimeout: CommandTimeoutSeconds, cancellationToken: cancellationToken));
        return rows.AsList();
    }
}

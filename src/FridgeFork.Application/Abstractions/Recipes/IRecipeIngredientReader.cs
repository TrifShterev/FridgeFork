using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Abstractions.Recipes;

/// <summary>
/// Reads recipe ingredient lines with their quantities, for the shopping list at write time (the in-memory
/// <c>CatalogueIndex</c> keeps no quantities). Implemented by domain-data (<c>Infrastructure/Persistence/Stores</c>),
/// registered <b>scoped</b> by <c>AddPersistence()</c>.
/// </summary>
public interface IRecipeIngredientReader
{
    /// <summary>
    /// Every <see cref="RecipeIngredient"/> row whose <c>RecipeId</c> is in <paramref name="recipeIds"/> <b>and</b> whose
    /// <c>ProductId</c> is in <paramref name="productIds"/>, optional lines included (<see cref="RecipeIngredientLineRow.IsOptional"/>
    /// says which), ordered by <c>RecipeId</c>, then <c>Position</c>.
    /// <list type="bullet">
    /// <item>One read-only (<c>AsNoTracking</c>), parameterized round trip (<c>Contains</c> on both id lists; never SQL
    /// built from strings).</item>
    /// <item>Lines of soft-deleted recipes (<c>Recipe.DeletedAt</c> set) are never returned.</item>
    /// <item>No visibility rules: the caller has checked the recipes against the catalogue index.</item>
    /// <item>Ids that do not exist are simply absent; an empty list when either id list is empty.</item>
    /// </list>
    /// Quantities are the stored ones (the recipe's base servings), unscaled.
    /// </summary>
    /// <param name="recipeIds">The recipes (at most 12).</param>
    /// <param name="productIds">The products (at most 100).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyList<RecipeIngredientLineRow>> ReadLinesAsync(
        IReadOnlyCollection<Guid> recipeIds,
        IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken);
}

/// <summary>One ingredient line, reduced to what the shopping list needs.</summary>
/// <param name="RecipeId"><see cref="RecipeIngredient.RecipeId"/>.</param>
/// <param name="ProductId"><see cref="RecipeIngredient.ProductId"/>.</param>
/// <param name="Position"><see cref="RecipeIngredient.Position"/> (from 1).</param>
/// <param name="Quantity"><see cref="RecipeIngredient.Quantity"/>, unscaled.</param>
/// <param name="IsOptional"><see cref="RecipeIngredient.IsOptional"/>.</param>
public sealed record RecipeIngredientLineRow(Guid RecipeId, Guid ProductId, int Position, Quantity Quantity, bool IsOptional);

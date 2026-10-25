namespace FridgeFork.Importer.Source;

// Row shapes of the MoiteRecepti source (SQL Server 2017 backup of the NikolayIT teaching project,
// content scraped from recepti.gotvach.bg). All text columns are nvarchar.

/// <summary>A row of dbo.Recipes.</summary>
public sealed record SourceRecipe(
    int Id,
    string? Name,
    string? Instructions,
    TimeSpan PreparationTime,
    TimeSpan CookingTime,
    int PortionsCount,
    int CategoryId,
    string? OriginalUrl);

/// <summary>A row of dbo.Categories.</summary>
public sealed record SourceCategory(int Id, string? Name);

/// <summary>A row of dbo.Ingredients (free-text ingredient names, about 5,300).</summary>
public sealed record SourceIngredient(int Id, string? Name);

/// <summary>A row of dbo.RecipeIngredients. <see cref="Quantity"/> is free Bulgarian text ("2 с.л.").</summary>
public sealed record SourceRecipeIngredient(int Id, int RecipeId, int IngredientId, string? Quantity);

/// <summary>Everything the mapper needs, read in one pass.</summary>
public sealed record SourceCatalogue(
    IReadOnlyList<SourceRecipe> Recipes,
    IReadOnlyList<SourceCategory> Categories,
    IReadOnlyList<SourceIngredient> Ingredients,
    IReadOnlyList<SourceRecipeIngredient> RecipeIngredients);

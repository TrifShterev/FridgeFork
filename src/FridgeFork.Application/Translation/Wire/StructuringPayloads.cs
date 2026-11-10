namespace FridgeFork.Application.Translation.Wire;

// The JSON documents of Ai.AiTask.StructureRecipes. Property names are camelCase on the wire and match
// AiResponseSchemas.RecipeStructure exactly. The schema subset has no nullable type, so "none" is spelled the same way
// as in the other tasks: an empty string for text, and 0 for an amount.

/// <summary>User turn for <see cref="Ai.AiTask.StructureRecipes"/>. <c>StepCount</c> is the real number of steps (<c>Steps</c> may be shortened).</summary>
public sealed record RecipeStructureInputPayload(IReadOnlyList<RecipeStructureItemPayload> Recipes);

public sealed record RecipeStructureItemPayload(
    string Key,
    string Title,
    IReadOnlyList<string> IngredientLines,
    int StepCount,
    IReadOnlyList<string> Steps);

/// <summary>Answer for <see cref="Ai.AiTask.StructureRecipes"/>.</summary>
public sealed record RecipeStructureOutputPayload(IReadOnlyList<RecipeStructureResultPayload> Recipes);

public sealed record RecipeStructureResultPayload(
    string Key,
    string Course,
    string Cuisine,
    string Difficulty,
    int TotalMinutes,
    int BaseServings,
    IReadOnlyList<IngredientRowPayload> Ingredients);

/// <summary>One ingredient row. <c>Amount</c> and <c>AmountMax</c> are 0 when there is none; <c>Note</c> is empty when there is none.</summary>
public sealed record IngredientRowPayload(
    string Product,
    decimal Amount,
    decimal AmountMax,
    string Unit,
    bool Optional,
    string Note,
    bool Skip);

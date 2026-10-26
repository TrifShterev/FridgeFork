using FridgeFork.Application.Translation.Ai;

namespace FridgeFork.Application.Translation.Wire;

// JSON documents for AiTask.RewriteRecipes. Same conventions as AiPayloads: camelCase on the wire, empty string
// for "none", every output property required and non-nullable.

/// <summary>User turn for <see cref="AiTask.RewriteRecipes"/>. Items reuse <see cref="RecipeTextPayload"/>; ingredients are context only.</summary>
public sealed record RewriteInputPayload(string Language, IReadOnlyList<RecipeTextPayload> Recipes);

/// <summary>Answer for <see cref="AiTask.RewriteRecipes"/>.</summary>
public sealed record RewriteOutputPayload(IReadOnlyList<RewrittenRecipePayload> Recipes);

/// <summary>One rewritten recipe. An empty <c>Description</c> means none.</summary>
public sealed record RewrittenRecipePayload(string Key, string Title, string Description, IReadOnlyList<string> Steps);

public static class RewriteResponseSchema
{
    public static AiSchema Create(int recipeCount) =>
        AiSchema.ObjectOf(new AiSchemaProperty(
            "recipes",
            AiSchema.ListOf(
                AiSchema.ObjectOf(
                    new AiSchemaProperty("key", AiSchema.Text(TranslationLimits.MaxKeyLength, minLength: 1)),
                    new AiSchemaProperty("title", AiSchema.Text(TranslationLimits.MaxOutputTitleLength, minLength: 1)),
                    new AiSchemaProperty("description", AiSchema.Text(TranslationLimits.MaxOutputDescriptionLength)),
                    new AiSchemaProperty(
                        "steps",
                        AiSchema.ListOf(AiSchema.Text(TranslationLimits.MaxOutputStepLength, minLength: 1), TranslationLimits.MaxSteps))),
                maxItems: recipeCount,
                minItems: recipeCount)));
}

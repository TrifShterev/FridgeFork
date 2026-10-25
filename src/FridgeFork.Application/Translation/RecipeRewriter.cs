using FluentValidation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Prompts;
using FridgeFork.Application.Translation.Validation;
using FridgeFork.Application.Translation.Wire;

namespace FridgeFork.Application.Translation;

/// <summary>
/// <see cref="IRecipeRewriter"/> over <see cref="IStructuredAiClient"/>, with the same pipeline as
/// <see cref="TranslationService"/>: validate the batch structure (throws), normalise and input-check each item
/// (a rejected item is never sent), make one model call (halving the batch when the answer is cut off), then
/// validate every answer strictly with <see cref="RewriteOutputValidator"/>. Stateless and thread-safe.
/// </summary>
public sealed class RecipeRewriter(IStructuredAiClient client) : IRecipeRewriter
{
    /// <summary>The output-token hint for a rewrite batch.</summary>
    public const int MaxOutputTokens = 32_768;

    private static readonly RecipeRewriteBatchValidator BatchValidator = new();

    public async Task<AiBatchResult<RewrittenRecipe>> RewriteRecipesAsync(
        IReadOnlyList<RecipeRewriteSource> recipes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipes);
        await BatchValidator.ValidateAndThrowAsync(recipes, cancellationToken);

        var failures = new List<AiItemFailure>();
        var accepted = new List<RecipeRewriteSource>();
        foreach (var recipe in recipes)
        {
            var normalized = Normalize(recipe);
            var error = AiInputRules.CheckRecipe(new RecipeText(normalized.Title, normalized.Description, normalized.IngredientNames, normalized.Steps));
            if (error is null)
            {
                accepted.Add(normalized);
            }
            else
            {
                failures.Add(new AiItemFailure(recipe.Key, null, AiFailureReason.InputRejected, error));
            }
        }

        if (accepted.Count == 0)
        {
            return new AiBatchResult<RewrittenRecipe>([], failures, AiUsage.Zero);
        }

        var systemInstruction = RewritePrompts.SystemInstruction();
        var result = await AiBatchRunner.RunAsync<RecipeRewriteSource, RewriteOutputPayload, RewrittenRecipe>(
            client,
            accepted,
            recipe => recipe.Key,
            language: null,
            chunk => new AiJsonRequest(
                AiTask.RewriteRecipes,
                systemInstruction,
                RewritePrompts.UserContent(chunk),
                RewriteResponseSchema.Create(chunk.Count),
                MaxOutputTokens),
            RewriteOutputValidator.Validate,
            cancellationToken);

        return result with { Failures = [.. failures, .. result.Failures] };
    }

    /// <summary>Total characters of all text fields: the unit of the per-batch size budget.</summary>
    public static int CharacterCount(RecipeRewriteSource recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        return (recipe.Title?.Length ?? 0)
            + (recipe.Description?.Length ?? 0)
            + (recipe.IngredientNames?.Sum(name => name?.Length ?? 0) ?? 0)
            + (recipe.Steps?.Sum(step => step?.Length ?? 0) ?? 0);
    }

    private static RecipeRewriteSource Normalize(RecipeRewriteSource recipe)
    {
        var text = AiInputRules.Normalize(new RecipeText(recipe.Title, recipe.Description, recipe.IngredientNames, recipe.Steps));
        return recipe with
        {
            Title = text.Title,
            Description = text.Description,
            IngredientNames = text.IngredientNames,
            Steps = text.Steps,
        };
    }
}

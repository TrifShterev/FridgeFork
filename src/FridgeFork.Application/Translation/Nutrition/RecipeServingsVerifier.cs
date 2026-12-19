using FluentValidation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Validation;
using FridgeFork.Application.Translation.Wire;

namespace FridgeFork.Application.Translation.Nutrition;

/// <summary>
/// <see cref="IRecipeServingsVerifier"/> over <see cref="IStructuredAiClient"/> (sync, route <c>verify-recipe-servings</c>) and
/// <see cref="IAiBatchClient"/> (batch, route <c>bulk-verify-servings</c>). Both routes are seeded with no fallback model and the catalogue
/// forbids one (<c>AiFeatureInfo.FallbackAllowed</c>), so a failed answer is a reported failure, never a second model's opinion.
/// Stateless: a batch plan is rebuilt from the request on every call. Batch request ids are <c>s:{chunk}:{fingerprint}</c>.
/// </summary>
public sealed class RecipeServingsVerifier(IStructuredAiClient client, IAiBatchClient batchClient) : IRecipeServingsVerifier
{
    private const int MaxHint = 10_000_000;

    private static readonly RecipeServingsBatchRequestValidator RequestValidator = new();

    public async Task<AiBatchResult<RecipeServingsVerdict>> VerifyAsync(
        IReadOnlyList<RecipeServingsInput> recipes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipes);
        await RequestValidator.ValidateAndThrowAsync(new RecipeServingsBatchRequest(recipes), cancellationToken);

        var (accepted, rejected) = Screen(recipes);
        var items = new List<RecipeServingsVerdict>();
        var failures = new List<AiItemFailure>(rejected);
        var usage = AiUsage.Zero;
        var systemInstruction = RecipeServingsPrompts.SystemInstruction();
        foreach (var chunk in accepted.Chunk(RecipeServingsLimits.ChunkSize))
        {
            var result = await AiBatchRunner.RunAsync<RecipeServingsInput, RecipeServingsOutputPayload, RecipeServingsVerdict>(
                client,
                chunk,
                recipe => recipe.Key,
                language: null,
                part => BuildRequest(systemInstruction, part),
                RecipeServingsValidator.Validate,
                cancellationToken);
            items.AddRange(result.Items);
            failures.AddRange(result.Failures);
            usage += result.Usage;
        }

        return new AiBatchResult<RecipeServingsVerdict>(items, failures, usage);
    }

    public async Task<BatchTranslationTicket> SubmitAsync(RecipeServingsBatchRequest request, CancellationToken cancellationToken = default)
    {
        var plan = await PlanAsync(request, cancellationToken);
        return await ChunkedBatch.SubmitAsync(batchClient, NutritionAiFeatureKeys.BulkVerifyServings, plan, cancellationToken);
    }

    public async Task<BatchTranslationPoll<RecipeServingsVerdict>> PollAsync(
        string batchId,
        RecipeServingsBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        var plan = await PlanAsync(request, cancellationToken);
        return await ChunkedBatch.PollAsync<RecipeServingsInput, RecipeServingsOutputPayload, RecipeServingsVerdict>(
            batchClient,
            batchId,
            plan,
            recipe => recipe.Key,
            RecipeServingsValidator.Validate,
            cancellationToken);
    }

    public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        return batchClient.DeleteAsync(batchId, cancellationToken);
    }

    private static AiJsonRequest BuildRequest(string systemInstruction, IReadOnlyList<RecipeServingsInput> part) =>
        new(
            AiTask.VerifyRecipeServings,
            systemInstruction,
            RecipeServingsPrompts.UserContent(part),
            RecipeServingsSchemas.Verdicts(part.Count),
            RecipeServingsLimits.MaxOutputTokens);

    private async Task<ChunkedBatchPlan<RecipeServingsInput>> PlanAsync(RecipeServingsBatchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequestValidator.ValidateAndThrowAsync(request, cancellationToken);

        var (accepted, rejected) = Screen(request.Recipes);
        var systemInstruction = RecipeServingsPrompts.SystemInstruction();
        return ChunkedBatch.Plan("s", accepted, rejected, RecipeServingsLimits.ChunkSize, recipe => recipe.Key, part => BuildRequest(systemInstruction, part));
    }

    /// <summary>Normalizes text, cuts steps, and splits off the recipes that break an input rule (never sent).</summary>
    private static (List<RecipeServingsInput> Accepted, List<AiItemFailure> Rejected) Screen(IReadOnlyList<RecipeServingsInput> recipes)
    {
        var accepted = new List<RecipeServingsInput>();
        var rejected = new List<AiItemFailure>();
        foreach (var recipe in recipes)
        {
            var asStructure = AiInputRules.Normalize(new RecipeStructureInput(recipe.Key, recipe.Title, recipe.IngredientLines, recipe.Steps));
            var normalized = recipe with
            {
                Title = asStructure.Title,
                IngredientLines = asStructure.IngredientLines,
                Steps = asStructure.Steps
                    .Take(RecipeStructuringLimits.MaxStepsSent)
                    .Select(step => step.Length <= RecipeStructuringLimits.MaxStepCharactersSent ? step : step[..RecipeStructuringLimits.MaxStepCharactersSent])
                    .ToArray(),
                Course = recipe.Course is null ? null : PlainTextRules.NormalizeLine(recipe.Course),
                Cuisine = recipe.Cuisine is null ? null : PlainTextRules.NormalizeLine(recipe.Cuisine),
            };

            var error = AiInputRules.CheckRecipeForStructuring(asStructure)
                ?? OptionalLabel(normalized.Course, "course")
                ?? OptionalLabel(normalized.Cuisine, "cuisine")
                ?? CheckHint(normalized.TotalKcal, "totalKcal")
                ?? CheckHint(normalized.TotalMassGrams, "totalMassGrams");
            if (error is null)
            {
                accepted.Add(normalized);
            }
            else
            {
                rejected.Add(new AiItemFailure(recipe.Key, null, AiFailureReason.InputRejected, error));
            }
        }

        return (accepted, rejected);
    }

    private static string? OptionalLabel(string? value, string field) =>
        value is { Length: > 0 } ? PlainTextRules.Check(value, field, RecipeServingsLimits.MaxLabelLength, allowEmpty: false, allowNewLines: false) : null;

    private static string? CheckHint(int? value, string field) =>
        value is null or (>= 0 and <= MaxHint) ? null : $"{field} is out of range.";
}

/// <summary>Structural rules for a servings submission: 1 to 5,000 non-null recipes with unique, valid keys and non-null lists. Content rules are applied per item by the verifier.</summary>
public sealed class RecipeServingsBatchRequestValidator : AbstractValidator<RecipeServingsBatchRequest>
{
    public RecipeServingsBatchRequestValidator()
    {
        RuleFor(request => request.Recipes).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(recipes => recipes.Count is >= 1 and <= RecipeServingsLimits.MaxRecipesPerBatch)
            .WithMessage($"A servings batch holds 1 to {RecipeServingsLimits.MaxRecipesPerBatch} recipes.")
            .Must(recipes => recipes.All(recipe => recipe is not null && recipe.IngredientLines is not null && recipe.Steps is not null))
            .WithMessage("A recipe, its ingredient lines or its steps are null.")
            .Must(recipes => AiInputRules.AreValidUniqueKeys(recipes.Select(recipe => recipe.Key)))
            .WithMessage("Every recipe key must be unique and 1-64 characters of A-Z a-z 0-9 _ . : -");
    }
}

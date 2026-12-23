using FluentValidation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Application.Translation.Validation;

namespace FridgeFork.Application.Translation.Nutrition;

/// <summary>
/// <see cref="IDishTypeClassifier"/> over <see cref="IStructuredAiClient"/> (sync) and <see cref="IAiBatchClient"/> (batch). The model for
/// each path comes from its route (<c>classify-dish-types</c>, and <c>bulk-shop-hints</c> for batches); the one retry on the fallback model
/// is the client's. Stateless: a batch plan is rebuilt from the request on every call. Batch request ids are <c>d:{chunk}:{fingerprint}</c>.
/// </summary>
public sealed class DishTypeClassifier(IStructuredAiClient client, IAiBatchClient batchClient) : IDishTypeClassifier
{
    private static readonly DishTypeBatchRequestValidator RequestValidator = new();

    public async Task<AiBatchResult<DishTypeLabel>> ClassifyAsync(
        IReadOnlyList<DishTypeInput> recipes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipes);
        await RequestValidator.ValidateAndThrowAsync(new DishTypeBatchRequest(recipes), cancellationToken);

        var (accepted, rejected) = Screen(recipes);
        var labels = new List<DishTypeLabel>();
        var failures = new List<AiItemFailure>(rejected);
        var usage = AiUsage.Zero;
        var systemInstruction = DishTypePrompts.SystemInstruction();
        foreach (var chunk in accepted.Chunk(DishTypeLimits.ChunkSize))
        {
            var result = await AiBatchRunner.RunAsync<DishTypeInput, DishTypeOutputPayload, DishTypeLabel>(
                client,
                chunk,
                recipe => recipe.Key,
                language: null,
                part => BuildRequest(systemInstruction, part),
                DishTypeValidator.Validate,
                cancellationToken);
            labels.AddRange(result.Items);
            failures.AddRange(result.Failures);
            usage += result.Usage;
        }

        return new AiBatchResult<DishTypeLabel>(labels, failures, usage);
    }

    public async Task<BatchTranslationTicket> SubmitAsync(DishTypeBatchRequest request, CancellationToken cancellationToken = default)
    {
        var plan = await PlanAsync(request, cancellationToken);
        return await ChunkedBatch.SubmitAsync(batchClient, AiFeatureCatalog.BatchFeatureForTask(AiTask.ClassifyDishTypes), plan, cancellationToken);
    }

    public async Task<BatchTranslationPoll<DishTypeLabel>> PollAsync(
        string batchId,
        DishTypeBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        var plan = await PlanAsync(request, cancellationToken);
        return await ChunkedBatch.PollAsync<DishTypeInput, DishTypeOutputPayload, DishTypeLabel>(
            batchClient,
            batchId,
            plan,
            recipe => recipe.Key,
            DishTypeValidator.Validate,
            cancellationToken);
    }

    public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        return batchClient.DeleteAsync(batchId, cancellationToken);
    }

    private static AiJsonRequest BuildRequest(string systemInstruction, IReadOnlyList<DishTypeInput> part) =>
        new(
            AiTask.ClassifyDishTypes,
            systemInstruction,
            DishTypePrompts.UserContent(part),
            DishTypeSchemas.Labels(part.Count),
            DishTypeLimits.MaxOutputTokens);

    private async Task<ChunkedBatchPlan<DishTypeInput>> PlanAsync(DishTypeBatchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequestValidator.ValidateAndThrowAsync(request, cancellationToken);

        var (accepted, rejected) = Screen(request.Recipes);
        var systemInstruction = DishTypePrompts.SystemInstruction();
        return ChunkedBatch.Plan("d", accepted, rejected, DishTypeLimits.ChunkSize, recipe => recipe.Key, part => BuildRequest(systemInstruction, part));
    }

    /// <summary>Normalizes and cuts text, and splits off the recipes whose text still breaks an input rule (never sent).</summary>
    private static (List<DishTypeInput> Accepted, List<AiItemFailure> Rejected) Screen(IReadOnlyList<DishTypeInput> recipes)
    {
        var accepted = new List<DishTypeInput>();
        var rejected = new List<AiItemFailure>();
        foreach (var recipe in recipes)
        {
            var normalized = Normalize(recipe);
            var error = Check(normalized);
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

    private static DishTypeInput Normalize(DishTypeInput recipe) =>
        recipe with
        {
            Title = Cut(PlainTextRules.NormalizeLine(recipe.Title), DishTypeLimits.MaxTitleLength),
            Course = Cut(PlainTextRules.NormalizeLine(recipe.Course), DishTypeLimits.MaxLabelLength),
            SourceCategory = Cut(PlainTextRules.NormalizeLine(recipe.SourceCategory), DishTypeLimits.MaxLabelLength),
            IngredientNames = Lines(recipe.IngredientNames)
                .Take(DishTypeLimits.MaxIngredients)
                .Select(name => Cut(name, DishTypeLimits.MaxIngredientNameLength))
                .ToArray(),
            Steps = FirstAndLast(Lines(recipe.Steps).ToArray()).Select(ShortenStep).ToArray(),
        };

    private static IEnumerable<string> Lines(IReadOnlyList<string> lines) =>
        lines.Select(PlainTextRules.NormalizeLine).Where(line => line.Length > 0);

    private static string Cut(string value, int maxLength) => value.Length <= maxLength ? value : value[..maxLength].TrimEnd();

    /// <summary>The first three and the last seven steps of a long method: the oven or the simmering is usually near the end.</summary>
    private static IEnumerable<string> FirstAndLast(string[] steps)
    {
        const int First = 3;
        return steps.Length <= DishTypeLimits.MaxStepsSent
            ? steps
            : steps.Take(First).Concat(steps.TakeLast(DishTypeLimits.MaxStepsSent - First));
    }

    private static string ShortenStep(string step)
    {
        if (step.Length <= DishTypeLimits.MaxStepCharactersSent)
        {
            return step;
        }

        const string Gap = " ... ";
        var half = (DishTypeLimits.MaxStepCharactersSent - Gap.Length) / 2;
        return string.Concat(step.AsSpan(0, half), Gap, step.AsSpan(step.Length - half));
    }

    private static string? Check(DishTypeInput recipe)
    {
        var error = PlainTextRules.Check(recipe.Title, "title", DishTypeLimits.MaxTitleLength, allowEmpty: false, allowNewLines: false)
            ?? PlainTextRules.Check(recipe.Course, "course", DishTypeLimits.MaxLabelLength, allowEmpty: true, allowNewLines: false)
            ?? PlainTextRules.Check(recipe.SourceCategory, "sourceCategory", DishTypeLimits.MaxLabelLength, allowEmpty: true, allowNewLines: false);
        foreach (var name in recipe.IngredientNames)
        {
            error ??= PlainTextRules.Check(name, "ingredient", DishTypeLimits.MaxIngredientNameLength, allowEmpty: false, allowNewLines: false);
        }

        foreach (var step in recipe.Steps)
        {
            error ??= PlainTextRules.Check(step, "step", DishTypeLimits.MaxStepCharactersSent, allowEmpty: false, allowNewLines: false);
        }

        return error;
    }
}

/// <summary>Structural rules for a submission: 1 to 5,000 non-null recipes with unique, valid keys. Content rules are applied per item by the classifier.</summary>
public sealed class DishTypeBatchRequestValidator : AbstractValidator<DishTypeBatchRequest>
{
    public DishTypeBatchRequestValidator()
    {
        RuleFor(request => request.Recipes).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(recipes => recipes.Count is >= 1 and <= DishTypeLimits.MaxRecipesPerBatch)
            .WithMessage($"A dish-type batch holds 1 to {DishTypeLimits.MaxRecipesPerBatch} recipes.")
            .Must(recipes => recipes.All(recipe => recipe is not null && recipe.IngredientNames is not null && recipe.Steps is not null))
            .WithMessage("A recipe, its ingredient names or its steps are null.")
            .Must(recipes => AiInputRules.AreValidUniqueKeys(recipes.Select(recipe => recipe.Key)))
            .WithMessage("Every recipe key must be unique and 1-64 characters of A-Z a-z 0-9 _ . : -");
    }
}

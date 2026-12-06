using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Application.Translation.Prompts;
using FridgeFork.Application.Translation.Validation;
using FridgeFork.Application.Translation.Wire;

namespace FridgeFork.Application.Translation;

/// <summary>
/// <see cref="IBatchTranslationService"/> over <see cref="IAiBatchClient"/>. Stateless: the plan (which provider request
/// holds which items) is rebuilt from the request on every call, so a later process can resume from a batch id alone.
/// <list type="bullet">
/// <item>Recipe request ids are <c>r:{lang}:{key}</c>: one recipe, one target language.</item>
/// <item>Product request ids are <c>p:{lang}:{chunk}:{fingerprint}</c>. The fingerprint is a hash of the chunk's keys,
/// so a poll with a different product list fails those items instead of mixing up answers.</item>
/// </list>
/// </summary>
public sealed class BatchTranslationService(IAiBatchClient client, TranslationGlossary glossary) : IBatchTranslationService
{
    private static readonly BatchRecipeRequestValidator RecipeValidator = new();
    private static readonly BatchProductRequestValidator ProductValidator = new();

    public async Task<BatchTranslationTicket> SubmitRecipesAsync(
        RecipeTranslationBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        var plan = await PlanRecipesAsync(request, cancellationToken);
        return await SubmitAsync(plan, cancellationToken);
    }

    public async Task<BatchTranslationPoll<TranslatedRecipe>> PollRecipesAsync(
        string batchId,
        RecipeTranslationBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        var plan = await PlanRecipesAsync(request, cancellationToken);
        return await PollAsync<RecipeTranslationSource, RecipeTranslationOutputPayload, TranslatedRecipe>(
            batchId,
            plan,
            item => item.Key,
            (unit, output) => TranslationOutputValidator.ValidateRecipes(unit.Items, output, unit.Target),
            cancellationToken);
    }

    public async Task<BatchTranslationTicket> SubmitProductsAsync(
        ProductTranslationBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        var plan = await PlanProductsAsync(request, cancellationToken);
        return await SubmitAsync(plan, cancellationToken);
    }

    public async Task<BatchTranslationPoll<TranslatedProduct>> PollProductsAsync(
        string batchId,
        ProductTranslationBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        var plan = await PlanProductsAsync(request, cancellationToken);
        return await PollAsync<ProductTranslationSource, ProductTranslationOutputPayload, TranslatedProduct>(
            batchId,
            plan,
            item => item.Key,
            (unit, output) => TranslationOutputValidator.ValidateProducts(unit.Items, output, unit.Target),
            cancellationToken);
    }

    public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        return client.DeleteAsync(batchId, cancellationToken);
    }

    private async Task<BatchPlan<RecipeTranslationSource>> PlanRecipesAsync(
        RecipeTranslationBatchRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RecipeValidator.ValidateAndThrowAsync(request, cancellationToken);

        var rejected = new List<AiItemFailure>();
        var accepted = new List<RecipeTranslationSource>();
        foreach (var recipe in request.Recipes)
        {
            var normalized = recipe with { Text = AiInputRules.Normalize(recipe.Text) };
            var error = AiInputRules.CheckRecipe(normalized.Text);
            if (error is null)
            {
                accepted.Add(normalized);
            }
            else
            {
                rejected.AddRange(request.Targets.Select(target =>
                    new AiItemFailure(recipe.Key, target, AiFailureReason.InputRejected, error)));
            }
        }

        var units = new List<BatchUnit<RecipeTranslationSource>>();
        foreach (var target in request.Targets)
        {
            var systemInstruction = TranslationPrompts.RecipeSystemInstruction(request.Source, target, glossary);
            foreach (var recipe in accepted)
            {
                units.Add(new BatchUnit<RecipeTranslationSource>(
                    $"r:{target.ToIsoCode()}:{recipe.Key}",
                    target,
                    [recipe],
                    new AiJsonRequest(
                        AiTask.TranslateRecipes,
                        systemInstruction,
                        TranslationPrompts.RecipeUserContent(request.Source, target, [recipe]),
                        AiResponseSchemas.RecipeTranslation(1),
                        TranslationService.RecipeMaxOutputTokens)));
            }
        }

        return new BatchPlan<RecipeTranslationSource>(units, rejected);
    }

    private async Task<BatchPlan<ProductTranslationSource>> PlanProductsAsync(
        ProductTranslationBatchRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await ProductValidator.ValidateAndThrowAsync(request, cancellationToken);

        var rejected = new List<AiItemFailure>();
        var accepted = new List<ProductTranslationSource>();
        foreach (var product in request.Products)
        {
            var normalized = AiInputRules.Normalize(product);
            var error = AiInputRules.CheckProduct(normalized);
            if (error is null)
            {
                accepted.Add(normalized);
            }
            else
            {
                rejected.AddRange(request.Targets.Select(target =>
                    new AiItemFailure(product.Key, target, AiFailureReason.InputRejected, error)));
            }
        }

        var units = new List<BatchUnit<ProductTranslationSource>>();
        var chunks = accepted.Chunk(BatchTranslationLimits.ProductChunkSize).ToArray();
        foreach (var target in request.Targets)
        {
            var systemInstruction = TranslationPrompts.ProductSystemInstruction(request.Source, target, glossary);
            for (var index = 0; index < chunks.Length; index++)
            {
                var chunk = chunks[index];
                units.Add(new BatchUnit<ProductTranslationSource>(
                    $"p:{target.ToIsoCode()}:{index}:{Fingerprint(chunk.Select(product => product.Key))}",
                    target,
                    chunk,
                    new AiJsonRequest(
                        AiTask.TranslateProducts,
                        systemInstruction,
                        TranslationPrompts.ProductUserContent(request.Source, target, chunk),
                        AiResponseSchemas.ProductTranslation(chunk.Length),
                        TranslationService.ProductMaxOutputTokens)));
            }
        }

        return new BatchPlan<ProductTranslationSource>(units, rejected);
    }

    private async Task<BatchTranslationTicket> SubmitAsync<TSource>(BatchPlan<TSource> plan, CancellationToken cancellationToken)
    {
        if (plan.Units.Count == 0)
        {
            return new BatchTranslationTicket(null, 0, plan.Rejected);
        }

        var batchId = await client.SubmitAsync(
            FridgeFork.Domain.Ai.AiFeatureKeys.BulkTranslate,
            plan.Units.Select(unit => new AiBatchRequestItem(unit.CustomId, unit.Request)).ToArray(),
            cancellationToken);
        return new BatchTranslationTicket(batchId, plan.Units.Count, plan.Rejected);
    }

    private async Task<BatchTranslationPoll<TResult>> PollAsync<TSource, TOutput, TResult>(
        string batchId,
        BatchPlan<TSource> plan,
        Func<TSource, string> keyOf,
        Func<BatchUnit<TSource>, TOutput, AiBatchResult<TResult>> validate,
        CancellationToken cancellationToken)
        where TOutput : class
    {
        var status = await client.GetStatusAsync(batchId, cancellationToken);
        if (status.State != AiBatchState.Completed)
        {
            return new BatchTranslationPoll<TResult>(status, null);
        }

        var results = await client.GetResultsAsync(batchId, cancellationToken);
        var byId = new Dictionary<string, AiBatchItemResult>(StringComparer.Ordinal);
        foreach (var item in results.Items)
        {
            byId.TryAdd(item.CustomId, item);
        }

        var items = new List<TResult>();
        var failures = new List<AiItemFailure>(plan.Rejected);
        foreach (var unit in plan.Units)
        {
            if (!byId.TryGetValue(unit.CustomId, out var result))
            {
                failures.AddRange(FailAll(unit, keyOf, AiFailureReason.MissingFromOutput, "The batch has no result for this request."));
                continue;
            }

            if (result.Response is not { } response)
            {
                failures.AddRange(FailAll(unit, keyOf, AiFailureReason.Unparseable, result.Error ?? "The provider returned an error for this request."));
                continue;
            }

            switch (response.FinishReason)
            {
                case AiFinishReason.Completed:
                    break;
                case AiFinishReason.Truncated:
                    failures.AddRange(FailAll(unit, keyOf, AiFailureReason.Truncated, "The answer was cut off at the output-token limit."));
                    continue;
                case AiFinishReason.Blocked:
                    failures.AddRange(FailAll(unit, keyOf, AiFailureReason.Blocked, "The provider blocked the prompt or the answer."));
                    continue;
                default:
                    failures.AddRange(FailAll(unit, keyOf, AiFailureReason.Unparseable, "The model stopped without a complete answer."));
                    continue;
            }

            if (!AiJson.TryDeserialize<TOutput>(response.Json, out var output, out var error))
            {
                failures.AddRange(FailAll(unit, keyOf, AiFailureReason.Unparseable, error));
                continue;
            }

            var validated = validate(unit, output);
            items.AddRange(validated.Items);
            failures.AddRange(validated.Failures);
        }

        return new BatchTranslationPoll<TResult>(status, new AiBatchResult<TResult>(items, failures, results.Usage));
    }

    private static IEnumerable<AiItemFailure> FailAll<TSource>(
        BatchUnit<TSource> unit,
        Func<TSource, string> keyOf,
        AiFailureReason reason,
        string detail) =>
        unit.Items.Select(item => new AiItemFailure(keyOf(item), unit.Target, reason, detail));

    /// <summary>Eight hex characters of SHA-256 over the keys: enough to detect a changed chunk, short enough for a request id.</summary>
    private static string Fingerprint(IEnumerable<string> keys)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', keys)));
        return Convert.ToHexStringLower(hash.AsSpan(0, 4));
    }

    private sealed record BatchUnit<TSource>(string CustomId, TranslationLanguage Target, IReadOnlyList<TSource> Items, AiJsonRequest Request);

    private sealed record BatchPlan<TSource>(IReadOnlyList<BatchUnit<TSource>> Units, IReadOnlyList<AiItemFailure> Rejected);
}

/// <summary>Structural rules for a bulk recipe submission. Per-item content rules are applied by the service.</summary>
public sealed class BatchRecipeRequestValidator : AbstractValidator<RecipeTranslationBatchRequest>
{
    public BatchRecipeRequestValidator()
    {
        RuleFor(request => request.Source).IsInEnum();

        RuleFor(request => request.Targets).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(TargetRules.AreValid).WithMessage(TargetRules.Message);

        RuleFor(request => request)
            .Must(request => request.Targets is null || !request.Targets.Contains(request.Source))
            .WithName("Targets")
            .WithMessage("A target language must differ from the source language.");

        RuleFor(request => request.Recipes).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(recipes => recipes.Count is >= 1 and <= BatchTranslationLimits.MaxRecipesPerBatch)
            .WithMessage($"A bulk batch holds 1 to {BatchTranslationLimits.MaxRecipesPerBatch} recipes.")
            .Must(recipes => recipes.All(recipe => recipe?.Text is not null))
            .WithMessage("Every recipe needs text.")
            .Must(recipes => AiInputRules.AreValidUniqueKeys(recipes.Select(recipe => recipe.Key)))
            .WithMessage("Every recipe key must be unique and 1-64 characters of A-Z a-z 0-9 _ . : -");
    }
}

/// <summary>Structural rules for a bulk product submission.</summary>
public sealed class BatchProductRequestValidator : AbstractValidator<ProductTranslationBatchRequest>
{
    public BatchProductRequestValidator()
    {
        RuleFor(request => request.Source).IsInEnum();

        RuleFor(request => request.Targets).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(TargetRules.AreValid).WithMessage(TargetRules.Message);

        RuleFor(request => request)
            .Must(request => request.Targets is null || !request.Targets.Contains(request.Source))
            .WithName("Targets")
            .WithMessage("A target language must differ from the source language.");

        RuleFor(request => request.Products).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(products => products.Count is >= 1 and <= BatchTranslationLimits.MaxProductsPerBatch)
            .WithMessage($"A bulk batch holds 1 to {BatchTranslationLimits.MaxProductsPerBatch} products.")
            .Must(products => products.All(product => product is not null))
            .WithMessage("A product is null.")
            .Must(products => AiInputRules.AreValidUniqueKeys(products.Select(product => product.Key)))
            .WithMessage("Every product key must be unique and 1-64 characters of A-Z a-z 0-9 _ . : -");
    }
}

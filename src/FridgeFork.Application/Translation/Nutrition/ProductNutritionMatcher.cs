using FluentValidation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Application.Translation.Validation;
using FridgeFork.Application.Translation.Wire;

namespace FridgeFork.Application.Translation.Nutrition;

/// <summary>
/// <see cref="IProductNutritionMatcher"/> over <see cref="IStructuredAiClient"/> (sync) and <see cref="IAiBatchClient"/> (batch). The model
/// for each path comes from its route (<c>match-product-nutrition</c>, and <c>bulk-shop-hints</c> for batches); the one retry on the fallback
/// model is the client's. Stateless: a batch plan is rebuilt from the request on every call. Batch request ids are <c>n:{chunk}:{fingerprint}</c>.
/// </summary>
public sealed class ProductNutritionMatcher(IStructuredAiClient client, IAiBatchClient batchClient) : IProductNutritionMatcher
{
    private static readonly ProductNutritionBatchRequestValidator RequestValidator = new();

    public async Task<AiBatchResult<ProductNutritionPick>> MatchAsync(
        IReadOnlyList<ProductNutritionInput> products,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(products);
        await RequestValidator.ValidateAndThrowAsync(new ProductNutritionBatchRequest(products), cancellationToken);

        var (accepted, rejected) = Screen(products);
        var items = new List<ProductNutritionPick>();
        var failures = new List<AiItemFailure>(rejected);
        var usage = AiUsage.Zero;
        var systemInstruction = ProductNutritionPrompts.SystemInstruction();
        foreach (var chunk in accepted.Chunk(ProductNutritionLimits.ChunkSize))
        {
            var result = await AiBatchRunner.RunAsync<ProductNutritionInput, ProductNutritionOutputPayload, ProductNutritionPick>(
                client,
                chunk,
                product => product.Key,
                language: null,
                part => BuildRequest(systemInstruction, part),
                ProductNutritionValidator.Validate,
                cancellationToken);
            items.AddRange(result.Items);
            failures.AddRange(result.Failures);
            usage += result.Usage;
        }

        return new AiBatchResult<ProductNutritionPick>(items, failures, usage);
    }

    public async Task<BatchTranslationTicket> SubmitAsync(ProductNutritionBatchRequest request, CancellationToken cancellationToken = default)
    {
        var plan = await PlanAsync(request, cancellationToken);
        return await ChunkedBatch.SubmitAsync(batchClient, AiFeatureCatalog.BatchFeatureForTask(AiTask.MatchProductNutrition), plan, cancellationToken);
    }

    public async Task<BatchTranslationPoll<ProductNutritionPick>> PollAsync(
        string batchId,
        ProductNutritionBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        var plan = await PlanAsync(request, cancellationToken);
        return await ChunkedBatch.PollAsync<ProductNutritionInput, ProductNutritionOutputPayload, ProductNutritionPick>(
            batchClient,
            batchId,
            plan,
            product => product.Key,
            ProductNutritionValidator.Validate,
            cancellationToken);
    }

    public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        return batchClient.DeleteAsync(batchId, cancellationToken);
    }

    private static AiJsonRequest BuildRequest(string systemInstruction, IReadOnlyList<ProductNutritionInput> part) =>
        new(
            AiTask.MatchProductNutrition,
            systemInstruction,
            ProductNutritionPrompts.UserContent(part),
            ProductNutritionSchemas.Picks(part.Count),
            ProductNutritionLimits.MaxOutputTokens);

    private async Task<ChunkedBatchPlan<ProductNutritionInput>> PlanAsync(ProductNutritionBatchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequestValidator.ValidateAndThrowAsync(request, cancellationToken);

        var (accepted, rejected) = Screen(request.Products);
        var systemInstruction = ProductNutritionPrompts.SystemInstruction();
        return ChunkedBatch.Plan("n", accepted, rejected, ProductNutritionLimits.ChunkSize, product => product.Key, part => BuildRequest(systemInstruction, part));
    }

    /// <summary>Normalizes text and splits off the products whose text breaks an input rule (never sent).</summary>
    private static (List<ProductNutritionInput> Accepted, List<AiItemFailure> Rejected) Screen(IReadOnlyList<ProductNutritionInput> products)
    {
        var accepted = new List<ProductNutritionInput>();
        var rejected = new List<AiItemFailure>();
        foreach (var product in products)
        {
            var normalized = Normalize(product);
            var error = Check(normalized);
            if (error is null)
            {
                accepted.Add(normalized);
            }
            else
            {
                rejected.Add(new AiItemFailure(product.Key, null, AiFailureReason.InputRejected, error));
            }
        }

        return (accepted, rejected);
    }

    private static ProductNutritionInput Normalize(ProductNutritionInput product) =>
        product with
        {
            BgName = PlainTextRules.NormalizeLine(product.BgName),
            EnName = product.EnName is null ? null : PlainTextRules.NormalizeLine(product.EnName),
            FiName = product.FiName is null ? null : PlainTextRules.NormalizeLine(product.FiName),
            Synonyms = (product.Synonyms ?? []).Select(PlainTextRules.NormalizeLine).Where(synonym => synonym.Length > 0).Distinct(StringComparer.Ordinal).ToArray(),
            Category = product.Category is null ? null : PlainTextRules.NormalizeLine(product.Category),
            Candidates = (product.Candidates ?? []).Select(candidate => candidate with
            {
                Name = PlainTextRules.NormalizeLine(candidate.Name),
                Source = PlainTextRules.NormalizeLine(candidate.Source),
                State = PlainTextRules.NormalizeLine(candidate.State),
                Summary = PlainTextRules.NormalizeLine(candidate.Summary),
            }).ToArray(),
        };

    private static string? Check(ProductNutritionInput product)
    {
        var error = PlainTextRules.Check(product.BgName, "bgName", ProductNutritionLimits.MaxNameLength, allowEmpty: false, allowNewLines: false);
        error ??= OptionalText(product.EnName, "enName", ProductNutritionLimits.MaxNameLength);
        error ??= OptionalText(product.FiName, "fiName", ProductNutritionLimits.MaxNameLength);
        error ??= OptionalText(product.Category, "category", ProductNutritionLimits.MaxCategoryLength);
        if (error is not null)
        {
            return error;
        }

        if (product.Synonyms.Count > ProductNutritionLimits.MaxSynonyms)
        {
            return $"synonyms has more than {ProductNutritionLimits.MaxSynonyms} entries.";
        }

        foreach (var synonym in product.Synonyms)
        {
            if (PlainTextRules.Check(synonym, "synonym", ProductNutritionLimits.MaxNameLength, allowEmpty: false, allowNewLines: false) is { } synonymError)
            {
                return synonymError;
            }
        }

        if (product.Candidates.Count is 0 or > ProductNutritionLimits.MaxCandidates)
        {
            return $"A product needs 1 to {ProductNutritionLimits.MaxCandidates} candidates.";
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in product.Candidates)
        {
            if (!AiInputRules.IsValidKey(candidate.Key) || string.Equals(candidate.Key, ProductNutritionVocabulary.None, StringComparison.Ordinal) || !seen.Add(candidate.Key))
            {
                return "Candidate keys must be unique, valid keys and never 'none'.";
            }

            var candidateError = PlainTextRules.Check(candidate.Name, "candidate name", ProductNutritionLimits.MaxNameLength, allowEmpty: false, allowNewLines: false)
                ?? PlainTextRules.Check(candidate.Source, "candidate source", ProductNutritionLimits.MaxLabelLength, allowEmpty: false, allowNewLines: false)
                ?? PlainTextRules.Check(candidate.State, "candidate state", ProductNutritionLimits.MaxLabelLength, allowEmpty: false, allowNewLines: false)
                ?? PlainTextRules.Check(candidate.Summary, "candidate summary", ProductNutritionLimits.MaxSummaryLength, allowEmpty: true, allowNewLines: false);
            if (candidateError is not null)
            {
                return candidateError;
            }
        }

        return null;
    }

    private static string? OptionalText(string? value, string field, int maxLength) =>
        value is { Length: > 0 } ? PlainTextRules.Check(value, field, maxLength, allowEmpty: false, allowNewLines: false) : null;
}

/// <summary>Structural rules for a matcher submission: 1 to 5,000 non-null products with unique, valid keys. Content rules are applied per item by the matcher.</summary>
public sealed class ProductNutritionBatchRequestValidator : AbstractValidator<ProductNutritionBatchRequest>
{
    public ProductNutritionBatchRequestValidator()
    {
        RuleFor(request => request.Products).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(products => products.Count is >= 1 and <= ProductNutritionLimits.MaxProductsPerBatch)
            .WithMessage($"A nutrition-match batch holds 1 to {ProductNutritionLimits.MaxProductsPerBatch} products.")
            .Must(products => products.All(product => product is not null && product.Candidates is not null && product.Synonyms is not null))
            .WithMessage("A product, its candidates or its synonyms are null.")
            .Must(products => AiInputRules.AreValidUniqueKeys(products.Select(product => product.Key)))
            .WithMessage("Every product key must be unique and 1-64 characters of A-Z a-z 0-9 _ . : -");
    }
}

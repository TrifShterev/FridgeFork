using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Validation;
using FridgeFork.Application.Translation.Wire;
using FridgeFork.Domain.Ai;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Translation.Allergens;

/// <summary>
/// <see cref="IProductAllergenDrafter"/> over <see cref="IStructuredAiClient"/> (sync) and <see cref="IAiBatchClient"/> (batch). The model
/// for each path comes from its route (<c>draft-product-allergens</c>, and <c>bulk-shop-hints</c> for batches); the one retry on the
/// fallback model is the client's. Stateless: a batch plan is rebuilt from the request on every call, so a later process resumes from the
/// batch id alone. Batch request ids are <c>a:{chunk}:{fingerprint}</c>; the fingerprint hashes the chunk's keys.
/// </summary>
public sealed class ProductAllergenDrafter(IStructuredAiClient client, IAiBatchClient batchClient, ILogger<ProductAllergenDrafter> logger)
    : IProductAllergenDrafter
{
    private static readonly ProductAllergenBatchRequestValidator RequestValidator = new();

    public async Task<AiBatchResult<ProductAllergenDraft>> DraftAsync(
        IReadOnlyList<ProductAllergenInput> products,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(products);
        await RequestValidator.ValidateAndThrowAsync(new ProductAllergenBatchRequest(products), cancellationToken);

        var (accepted, rejected) = Screen(products);
        var items = new List<ProductAllergenDraft>();
        var failures = new List<AiItemFailure>(rejected);
        var usage = AiUsage.Zero;
        var systemInstruction = ProductAllergenPrompts.SystemInstruction();
        foreach (var chunk in accepted.Chunk(ProductAllergenLimits.ChunkSize))
        {
            var result = await AiBatchRunner.RunAsync<ProductAllergenInput, ProductAllergenOutputPayload, ProductAllergenDraft>(
                client,
                chunk,
                product => product.Key,
                language: null,
                part => new AiJsonRequest(
                    AiTask.DraftProductAllergens,
                    systemInstruction,
                    ProductAllergenPrompts.UserContent(part),
                    ProductAllergenSchemas.Drafts(part.Count),
                    ProductAllergenLimits.MaxOutputTokens),
                (part, output) => ProductAllergenValidator.Validate(part, output, logger),
                cancellationToken);
            items.AddRange(result.Items);
            failures.AddRange(result.Failures);
            usage += result.Usage;
        }

        return new AiBatchResult<ProductAllergenDraft>(items, failures, usage);
    }

    public async Task<BatchTranslationTicket> SubmitAsync(ProductAllergenBatchRequest request, CancellationToken cancellationToken = default)
    {
        var plan = await PlanAsync(request, cancellationToken);
        if (plan.Units.Count == 0)
        {
            return new BatchTranslationTicket(null, 0, plan.Rejected);
        }

        var batchId = await batchClient.SubmitAsync(
            AiFeatureKeys.BulkShopHints,
            plan.Units.Select(unit => new AiBatchRequestItem(unit.CustomId, unit.Request)).ToArray(),
            cancellationToken);
        return new BatchTranslationTicket(batchId, plan.Units.Count, plan.Rejected);
    }

    public async Task<BatchTranslationPoll<ProductAllergenDraft>> PollAsync(
        string batchId,
        ProductAllergenBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        var plan = await PlanAsync(request, cancellationToken);

        var status = await batchClient.GetStatusAsync(batchId, cancellationToken);
        if (status.State != AiBatchState.Completed)
        {
            return new BatchTranslationPoll<ProductAllergenDraft>(status, null);
        }

        var results = await batchClient.GetResultsAsync(batchId, cancellationToken);
        var byId = new Dictionary<string, AiBatchItemResult>(StringComparer.Ordinal);
        foreach (var item in results.Items)
        {
            byId.TryAdd(item.CustomId, item);
        }

        var drafts = new List<ProductAllergenDraft>();
        var failures = new List<AiItemFailure>(plan.Rejected);
        foreach (var unit in plan.Units)
        {
            if (!byId.TryGetValue(unit.CustomId, out var result))
            {
                failures.AddRange(FailAll(unit, AiFailureReason.MissingFromOutput, "The batch has no result for this request."));
                continue;
            }

            if (result.Response is not { } response)
            {
                failures.AddRange(FailAll(unit, AiFailureReason.Unparseable, result.Error ?? "The provider returned an error for this request."));
                continue;
            }

            switch (response.FinishReason)
            {
                case AiFinishReason.Completed:
                    break;
                case AiFinishReason.Truncated:
                    failures.AddRange(FailAll(unit, AiFailureReason.Truncated, "The answer was cut off at the output-token limit."));
                    continue;
                case AiFinishReason.Blocked:
                    failures.AddRange(FailAll(unit, AiFailureReason.Blocked, "The provider blocked the prompt or the answer."));
                    continue;
                default:
                    failures.AddRange(FailAll(unit, AiFailureReason.Unparseable, "The model stopped without a complete answer."));
                    continue;
            }

            if (!AiJson.TryDeserialize<ProductAllergenOutputPayload>(response.Json, out var output, out var error))
            {
                failures.AddRange(FailAll(unit, AiFailureReason.Unparseable, error));
                continue;
            }

            var validated = ProductAllergenValidator.Validate(unit.Items, output, logger);
            drafts.AddRange(validated.Items);
            failures.AddRange(validated.Failures);
        }

        return new BatchTranslationPoll<ProductAllergenDraft>(status, new AiBatchResult<ProductAllergenDraft>(drafts, failures, results.Usage));
    }

    public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        return batchClient.DeleteAsync(batchId, cancellationToken);
    }

    private async Task<Plan> PlanAsync(ProductAllergenBatchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequestValidator.ValidateAndThrowAsync(request, cancellationToken);

        var (accepted, rejected) = Screen(request.Products);
        var systemInstruction = ProductAllergenPrompts.SystemInstruction();
        var units = accepted
            .Chunk(ProductAllergenLimits.ChunkSize)
            .Select((chunk, index) => new BatchUnit(
                $"a:{index}:{Fingerprint(chunk.Select(product => product.Key))}",
                chunk,
                new AiJsonRequest(
                    AiTask.DraftProductAllergens,
                    systemInstruction,
                    ProductAllergenPrompts.UserContent(chunk),
                    ProductAllergenSchemas.Drafts(chunk.Length),
                    ProductAllergenLimits.MaxOutputTokens)))
            .ToArray();
        return new Plan(units, rejected);
    }

    /// <summary>Normalizes names and splits off the products whose names are not plain text of an allowed length (never sent).</summary>
    private static (List<ProductAllergenInput> Accepted, List<AiItemFailure> Rejected) Screen(IReadOnlyList<ProductAllergenInput> products)
    {
        var accepted = new List<ProductAllergenInput>();
        var rejected = new List<AiItemFailure>();
        foreach (var product in products)
        {
            var normalized = product with
            {
                Name = PlainTextRules.NormalizeLine(product.Name),
                EnglishName = product.EnglishName is null ? null : PlainTextRules.NormalizeLine(product.EnglishName),
            };

            var error = PlainTextRules.Check(normalized.Name, "name", ProductAllergenLimits.MaxNameLength, allowEmpty: false, allowNewLines: false)
                ?? (normalized.EnglishName is { Length: > 0 }
                    ? PlainTextRules.Check(normalized.EnglishName, "englishName", ProductAllergenLimits.MaxNameLength, allowEmpty: false, allowNewLines: false)
                    : null);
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

    private static IEnumerable<AiItemFailure> FailAll(BatchUnit unit, AiFailureReason reason, string detail) =>
        unit.Items.Select(item => new AiItemFailure(item.Key, null, reason, detail));

    private static string Fingerprint(IEnumerable<string> keys)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', keys)));
        return Convert.ToHexStringLower(hash.AsSpan(0, 4));
    }

    private sealed record BatchUnit(string CustomId, IReadOnlyList<ProductAllergenInput> Items, AiJsonRequest Request);

    private sealed record Plan(IReadOnlyList<BatchUnit> Units, IReadOnlyList<AiItemFailure> Rejected);
}

/// <summary>Structural rules for an allergen submission: 1 to 2,000 non-null products with unique, valid keys. Content rules are applied per item by the drafter.</summary>
public sealed class ProductAllergenBatchRequestValidator : AbstractValidator<ProductAllergenBatchRequest>
{
    public ProductAllergenBatchRequestValidator()
    {
        RuleFor(request => request.Products).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(products => products.Count is >= 1 and <= ProductAllergenLimits.MaxProductsPerBatch)
            .WithMessage($"An allergen batch holds 1 to {ProductAllergenLimits.MaxProductsPerBatch} products.")
            .Must(products => products.All(product => product is not null))
            .WithMessage("A product is null.")
            .Must(products => AiInputRules.AreValidUniqueKeys(products.Select(product => product.Key)))
            .WithMessage("Every product key must be unique and 1-64 characters of A-Z a-z 0-9 _ . : -");
    }
}

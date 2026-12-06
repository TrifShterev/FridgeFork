using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Application.Translation.Validation;
using FridgeFork.Application.Translation.Wire;

namespace FridgeFork.Application.Translation.ShopHints;

/// <summary>
/// <see cref="IShopHintDrafter"/> over <see cref="IAiBatchClient"/> (OpenRouter batch API in real use, the in-memory fake by
/// default). Stateless: the plan is rebuilt from the request on every call, so a later process resumes from a batch id alone.
/// Request ids are <c>h:{lang}:{chunk}:{fingerprint}</c>; the fingerprint hashes the chunk's keys, so a poll with a different
/// product list fails those items instead of mixing up answers. Model choice and the one retry on the fallback model
/// (<c>openai/gpt-6-luna-pro</c>) are the batch client's, exactly as for bulk translation.
/// </summary>
public sealed class ShopHintDrafter(IAiBatchClient client, TranslationGlossary glossary) : IShopHintDrafter
{
    private static readonly ShopHintBatchRequestValidator RequestValidator = new();

    public async Task<BatchTranslationTicket> SubmitAsync(ShopHintBatchRequest request, CancellationToken cancellationToken = default)
    {
        var plan = await PlanAsync(request, cancellationToken);
        if (plan.Units.Count == 0)
        {
            return new BatchTranslationTicket(null, 0, plan.Rejected);
        }

        var batchId = await client.SubmitAsync(
            FridgeFork.Domain.Ai.AiFeatureKeys.BulkShopHints,
            plan.Units.Select(unit => new AiBatchRequestItem(unit.CustomId, unit.Request)).ToArray(),
            cancellationToken);
        return new BatchTranslationTicket(batchId, plan.Units.Count, plan.Rejected);
    }

    public async Task<BatchTranslationPoll<ShopHint>> PollAsync(
        string batchId,
        ShopHintBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        var plan = await PlanAsync(request, cancellationToken);

        var status = await client.GetStatusAsync(batchId, cancellationToken);
        if (status.State != AiBatchState.Completed)
        {
            return new BatchTranslationPoll<ShopHint>(status, null);
        }

        var results = await client.GetResultsAsync(batchId, cancellationToken);
        var byId = new Dictionary<string, AiBatchItemResult>(StringComparer.Ordinal);
        foreach (var item in results.Items)
        {
            byId.TryAdd(item.CustomId, item);
        }

        var hints = new List<ShopHint>();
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

            if (!AiJson.TryDeserialize<ShopHintOutputPayload>(response.Json, out var output, out var error))
            {
                failures.AddRange(FailAll(unit, AiFailureReason.Unparseable, error));
                continue;
            }

            var validated = ShopHintValidator.Validate(unit.Items, output, unit.Target);
            hints.AddRange(validated.Items);
            failures.AddRange(validated.Failures);
        }

        return new BatchTranslationPoll<ShopHint>(status, new AiBatchResult<ShopHint>(hints, failures, results.Usage));
    }

    public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        return client.DeleteAsync(batchId, cancellationToken);
    }

    private async Task<Plan> PlanAsync(ShopHintBatchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequestValidator.ValidateAndThrowAsync(request, cancellationToken);

        var rejected = new List<AiItemFailure>();
        var accepted = new List<ShopHintProductInput>();
        foreach (var product in request.Products)
        {
            var normalized = Normalize(product);
            var error = CheckInput(normalized);
            if (error is null)
            {
                accepted.Add(normalized);
            }
            else
            {
                rejected.AddRange(request.Targets.Select(target => new AiItemFailure(product.Key, target, AiFailureReason.InputRejected, error)));
            }
        }

        var units = new List<HintUnit>();
        var chunks = accepted.Chunk(ShopHintLimits.ProductChunkSize).ToArray();
        foreach (var target in request.Targets)
        {
            var systemInstruction = ShopHintPrompts.SystemInstruction(target, glossary);
            for (var index = 0; index < chunks.Length; index++)
            {
                var chunk = chunks[index];
                units.Add(new HintUnit(
                    $"h:{target.ToIsoCode()}:{index}:{Fingerprint(chunk.Select(product => product.Key))}",
                    target,
                    chunk,
                    new AiJsonRequest(
                        AiTask.DraftShopHints,
                        systemInstruction,
                        ShopHintPrompts.UserContent(target, chunk),
                        ShopHintSchemas.Hints(chunk.Length),
                        ShopHintLimits.MaxOutputTokens)));
            }
        }

        return new Plan(units, rejected);
    }

    private static ShopHintProductInput Normalize(ShopHintProductInput product) => product with
    {
        Bg = Normalize(product.Bg),
        En = Normalize(product.En),
        Fi = Normalize(product.Fi),
    };

    private static ShopHintNames? Normalize(ShopHintNames? names) => names is null
        ? null
        : new ShopHintNames(
            PlainTextRules.NormalizeLine(names.Name),
            names.Synonyms?
                .Select(PlainTextRules.NormalizeLine)
                .Where(synonym => synonym.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(ShopHintLimits.MaxSynonyms)
                .ToArray() ?? []);

    private static string? CheckInput(ShopHintProductInput product)
    {
        if (!ClassificationVocabulary.ProductCategory.All.Contains(product.Category, StringComparer.Ordinal))
        {
            return "category is not a known product category.";
        }

        var any = false;
        foreach (var (field, names) in new[] { ("bg", product.Bg), ("en", product.En), ("fi", product.Fi) })
        {
            if (names is null)
            {
                continue;
            }

            var error = PlainTextRules.Check(names.Name, field + " name", ShopHintLimits.MaxNameLength, allowEmpty: true, allowNewLines: false);
            if (error is not null)
            {
                return error;
            }

            foreach (var synonym in names.Synonyms)
            {
                error = PlainTextRules.Check(synonym, field + " synonym", ShopHintLimits.MaxNameLength, allowEmpty: false, allowNewLines: false);
                if (error is not null)
                {
                    return error;
                }
            }

            any |= names.Name.Length > 0;
        }

        return any ? null : "the product has no name in any language.";
    }

    private static IEnumerable<AiItemFailure> FailAll(HintUnit unit, AiFailureReason reason, string detail) =>
        unit.Items.Select(item => new AiItemFailure(item.Key, unit.Target, reason, detail));

    private static string Fingerprint(IEnumerable<string> keys)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', keys)));
        return Convert.ToHexStringLower(hash.AsSpan(0, 4));
    }

    private sealed record HintUnit(string CustomId, TranslationLanguage Target, IReadOnlyList<ShopHintProductInput> Items, AiJsonRequest Request);

    private sealed record Plan(IReadOnlyList<HintUnit> Units, IReadOnlyList<AiItemFailure> Rejected);
}

/// <summary>Structural rules for a shop-hint submission. Per-item content rules are applied by the drafter.</summary>
public sealed class ShopHintBatchRequestValidator : AbstractValidator<ShopHintBatchRequest>
{
    public ShopHintBatchRequestValidator()
    {
        RuleFor(request => request.Targets).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(targets => targets.Count is >= 1 and <= 3 && targets.All(target => target.IsSupported()) && targets.Distinct().Count() == targets.Count)
            .WithMessage("Targets must hold 1 to 3 distinct supported languages.");

        RuleFor(request => request.Products).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(products => products.Count is >= 1 and <= ShopHintLimits.MaxProductsPerBatch)
            .WithMessage($"A shop-hint batch holds 1 to {ShopHintLimits.MaxProductsPerBatch} products.")
            .Must(products => products.All(product => product is not null))
            .WithMessage("A product is null.")
            .Must(products => AiInputRules.AreValidUniqueKeys(products.Select(product => product.Key)))
            .WithMessage("Every product key must be unique and 1-64 characters of A-Z a-z 0-9 _ . : -");
    }
}

using FluentValidation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Application.Translation.Validation;

namespace FridgeFork.Application.Translation.Nutrition;

/// <summary>
/// <see cref="IYieldGroupClassifier"/> over <see cref="IStructuredAiClient"/> (sync) and <see cref="IAiBatchClient"/> (batch). The model for
/// each path comes from its route (<c>classify-yield-groups</c>, and <c>bulk-shop-hints</c> for batches); the one retry on the fallback model
/// is the client's. Stateless: a batch plan is rebuilt from the request on every call. Batch request ids are <c>y:{chunk}:{fingerprint}</c>.
/// </summary>
public sealed class YieldGroupClassifier(IStructuredAiClient client, IAiBatchClient batchClient) : IYieldGroupClassifier
{
    private static readonly YieldGroupBatchRequestValidator RequestValidator = new();

    public async Task<AiBatchResult<YieldGroupLabel>> ClassifyAsync(
        IReadOnlyList<YieldGroupInput> products,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(products);
        await RequestValidator.ValidateAndThrowAsync(new YieldGroupBatchRequest(products), cancellationToken);

        var (accepted, rejected) = Screen(products);
        var labels = new List<YieldGroupLabel>();
        var failures = new List<AiItemFailure>(rejected);
        var usage = AiUsage.Zero;
        var systemInstruction = YieldGroupPrompts.SystemInstruction();
        foreach (var chunk in accepted.Chunk(YieldGroupLimits.ChunkSize))
        {
            var result = await AiBatchRunner.RunAsync<YieldGroupInput, YieldGroupOutputPayload, YieldGroupLabel>(
                client,
                chunk,
                product => product.Key,
                language: null,
                part => BuildRequest(systemInstruction, part),
                YieldGroupValidator.Validate,
                cancellationToken);
            labels.AddRange(result.Items);
            failures.AddRange(result.Failures);
            usage += result.Usage;
        }

        return new AiBatchResult<YieldGroupLabel>(labels, failures, usage);
    }

    public async Task<BatchTranslationTicket> SubmitAsync(YieldGroupBatchRequest request, CancellationToken cancellationToken = default)
    {
        var plan = await PlanAsync(request, cancellationToken);
        return await ChunkedBatch.SubmitAsync(batchClient, AiFeatureCatalog.BatchFeatureForTask(AiTask.ClassifyYieldGroups), plan, cancellationToken);
    }

    public async Task<BatchTranslationPoll<YieldGroupLabel>> PollAsync(
        string batchId,
        YieldGroupBatchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        var plan = await PlanAsync(request, cancellationToken);
        return await ChunkedBatch.PollAsync<YieldGroupInput, YieldGroupOutputPayload, YieldGroupLabel>(
            batchClient,
            batchId,
            plan,
            product => product.Key,
            YieldGroupValidator.Validate,
            cancellationToken);
    }

    public Task DeleteBatchAsync(string batchId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        return batchClient.DeleteAsync(batchId, cancellationToken);
    }

    private static AiJsonRequest BuildRequest(string systemInstruction, IReadOnlyList<YieldGroupInput> part) =>
        new(
            AiTask.ClassifyYieldGroups,
            systemInstruction,
            YieldGroupPrompts.UserContent(part),
            YieldGroupSchemas.Labels(part.Count),
            YieldGroupLimits.MaxOutputTokens);

    private async Task<ChunkedBatchPlan<YieldGroupInput>> PlanAsync(YieldGroupBatchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await RequestValidator.ValidateAndThrowAsync(request, cancellationToken);

        var (accepted, rejected) = Screen(request.Products);
        var systemInstruction = YieldGroupPrompts.SystemInstruction();
        return ChunkedBatch.Plan("y", accepted, rejected, YieldGroupLimits.ChunkSize, product => product.Key, part => BuildRequest(systemInstruction, part));
    }

    /// <summary>Normalizes and cuts text, and splits off the products whose text still breaks an input rule (never sent).</summary>
    private static (List<YieldGroupInput> Accepted, List<AiItemFailure> Rejected) Screen(IReadOnlyList<YieldGroupInput> products)
    {
        var accepted = new List<YieldGroupInput>();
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

    private static YieldGroupInput Normalize(YieldGroupInput product) =>
        product with
        {
            BgName = Cut(product.BgName, YieldGroupLimits.MaxNameLength),
            EnName = Cut(product.EnName, YieldGroupLimits.MaxNameLength),
            Category = Cut(product.Category, YieldGroupLimits.MaxLabelLength),
            FoodName = Cut(product.FoodName, YieldGroupLimits.MaxNameLength),
            FoodGroup = Cut(product.FoodGroup, YieldGroupLimits.MaxLabelLength),
        };

    private static string Cut(string? value, int maxLength)
    {
        var line = PlainTextRules.NormalizeLine(value);
        return line.Length <= maxLength ? line : line[..maxLength].TrimEnd();
    }

    private static string? Check(YieldGroupInput product) =>
        PlainTextRules.Check(product.BgName, "bgName", YieldGroupLimits.MaxNameLength, allowEmpty: false, allowNewLines: false)
        ?? PlainTextRules.Check(product.EnName, "enName", YieldGroupLimits.MaxNameLength, allowEmpty: true, allowNewLines: false)
        ?? PlainTextRules.Check(product.Category, "category", YieldGroupLimits.MaxLabelLength, allowEmpty: true, allowNewLines: false)
        ?? PlainTextRules.Check(product.FoodName, "foodName", YieldGroupLimits.MaxNameLength, allowEmpty: true, allowNewLines: false)
        ?? PlainTextRules.Check(product.FoodGroup, "foodGroup", YieldGroupLimits.MaxLabelLength, allowEmpty: true, allowNewLines: false);
}

/// <summary>Structural rules for a submission: 1 to 5,000 non-null products with unique, valid keys. Content rules are applied per item by the classifier.</summary>
public sealed class YieldGroupBatchRequestValidator : AbstractValidator<YieldGroupBatchRequest>
{
    public YieldGroupBatchRequestValidator()
    {
        RuleFor(request => request.Products).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(products => products.Count is >= 1 and <= YieldGroupLimits.MaxProductsPerBatch)
            .WithMessage($"A yield-group batch holds 1 to {YieldGroupLimits.MaxProductsPerBatch} products.")
            .Must(products => products.All(product => product is not null))
            .WithMessage("A product is null.")
            .Must(products => AiInputRules.AreValidUniqueKeys(products.Select(product => product.Key)))
            .WithMessage("Every product key must be unique and 1-64 characters of A-Z a-z 0-9 _ . : -");
    }
}

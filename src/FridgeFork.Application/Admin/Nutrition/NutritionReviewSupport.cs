using System.Text.Json;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Admin.Retailers;
using FridgeFork.Application.Common;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Admin.Nutrition;

/// <summary>
/// The nutrition review cannot run because a port it needs is not registered yet (domain-data's
/// <see cref="INutritionReviewStore"/> or <see cref="IFoodNutritionSearch"/>). Maps to <b>503</b> with
/// <c>code = nutrition-review-unavailable</c>.
/// </summary>
public sealed class NutritionReviewUnavailableException : Exception
{
    public const string ProblemCode = "nutrition-review-unavailable";

    public NutritionReviewUnavailableException()
        : base("The nutrition review is not available yet.")
    {
    }

    public NutritionReviewUnavailableException(string message)
        : base(message)
    {
    }

    public NutritionReviewUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The profile's RowVersion on the wire: standard base64 (8 bytes for SQL Server <c>rowversion</c>).</summary>
public static class NutritionRowVersion
{
    private const int MaxBytes = 16;

    public static string Encode(byte[] rowVersion)
    {
        ArgumentNullException.ThrowIfNull(rowVersion);
        return Convert.ToBase64String(rowVersion);
    }

    public static bool TryDecode(string? value, out byte[] rowVersion)
    {
        rowVersion = [];
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64)
        {
            return false;
        }

        Span<byte> buffer = stackalloc byte[48];
        if (!Convert.TryFromBase64String(value.Trim(), buffer, out var written) || written == 0 || written > MaxBytes)
        {
            return false;
        }

        rowVersion = buffer[..written].ToArray();
        return true;
    }

    /// <summary>Null stays null ("no profile yet"); anything else must decode (the validator ran at the endpoint).</summary>
    internal static byte[]? DecodeOrNull(string? value)
    {
        if (value is null)
        {
            return null;
        }

        return TryDecode(value, out var bytes)
            ? bytes
            : throw new ArgumentException("Invalid rowVersion.", nameof(value));
    }
}

/// <summary>Problem codes (the <c>code</c> extension of 409 answers) of the nutrition review.</summary>
public static class NutritionReviewProblemCodes
{
    /// <summary>Confirm: the product has no suggestion to confirm (no profile, or unmatched).</summary>
    public const string NothingToConfirm = "nutrition-nothing-to-confirm";

    /// <summary>Confirm / change food: the food is retired, energy-flagged or has no energy.</summary>
    public const string FoodUnusable = "nutrition-food-unusable";

    /// <summary>Yield group: the product has no nutrition profile yet (it is unmatched, so its lines never count).</summary>
    public const string NoProfile = "nutrition-no-profile";
}

/// <summary>Shared mappings and rules of the nutrition review handlers.</summary>
internal static class NutritionReviewSupport
{
    /// <summary>The candidates shown in the detail (plan section 7.2: top 8).</summary>
    public const int MaxCandidates = 8;

    /// <summary>The example recipes shown in the detail.</summary>
    public const int MaxExampleRecipes = 10;

    /// <summary>The recipes a preview calculates (plan: 3–5).</summary>
    public const int MaxPreviewRecipes = 5;

    public static INutritionReviewStore Require(INutritionReviewStore? store) =>
        store ?? throw new NutritionReviewUnavailableException("No INutritionReviewStore is registered.");

    public static IFoodNutritionSearch Require(IFoodNutritionSearch? foods) =>
        foods ?? throw new NutritionReviewUnavailableException("No IFoodNutritionSearch is registered.");

    /// <summary>Usable by the calculator: not retired, not energy-flagged, with an energy value.</summary>
    public static bool IsUsable(FoodSummaryRecord food) =>
        !food.IsRetired && !food.IsEnergyFlagged && food.Per100G.EnergyKcal is not null;

    /// <summary>
    /// The version the reviewer saw must be the stored one: no profile ⇔ null. A mismatch is 412 before anything is
    /// computed (the store checks again atomically).
    /// </summary>
    public static void CheckVersion(NutritionProfileRecord? profile, byte[]? expected)
    {
        var matches = profile is null
            ? expected is null
            : expected is not null && profile.RowVersion.AsSpan().SequenceEqual(expected);
        if (!matches)
        {
            throw new ConcurrencyConflictException("The product's nutrition was changed by someone else.");
        }
    }

    public static NutritionAiConfidence? Confidence(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "high" => NutritionAiConfidence.High,
        "low" => NutritionAiConfidence.Low,
        _ => null,
    };

    public static NutritionProfileDto Profile(NutritionProfileRecord? profile) => profile is null
        ? new NutritionProfileDto(NutritionMatchStatus.Unmatched, null, null, null, null, false, null, null, null, false, null, null, null, null, null)
        : new NutritionProfileDto(
            profile.MatchStatus,
            profile.MatchMethod,
            profile.MatchScore,
            Confidence(profile.AiConfidence),
            string.IsNullOrWhiteSpace(profile.AiReason) ? null : profile.AiReason,
            profile.IsNegligible,
            profile.DensityGPerMl,
            profile.DensitySource,
            profile.DefaultAmountGrams,
            profile.ReviewedAt is not null,
            Utc.From(profile.ReviewedAt),
            Utc.From(profile.UpdatedAt),
            profile.YieldGroup,
            profile.YieldGroupSource,
            profile.YieldGroupConfidence);

    public static bool IsDone(NutritionProfileRecord? profile) =>
        profile is not null && NutritionReviewRules.IsDone(profile.MatchStatus, profile.ReviewedAt, profile.IsNegligible);

    public static NutritionReviewRowDto Row(NutritionReviewListItem item) => new(
        item.ProductId,
        item.ExternalId,
        Names(item.NameBg, item.NameEn, item.NameFi),
        item.UsageCount,
        item.Profile is not null,
        item.Profile is null ? null : NutritionRowVersion.Encode(item.Profile.RowVersion),
        Profile(item.Profile),
        item.Food is null ? null : NutritionFoodSummaryDto.From(item.Food),
        new UnitWeightCountsDto(item.UnitWeightsSuggested, item.UnitWeightsConfirmed),
        item.NeedsUnitWeight,
        IsDone(item.Profile));

    public static NutritionReviewRowDto Row(NutritionReviewProduct product, IReadOnlyList<NutritionUnitUsageRecord> units) => new(
        product.ProductId,
        product.ExternalId,
        Names(product.NameBg, product.NameEn, product.NameFi),
        product.UsageCount,
        product.Profile is not null,
        product.Profile is null ? null : NutritionRowVersion.Encode(product.Profile.RowVersion),
        Profile(product.Profile),
        product.Food is null ? null : NutritionFoodSummaryDto.From(product.Food.Summary),
        new UnitWeightCountsDto(
            product.UnitWeights.Count(w => w.Status == UnitWeightStatus.Suggested),
            product.UnitWeights.Count(w => w.Status == UnitWeightStatus.Confirmed)),
        NeedsUnitWeight(units, product.UnitWeights),
        IsDone(product.Profile));

    /// <summary>A required line uses a countable unit that has no unit-weight row (the store's queue predicate).</summary>
    public static bool NeedsUnitWeight(IReadOnlyList<NutritionUnitUsageRecord> units, IReadOnlyList<UnitWeightRecord> weights) =>
        units.Any(u => !u.IsOptional
            && u.LineCount > 0
            && UnitToGrams.FamilyOf(u.Unit) == UnitFamily.Countable
            && weights.All(w => w.Unit != u.Unit));

    /// <summary>How one unit of <paramref name="input"/> converts now (amount 1, or no amount).</summary>
    public static NutritionConversionDto Conversion(Unit unit, bool hasAmount, NutritionProductInput input)
    {
        var conversion = UnitToGrams.Convert(new Quantity(hasAmount ? 1m : null, null, unit), input);
        return new NutritionConversionDto(
            conversion.Succeeded || input.IsNegligible,
            conversion.Grams is { } grams ? Math.Round(grams, 3, MidpointRounding.AwayFromZero) : null,
            conversion.Path,
            conversion.Quality,
            conversion.Failure,
            !conversion.Succeeded && input.IsNegligible);
    }

    public static ProductNamesDto Names(string? bg, string? en, string? fi) =>
        new(NameOrNull(bg), NameOrNull(en), NameOrNull(fi));

    private static string? NameOrNull(string? name) => string.IsNullOrWhiteSpace(name) ? null : name;
}

/// <summary>What one review action changes: the complete new profile and, when they change, the complete new unit weights.</summary>
/// <param name="Kind">The action (<c>confirm</c>, <c>change-food</c>, <c>no-match</c>, <c>negligible</c>, <c>density</c>, <c>default-amount</c>, <c>unit-weight</c>, <c>unit-weight-delete</c>, <c>reset</c>).</param>
/// <param name="Profile">The new profile columns.</param>
/// <param name="UnitWeights">The new full set of unit weights, or null when unchanged.</param>
/// <param name="Details">Action-specific audit details (merged into the audit payload).</param>
internal sealed record NutritionChange(
    string Kind,
    NutritionProfileState Profile,
    IReadOnlyList<UnitWeightState>? UnitWeights,
    IReadOnlyDictionary<string, object?>? Details = null);

/// <summary>What happened to one product of a bulk confirmation: confirmed, skipped with a reason, or not found.</summary>
/// <param name="Confirmed">The confirmed product with its new version, or null.</param>
/// <param name="Skipped">Why it was skipped, or null.</param>
/// <param name="NotFound">The product does not exist (any more).</param>
internal sealed record NutritionBulkOutcome(NutritionBulkConfirmedDto? Confirmed, NutritionBulkSkipReason? Skipped, bool NotFound)
{
    public static NutritionBulkOutcome Missing { get; } = new(null, null, true);

    public static NutritionBulkOutcome Skip(NutritionBulkSkipReason reason) => new(null, reason, false);
}

/// <summary>
/// Writes one product's review action: loads the product, checks the version (412), computes the change, stores it with
/// its <c>nutrition.product-reviewed</c> audit row in one commit, marks the recipes that use the product stale (best
/// effort) and returns the product afterwards. Shared by every single-product action and the bulk confirmation.
/// </summary>
public sealed partial class NutritionReviewWriter(
    IRecipeNutritionStore recipeNutrition,
    TimeProvider timeProvider,
    ILogger<NutritionReviewWriter> logger,
    INutritionReviewStore? store = null,
    NutritionRecalcSignal? signal = null)
{
    private const int MaxAuditLength = 4_000;

    internal INutritionReviewStore Store => NutritionReviewSupport.Require(store);

    internal DateTime NowUtc() => timeProvider.GetUtcNow().UtcDateTime;

    /// <summary>One action on one product; returns the product afterwards.</summary>
    internal async Task<NutritionProductStateResponse> ApplyAsync(
        ActorContext actor,
        Guid productId,
        string? rowVersion,
        Func<NutritionReviewProduct, DateTime, NutritionChange> compute,
        CancellationToken cancellationToken)
    {
        var reviews = Store;
        var expected = NutritionRowVersion.DecodeOrNull(rowVersion);
        var product = await reviews.GetAsync(productId, cancellationToken)
            ?? throw new EntityNotFoundException("Product", productId.ToString());
        NutritionReviewSupport.CheckVersion(product.Profile, expected);

        var now = NowUtc();
        var change = compute(product, now);
        var result = await SaveAsync(reviews, actor, product, expected, change, now, bulk: false, cancellationToken);
        if (result.Outcome == NutritionReviewSaveOutcome.NotFound)
        {
            throw new EntityNotFoundException("Product", productId.ToString());
        }

        var stale = await MarkStaleAsync([productId]);
        var after = await reviews.GetAsync(productId, cancellationToken)
            ?? throw new EntityNotFoundException("Product", productId.ToString());
        var usage = await reviews.GetUsageAsync(productId, Language.Bg, 0, cancellationToken);
        return new NutritionProductStateResponse(
            NutritionReviewSupport.Row(after, usage.Units),
            [.. after.UnitWeights.Select(NutritionUnitWeightDto.From)],
            stale);
    }

    /// <summary>Stores <paramref name="change"/> with its audit row (one commit). A stale version throws <see cref="ConcurrencyConflictException"/>.</summary>
    internal Task<NutritionReviewSaveResult> SaveAsync(
        INutritionReviewStore reviews,
        ActorContext actor,
        NutritionReviewProduct product,
        byte[]? expected,
        NutritionChange change,
        DateTime now,
        bool bulk,
        CancellationToken cancellationToken) =>
        reviews.SaveAsync(
            new NutritionReviewWrite(
                product.ProductId,
                expected,
                change.Profile,
                change.UnitWeights,
                now,
                BuildAuditEntry(actor, product, change, bulk)),
            cancellationToken);

    /// <summary>
    /// One product of a bulk confirmation (the selection and "confirm all"): reloads it, checks <paramref name="expected"/>
    /// (a mismatch is a <see cref="NutritionBulkSkipReason.Conflict"/> skip), applies the bulk rule
    /// (<see cref="NutritionReviewChanges.BulkSkipReason(NutritionReviewProduct)"/>) and stores the confirmation with its
    /// own audit row (<c>bulk: true</c> plus <paramref name="auditDetails"/>) in its own commit. Never throws for a
    /// skipped or missing product. Does not mark recipes stale (the caller does once, at the end).
    /// </summary>
    internal async Task<NutritionBulkOutcome> ConfirmForBulkAsync(
        INutritionReviewStore reviews,
        ActorContext actor,
        Guid productId,
        byte[]? expected,
        IReadOnlyDictionary<string, object?>? auditDetails,
        CancellationToken cancellationToken)
    {
        var product = await reviews.GetAsync(productId, cancellationToken);
        if (product is null)
        {
            return NutritionBulkOutcome.Missing;
        }

        try
        {
            NutritionReviewSupport.CheckVersion(product.Profile, expected);
        }
        catch (ConcurrencyConflictException)
        {
            return NutritionBulkOutcome.Skip(NutritionBulkSkipReason.Conflict);
        }

        if (NutritionReviewChanges.BulkSkipReason(product) is { } reason)
        {
            return NutritionBulkOutcome.Skip(reason);
        }

        var now = NowUtc();
        var change = NutritionReviewChanges.Confirm(product, actor.ActorId, now);
        if (auditDetails is { Count: > 0 })
        {
            var details = new Dictionary<string, object?>(change.Details ?? new Dictionary<string, object?>(), StringComparer.Ordinal);
            foreach (var (key, value) in auditDetails)
            {
                details[key] = value;
            }

            change = change with { Details = details };
        }

        NutritionReviewSaveResult result;
        try
        {
            result = await SaveAsync(reviews, actor, product, expected, change, now, bulk: true, cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return NutritionBulkOutcome.Skip(NutritionBulkSkipReason.Conflict);
        }

        return result.Outcome == NutritionReviewSaveOutcome.NotFound || result.RowVersion is null
            ? NutritionBulkOutcome.Missing
            : new NutritionBulkOutcome(
                new NutritionBulkConfirmedDto(productId, NutritionRowVersion.Encode(result.RowVersion), change.Profile.MatchStatus),
                null,
                false);
    }

    /// <summary>
    /// Sets or clears one product's yield group (Source Admin, Confidence High; null clears all three columns) with its
    /// <c>nutrition.yield-group-updated</c> audit row in one commit, then marks stale only the recipes using the product
    /// that have an effective dish type (best effort), and returns the product afterwards with its new <c>rowVersion</c>.
    /// 404 unknown product; 409 <c>nutrition-no-profile</c> without a profile row.
    /// </summary>
    internal async Task<NutritionProductStateResponse> SetYieldGroupAsync(
        ActorContext actor,
        Guid productId,
        YieldGroup? yieldGroup,
        CancellationToken cancellationToken)
    {
        var reviews = Store;
        var product = await reviews.GetAsync(productId, cancellationToken)
            ?? throw new EntityNotFoundException("Product", productId.ToString());
        if (product.Profile is not { } profile)
        {
            throw new StateConflictException(NutritionReviewProblemCodes.NoProfile, "The product has no nutrition profile yet.");
        }

        LabelSource? source = yieldGroup is null ? null : LabelSource.Admin;
        LabelConfidence? confidence = yieldGroup is null ? null : LabelConfidence.High;
        var details = JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["yieldGroup"] = yieldGroup?.ToString(),
            ["source"] = source?.ToString(),
            ["confidence"] = confidence?.ToString(),
            ["yieldGroupBefore"] = profile.YieldGroup?.ToString(),
            ["sourceBefore"] = profile.YieldGroupSource?.ToString(),
            ["confidenceBefore"] = profile.YieldGroupConfidence?.ToString(),
        });
        var now = NowUtc();
        var audit = new AuditEntry(actor.ActorId, AuditActions.NutritionYieldGroupUpdated, "Product", productId.ToString(), actor.Ip, details);
        var outcome = await reviews.SetYieldGroupAsync(
            new NutritionYieldGroupChange(productId, yieldGroup, source, confidence, now, audit),
            cancellationToken);
        switch (outcome)
        {
            case NutritionYieldGroupOutcome.NotFound:
                throw new EntityNotFoundException("Product", productId.ToString());
            case NutritionYieldGroupOutcome.NoProfile:
                throw new StateConflictException(NutritionReviewProblemCodes.NoProfile, "The product has no nutrition profile yet.");
        }

        int? stale = 0;
        if (outcome == NutritionYieldGroupOutcome.Changed)
        {
            stale = await MarkStaleAsync(
                [productId],
                recipeNutrition.MarkStaleByProductsWithDishTypeAsync);
        }

        var after = await reviews.GetAsync(productId, cancellationToken)
            ?? throw new EntityNotFoundException("Product", productId.ToString());
        var usage = await reviews.GetUsageAsync(productId, Language.Bg, 0, cancellationToken);
        return new NutritionProductStateResponse(
            NutritionReviewSupport.Row(after, usage.Units),
            [.. after.UnitWeights.Select(NutritionUnitWeightDto.From)],
            stale);
    }

    /// <summary>
    /// Marks the stored nutrition of every recipe using the products stale and wakes the background recalculation. Best
    /// effort: null when it failed.
    /// </summary>
    internal Task<int?> MarkStaleAsync(IReadOnlyCollection<Guid> productIds) =>
        MarkStaleAsync(productIds, recipeNutrition.MarkStaleByProductsAsync);

    /// <summary>
    /// Runs <paramref name="mark"/> for the products, then signals the recalculation. Best effort: null when it failed. The
    /// review is already committed and nothing would mark the recipes later, so a client that hangs up does not stop it.
    /// </summary>
    private async Task<int?> MarkStaleAsync(
        IReadOnlyCollection<Guid> productIds,
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<int>> mark)
    {
        if (productIds.Count == 0)
        {
            return 0;
        }

        try
        {
            var marked = await mark(productIds, CancellationToken.None);
            signal?.Set();
            return marked;
        }
#pragma warning disable CA1031 // The review already committed; a failed stale mark must not fail the response.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogStaleFailed(logger, ex, productIds.Count);
            return null;
        }
    }

    /// <summary>
    /// The <c>nutrition.product-reviewed</c> audit row: target Product/id, the actor and ip, and details
    /// <c>{ change, before: {status, method, foodId, negligible, density, densitySource, defaultAmountGrams, reviewed}, after: {...}[, bulk: true], ...}</c>.
    /// </summary>
    internal static AuditEntry BuildAuditEntry(ActorContext actor, NutritionReviewProduct product, NutritionChange change, bool bulk)
    {
        var before = NutritionProfileState.From(product.Profile);
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["change"] = change.Kind,
            ["before"] = Snapshot(before, product.Profile is not null),
            ["after"] = Snapshot(change.Profile, exists: true),
        };
        if (bulk)
        {
            payload["bulk"] = true;
        }

        foreach (var (key, value) in change.Details ?? new Dictionary<string, object?>())
        {
            payload[key] = value;
        }

        var json = JsonSerializer.Serialize(payload);
        if (json.Length > MaxAuditLength)
        {
            // Never expected (the payload is a few hundred characters); keep the essentials rather than fail the review.
            json = JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["change"] = change.Kind,
                ["after"] = Snapshot(change.Profile, exists: true),
                ["truncated"] = true,
            });
        }

        return new AuditEntry(
            actor.ActorId,
            AuditActions.NutritionProductReviewed,
            "Product",
            product.ProductId.ToString(),
            actor.Ip,
            json);
    }

    private static Dictionary<string, object?> Snapshot(NutritionProfileState state, bool exists) => new(StringComparer.Ordinal)
    {
        ["exists"] = exists,
        ["status"] = state.MatchStatus.ToString(),
        ["method"] = state.MatchMethod?.ToString(),
        ["foodId"] = state.FoodNutritionId,
        ["negligible"] = state.IsNegligible,
        ["density"] = state.DensityGPerMl,
        ["densitySource"] = state.DensitySource?.ToString(),
        ["defaultAmountGrams"] = state.DefaultAmountGrams,
        ["reviewed"] = state.ReviewedAt is not null,
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Marking recipe nutrition stale failed for {ProductCount} products after a nutrition review; the recalculation catches up on the next full run")]
    private static partial void LogStaleFailed(ILogger logger, Exception exception, int productCount);
}

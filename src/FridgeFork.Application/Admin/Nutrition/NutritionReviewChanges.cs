using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Admin.Nutrition;

/// <summary>
/// The rules of every review action, pure: the current product in, the complete new state out (nutrition plan sections 5.2,
/// 6 and 9). The importer never overwrites what these write: <c>match-nutrition</c> skips Confirmed, Admin-method and
/// reviewed profiles; <c>derive-unit-weights</c> skips Admin densities and Confirmed or Admin unit weights.
/// </summary>
internal static class NutritionReviewChanges
{
    /// <summary>
    /// Confirm the current match. A suggested (or already confirmed) food becomes Confirmed (method kept); the food must be
    /// usable (409 <c>nutrition-food-unusable</c>). A NoMatch (an AI "none" pick, or a reviewed one) becomes a reviewed
    /// NoMatch with method Admin. Unmatched or no profile: 409 <c>nutrition-nothing-to-confirm</c>. Stamps the reviewer.
    /// </summary>
    public static NutritionChange Confirm(NutritionReviewProduct product, Guid reviewer, DateTime now)
    {
        var profile = product.Profile;
        var state = NutritionProfileState.From(profile);
        switch (profile?.MatchStatus)
        {
            case NutritionMatchStatus.Suggested or NutritionMatchStatus.Confirmed when profile.FoodNutritionId is not null:
                if (product.Food is null || !NutritionReviewSupport.IsUsable(product.Food.Summary))
                {
                    throw FoodUnusable();
                }

                return new NutritionChange(
                    "confirm",
                    state with { MatchStatus = NutritionMatchStatus.Confirmed, ReviewedBy = reviewer, ReviewedAt = now },
                    null);
            case NutritionMatchStatus.NoMatch:
                return new NutritionChange(
                    "confirm",
                    state with { FoodNutritionId = null, MatchMethod = NutritionMatchMethod.Admin, ReviewedBy = reviewer, ReviewedAt = now },
                    null);
            default:
                throw new StateConflictException(NutritionReviewProblemCodes.NothingToConfirm, "There is no suggestion to confirm: choose a food or mark no match.");
        }
    }

    /// <summary>What the bulk confirmation does with this product: confirm it, or skip it with a reason.</summary>
    public static NutritionBulkSkipReason? BulkSkipReason(NutritionReviewProduct product) =>
        BulkSkipReason(product.Profile, product.Food?.Summary);

    /// <summary>The same decision from a queue row's profile and mapped food (the "confirm all" selection).</summary>
    public static NutritionBulkSkipReason? BulkSkipReason(NutritionProfileRecord? profile, FoodSummaryRecord? food)
    {
        return profile?.MatchStatus switch
        {
            NutritionMatchStatus.Suggested when profile.FoodNutritionId is not null =>
                food is not null && NutritionReviewSupport.IsUsable(food) ? null : NutritionBulkSkipReason.FoodUnusable,
            NutritionMatchStatus.NoMatch when profile.ReviewedAt is null => null,
            NutritionMatchStatus.Confirmed or NutritionMatchStatus.NoMatch => NutritionBulkSkipReason.AlreadyReviewed,
            _ => NutritionBulkSkipReason.NotSuggested,
        };
    }

    /// <summary>
    /// Map to another food: Confirmed, method Admin, no score, no AI note, reviewer stamped. When the food actually changes,
    /// what was derived from the old food goes: a <c>Portion</c> density is removed (volume lines then use the new food's
    /// own volume portions) and Suggested <c>Portion</c> unit weights are deleted (Confirmed or Admin ones stay).
    /// </summary>
    public static NutritionChange ChangeFood(NutritionReviewProduct product, FoodDetailRecord food, Guid reviewer, DateTime now)
    {
        if (!NutritionReviewSupport.IsUsable(food.Summary))
        {
            throw FoodUnusable();
        }

        var state = NutritionProfileState.From(product.Profile) with
        {
            FoodNutritionId = food.Summary.FoodId,
            MatchStatus = NutritionMatchStatus.Confirmed,
            MatchMethod = NutritionMatchMethod.Admin,
            MatchScore = null,
            AiConfidence = null,
            AiReason = null,
            ReviewedBy = reviewer,
            ReviewedAt = now,
        };

        var foodChanged = product.Profile?.FoodNutritionId != food.Summary.FoodId;
        IReadOnlyList<UnitWeightState>? weights = null;
        var removed = new List<string>();
        var densityRemoved = false;
        if (foodChanged)
        {
            if (state.DensitySource == DensitySource.Portion)
            {
                state = state with { DensityGPerMl = null, DensitySource = null };
                densityRemoved = true;
            }

            var derived = product.UnitWeights.Where(IsDerivedSuggestion).ToList();
            if (derived.Count > 0)
            {
                weights = [.. product.UnitWeights.Where(w => !IsDerivedSuggestion(w)).Select(UnitWeightState.From)];
                removed.AddRange(derived.Select(w => w.Unit.ToString()));
            }
        }

        return new NutritionChange(
            "change-food",
            state,
            weights,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["foodSource"] = food.Summary.SourceCode,
                ["sourceFoodId"] = food.Summary.SourceFoodId,
                ["densityRemoved"] = densityRemoved,
                ["unitWeightsRemoved"] = removed,
            });
    }

    /// <summary>No matching food: NoMatch, method Admin, no food or score (the AI note stays), reviewer stamped.</summary>
    public static NutritionChange NoMatch(NutritionReviewProduct product, Guid reviewer, DateTime now) => new(
        "no-match",
        NutritionProfileState.From(product.Profile) with
        {
            FoodNutritionId = null,
            MatchStatus = NutritionMatchStatus.NoMatch,
            MatchMethod = NutritionMatchMethod.Admin,
            MatchScore = null,
            ReviewedBy = reviewer,
            ReviewedAt = now,
        },
        null);

    /// <summary>Negligible on or off. The match and its review stamp are untouched.</summary>
    public static NutritionChange Negligible(NutritionReviewProduct product, bool isNegligible) => new(
        "negligible",
        NutritionProfileState.From(product.Profile) with { IsNegligible = isNegligible },
        null);

    /// <summary>Set (or confirm) the density with source Admin; null removes it.</summary>
    public static NutritionChange Density(NutritionReviewProduct product, decimal? densityGPerMl) => new(
        "density",
        NutritionProfileState.From(product.Profile) with
        {
            DensityGPerMl = densityGPerMl,
            DensitySource = densityGPerMl is null ? null : DensitySource.Admin,
        },
        null);

    /// <summary>
    /// Set (or confirm) the default amount per recipe line without an amount; null removes it. The match and its review
    /// stamp are untouched; a product without a profile gets one (Unmatched).
    /// </summary>
    public static NutritionChange DefaultAmount(NutritionReviewProduct product, decimal? defaultAmountGrams) => new(
        "default-amount",
        NutritionProfileState.From(product.Profile) with { DefaultAmountGrams = defaultAmountGrams },
        null);

    /// <summary>
    /// Add or edit a unit weight (Admin, Confirmed, no portion), or, with <paramref name="gramsPerUnit"/> null, confirm the
    /// stored one as it is (404 when the unit has none). The profile is rewritten unchanged (its version moves).
    /// </summary>
    public static NutritionChange SaveUnitWeight(NutritionReviewProduct product, Unit unit, decimal? gramsPerUnit)
    {
        var existing = product.UnitWeights.FirstOrDefault(w => w.Unit == unit);
        UnitWeightState updated;
        if (gramsPerUnit is { } grams)
        {
            updated = new UnitWeightState(unit, grams, UnitWeightSource.Admin, UnitWeightStatus.Confirmed, null);
        }
        else
        {
            var current = existing ?? throw new EntityNotFoundException("ProductUnitWeight", $"{product.ProductId}/{unit}");
            updated = UnitWeightState.From(current) with { Status = UnitWeightStatus.Confirmed };
        }

        return new NutritionChange(
            "unit-weight",
            NutritionProfileState.From(product.Profile),
            [.. product.UnitWeights.Where(w => w.Unit != unit).Select(UnitWeightState.From), updated],
            UnitWeightDetails(unit, existing, updated));
    }

    /// <summary>Delete a unit weight (404 when the unit has none). The profile is rewritten unchanged (its version moves).</summary>
    public static NutritionChange DeleteUnitWeight(NutritionReviewProduct product, Unit unit)
    {
        var existing = product.UnitWeights.FirstOrDefault(w => w.Unit == unit)
            ?? throw new EntityNotFoundException("ProductUnitWeight", $"{product.ProductId}/{unit}");
        return new NutritionChange(
            "unit-weight-delete",
            NutritionProfileState.From(product.Profile),
            [.. product.UnitWeights.Where(w => w.Unit != unit).Select(UnitWeightState.From)],
            UnitWeightDetails(unit, existing, null));
    }

    /// <summary>
    /// Back to Unmatched: no food, method, score or AI note, and no review stamp, so <c>match-nutrition</c> may suggest
    /// again. Negligible, density, default amount and unit weights are kept.
    /// </summary>
    public static NutritionChange Reset(NutritionReviewProduct product) => new(
        "reset",
        NutritionProfileState.From(product.Profile) with
        {
            FoodNutritionId = null,
            MatchStatus = NutritionMatchStatus.Unmatched,
            MatchMethod = null,
            MatchScore = null,
            AiConfidence = null,
            AiReason = null,
            ReviewedBy = null,
            ReviewedAt = null,
        },
        null);

    private static bool IsDerivedSuggestion(UnitWeightRecord w) =>
        w.Source == UnitWeightSource.Portion && w.Status == UnitWeightStatus.Suggested;

    private static Dictionary<string, object?> UnitWeightDetails(Unit unit, UnitWeightRecord? before, UnitWeightState? after) =>
        new(StringComparer.Ordinal)
        {
            ["unit"] = unit.ToString(),
            ["gramsBefore"] = before?.GramsPerUnit,
            ["sourceBefore"] = before?.Source.ToString(),
            ["statusBefore"] = before?.Status.ToString(),
            ["gramsAfter"] = after?.GramsPerUnit,
            ["sourceAfter"] = after?.Source.ToString(),
            ["statusAfter"] = after?.Status.ToString(),
        };

    private static StateConflictException FoodUnusable() =>
        new(NutritionReviewProblemCodes.FoodUnusable, "The food is retired, energy-flagged or has no energy value: choose another food.");
}

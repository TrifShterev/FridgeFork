using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Suggestions.Local;

/// <summary>
/// The per-serving nutrition a recipe card needs, held by <see cref="IndexedRecipe.Nutrition"/> (nutrition plan section
/// 7.1). Immutable; the index swaps the whole object when a recalculation or an Admin hide changes it. Kept small on
/// purpose (about 40 bytes, and only for recipes with a status above Unavailable): <c>float</c> values, unrounded; cards
/// round with <see cref="NutritionRounding"/>.
/// </summary>
public sealed class RecipeCardNutrition
{
    private RecipeCardNutrition(
        NutritionStatus status, float? energyKcal, float? proteinG, float? carbohydrateG, float? fatG, bool needsReview, bool hiddenByAdmin)
    {
        Status = status;
        EnergyKcal = energyKcal;
        ProteinG = proteinG;
        CarbohydrateG = carbohydrateG;
        FatG = fatG;
        NeedsReview = needsReview;
        HiddenByAdmin = hiddenByAdmin;
    }

    /// <summary>High, Medium or Low (Unavailable is never held).</summary>
    public NutritionStatus Status { get; }

    /// <summary>Energy per serving, kcal (unrounded), or null.</summary>
    public float? EnergyKcal { get; }

    /// <summary>Protein per serving, g (unrounded), or null.</summary>
    public float? ProteinG { get; }

    /// <summary>Available carbohydrate per serving, g (unrounded), or null.</summary>
    public float? CarbohydrateG { get; }

    /// <summary>Fat per serving, g (unrounded), or null.</summary>
    public float? FatG { get; }

    /// <summary>A plausibility rule fired: the values wait for an Admin and are never shown to the public.</summary>
    public bool NeedsReview { get; }

    /// <summary>An Admin hid the values.</summary>
    public bool HiddenByAdmin { get; }

    /// <summary>Hidden from the public (<see cref="NeedsReview"/> or <see cref="HiddenByAdmin"/>).</summary>
    public bool IsHidden => NeedsReview || HiddenByAdmin;

    /// <summary>
    /// True when a card may show the energy badge (plan section 5.4 and D5): High or Medium, not hidden, with an energy value.
    /// Low is shown on the recipe page only.
    /// </summary>
    public bool IsShownOnCards => !IsHidden && Status is NutritionStatus.High or NutritionStatus.Medium && EnergyKcal is not null;

    /// <summary>The card energy for display (<see cref="NutritionRounding.Energy"/>), or null when not shown on cards.</summary>
    public int? CardEnergyKcal =>
        IsShownOnCards && NutritionRounding.Energy((decimal)EnergyKcal!.Value) is { } rounded ? (int)rounded : null;

    /// <summary>The card values of a catalogue row; null when there is nothing to hold (no row, Unavailable, no servings).</summary>
    public static RecipeCardNutrition? From(CatalogueNutritionRow? row)
    {
        if (row is null || row.Status == NutritionStatus.Unavailable || row.BaseServings <= 0)
        {
            return null;
        }

        return new RecipeCardNutrition(
            row.Status,
            PerServing(row.EnergyKcal, row.BaseServings),
            PerServing(row.ProteinG, row.BaseServings),
            PerServing(row.CarbohydrateG, row.BaseServings),
            PerServing(row.FatG, row.BaseServings),
            row.NeedsReview,
            row.HiddenByAdmin);
    }

    private static float? PerServing(decimal? total, int servings) =>
        total is { } value ? (float)(Math.Max(0m, value) / servings) : null;
}

/// <summary>
/// A stored recalculation result to apply to the index (<see cref="CatalogueIndex.ApplyNutrition"/>): the columns the
/// store wrote. The Admin hide is not part of it (the store never writes it on a recalculation), so the index keeps its own.
/// </summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="Status">The new status.</param>
/// <param name="Total">Whole-recipe values at <paramref name="BaseServings"/>, or null (Unavailable).</param>
/// <param name="BaseServings">The servings snapshot the totals are for.</param>
/// <param name="NeedsReview">A plausibility rule fired.</param>
public sealed record RecipeNutritionPatch(Guid RecipeId, NutritionStatus Status, NutrientValues? Total, int BaseServings, bool NeedsReview)
{
    /// <summary>The patch for a stored write.</summary>
    public static RecipeNutritionPatch From(Abstractions.Nutrition.RecipeNutritionWrite write)
    {
        ArgumentNullException.ThrowIfNull(write);
        return new RecipeNutritionPatch(write.RecipeId, write.Status, write.Total, write.BaseServings, write.NeedsReview);
    }

    /// <summary>
    /// The catalogue row for this patch, with <paramref name="hiddenByAdmin"/> kept from before; null for an Unavailable
    /// result that is not hidden (an Unavailable row that is hidden is kept, so the hide survives a later recalculation).
    /// </summary>
    internal CatalogueNutritionRow? ToRow(bool hiddenByAdmin) =>
        Status == NutritionStatus.Unavailable && !hiddenByAdmin
            ? null
            : new CatalogueNutritionRow(
                Status,
                Total?.EnergyKcal,
                Total?.ProteinG,
                Total?.CarbohydrateG,
                Total?.FatG,
                BaseServings,
                NeedsReview,
                hiddenByAdmin);
}

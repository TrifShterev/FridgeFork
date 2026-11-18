using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Abstractions.ShoppingList;
using FridgeFork.Application.Recipes;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.ShoppingList;

/// <summary>How much of a recipe product the caller's fridge covers (the quantity-aware "add missing" rule of the shopping list).</summary>
public enum FridgeCoverage
{
    /// <summary>Not in the fridge (or in it with amount 0): the whole need is to buy.</summary>
    Missing = 0,

    /// <summary>In the fridge, but less than needed: the difference is to buy (<c>toBuy</c> = need − fridge).</summary>
    Partial = 1,

    /// <summary>
    /// The fridge has enough: its amount covers the need, it has no amount ("some"), or the recipe gives no amount
    /// ("to taste") and the product is there. Nothing to buy.
    /// </summary>
    Covered = 2,

    /// <summary>
    /// In the fridge, but the amounts cannot be compared (different unit families, e.g. pieces and grams, or a need in
    /// several units): the whole need is to buy and the fridge is not subtracted.
    /// </summary>
    NotCompared = 3,
}

/// <summary>What "add missing" does with one product (internal: <see cref="FridgeCoverage"/> plus the list-only cases).</summary>
internal enum MissingOutcome
{
    Missing,
    Partial,
    Covered,
    NotCompared,

    /// <summary>On the list already with a source for every given recipe that names it: the add changes nothing.</summary>
    AlreadyOnList,

    /// <summary>On the list already with a fridge snapshot: the fridge was subtracted there once, the new lines go on in full.</summary>
    FridgeAlreadyCounted,
}

/// <summary>One product of the recipes, with the "add missing" decision.</summary>
/// <param name="ProductId">The product.</param>
/// <param name="Lines">Every line of the recipes that names it (unscaled, as stored on the list).</param>
/// <param name="Outcome">The decision.</param>
/// <param name="Need">The lines considered, scaled to their recipe's servings and summed per unit (empty: "to taste" only).</param>
/// <param name="Fridge">The fridge item's quantity, or null when the product is not in the fridge.</param>
/// <param name="Subtracted">The fridge amount subtracted (<see cref="MissingOutcome.Partial"/> only).</param>
internal sealed record MissingProduct(
    Guid ProductId,
    IReadOnlyList<ShoppingListSourceLine> Lines,
    MissingOutcome Outcome,
    IReadOnlyList<Quantity> Need,
    Quantity? Fridge,
    Quantity? Subtracted)
{
    /// <summary>What is left to buy: nothing when covered, need − fridge when partly covered, the whole need otherwise.</summary>
    public IReadOnlyList<Quantity> ToBuy => Outcome switch
    {
        MissingOutcome.Covered or MissingOutcome.AlreadyOnList => [],
        MissingOutcome.Partial => [ShoppingQuantities.Subtract(Need[0], Subtracted!)!],
        _ => Need,
    };
}

/// <summary>
/// The quantity-aware "add missing" rule of the shopping list (pure, no I/O). Per product of the recipes:
/// <list type="number">
/// <item><b>Need</b>: every line of the recipes that names the product, scaled to its recipe's servings with
/// <see cref="ServingsScaler"/> (exactly as the list shows it) and summed with <see cref="ShoppingQuantities.Combine"/>.
/// Several recipes in one request add up; the fridge is subtracted once from that combined need.</item>
/// <item><b>Have</b>: the fridge item's amount (its lower bound when a range); a snapshot, later fridge changes do not
/// alter the list.</item>
/// <item>Not in the fridge, or in it with amount 0: <see cref="FridgeCoverage.Missing"/>, all lines are added.</item>
/// <item>In the fridge without an amount ("some", unspecified): <see cref="FridgeCoverage.Covered"/>, nothing is added.</item>
/// <item>The need has no amount ("to taste", unspecified lines only) and the product is in the fridge:
/// <see cref="FridgeCoverage.Covered"/>.</item>
/// <item>Need and have comparable (one amount, same unit family: g/kg, ml/l, otherwise the same unit): the need's upper
/// bound ≤ have → <see cref="FridgeCoverage.Covered"/>; otherwise <see cref="FridgeCoverage.Partial"/>: all lines are
/// added and the fridge amount is stored on the item as its snapshot, so the list's total reads need − have (e.g. 3
/// bananas needed, 1 in the fridge → 2).</item>
/// <item>Not comparable (different families, e.g. pieces vs grams, or a need in several units):
/// <see cref="FridgeCoverage.NotCompared"/>: all lines are added in full, no snapshot.</item>
/// </list>
/// A product already on the list: lines of recipes it already has a source for are ignored (the store never refreshes
/// them); with none left the add changes nothing. When the item already has a fridge snapshot, the fridge was already
/// subtracted once, so the new lines go on in full (never subtracted twice). Otherwise the rule above runs on the new
/// lines, and a partial cover sets the snapshot on the existing item.
/// </summary>
internal static class FridgeShortfall
{
    /// <summary>The coverage of <paramref name="need"/> (summed per unit) by the fridge item <paramref name="fridge"/>.</summary>
    public static FridgeCoverage Decide(IReadOnlyList<Quantity> need, Quantity? fridge)
    {
        ArgumentNullException.ThrowIfNull(need);
        if (fridge is null)
        {
            return FridgeCoverage.Missing;
        }

        if (!ShoppingQuantities.HasAmount(fridge))
        {
            return FridgeCoverage.Covered;
        }

        if (fridge.Amount == 0m)
        {
            return FridgeCoverage.Missing;
        }

        if (need.Count == 0)
        {
            return FridgeCoverage.Covered;
        }

        if (need.Count > 1 || !ShoppingQuantities.AreComparable(need[0], fridge))
        {
            return FridgeCoverage.NotCompared;
        }

        return ShoppingQuantities.Covers(fridge, need[0]) ? FridgeCoverage.Covered : FridgeCoverage.Partial;
    }

    /// <summary>
    /// The decision for every product of <paramref name="lines"/>, ordered by product id.
    /// </summary>
    /// <param name="lines">The recipes' lines (all products to consider).</param>
    /// <param name="servingsOf">The servings to buy for and the base servings of a recipe.</param>
    /// <param name="fridge">The caller's fridge: product → quantity.</param>
    /// <param name="onList">The caller's list items by product (empty for a preview that ignores the list).</param>
    public static List<MissingProduct> Plan(
        IEnumerable<RecipeIngredientLineRow> lines,
        Func<Guid, (int Servings, int BaseServings)> servingsOf,
        IReadOnlyDictionary<Guid, Quantity> fridge,
        IReadOnlyDictionary<Guid, ShoppingListItemRecord> onList)
    {
        ArgumentNullException.ThrowIfNull(servingsOf);
        ArgumentNullException.ThrowIfNull(fridge);
        ArgumentNullException.ThrowIfNull(onList);

        Quantity Scaled(ShoppingListSourceLine line)
        {
            var (servings, baseServings) = servingsOf(line.RecipeId);
            return ServingsScaler.Scale(line.Quantity, baseServings, servings);
        }

        var plan = new List<MissingProduct>();
        foreach (var (productId, productLines) in RecipeShoppingLines.LinesByProduct(lines).OrderBy(kv => kv.Key))
        {
            var have = fridge.GetValueOrDefault(productId);
            IReadOnlyList<ShoppingListSourceLine> considered = productLines;
            var fridgeAlreadyCounted = false;
            if (onList.TryGetValue(productId, out var item))
            {
                var known = item.Lines.Select(line => line.RecipeId).ToHashSet();
                considered = [.. productLines.Where(line => !known.Contains(line.RecipeId))];
                if (considered.Count == 0)
                {
                    plan.Add(new MissingProduct(productId, productLines, MissingOutcome.AlreadyOnList, [], have, null));
                    continue;
                }

                fridgeAlreadyCounted = item.FridgeQuantity is not null;
            }

            var need = ShoppingQuantities.Combine(considered.Select(Scaled));
            if (fridgeAlreadyCounted)
            {
                plan.Add(new MissingProduct(productId, productLines, MissingOutcome.FridgeAlreadyCounted, need, have, null));
                continue;
            }

            var coverage = Decide(need, have);
            plan.Add(coverage switch
            {
                FridgeCoverage.Partial => new MissingProduct(
                    productId, productLines, MissingOutcome.Partial, need, have, Quantity.Of(have!.Amount!.Value, have.Unit)),
                FridgeCoverage.Covered => new MissingProduct(productId, productLines, MissingOutcome.Covered, need, have, null),
                FridgeCoverage.NotCompared => new MissingProduct(productId, productLines, MissingOutcome.NotCompared, need, have, null),
                _ => new MissingProduct(productId, productLines, MissingOutcome.Missing, need, have, null),
            });
        }

        return plan;
    }

    /// <summary>
    /// The additions of a plan (every product but the covered ones; a partly covered one carries its fridge snapshot),
    /// how many products the fridge covers fully and how many partly.
    /// </summary>
    public static (List<ShoppingListAddition> Additions, int InFridgeCount, int PartlyInFridgeCount) Additions(
        IReadOnlyList<MissingProduct> plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var additions = plan
            .Where(product => product.Outcome != MissingOutcome.Covered)
            .Select(product => new ShoppingListAddition(product.ProductId, IsManual: false, product.Lines)
            {
                FridgeQuantity = product.Subtracted,
            })
            .ToList();
        return (
            additions,
            plan.Count(product => product.Outcome == MissingOutcome.Covered),
            plan.Count(product => product.Outcome == MissingOutcome.Partial));
    }

    /// <summary>The caller's fridge as product → quantity (the first item per product, should a store ever return two).</summary>
    public static Dictionary<Guid, Quantity> FridgeByProduct(IEnumerable<Abstractions.Fridge.FridgeItemRecord> items) =>
        items.GroupBy(item => item.ProductId).ToDictionary(group => group.Key, group => group.First().Quantity);
}

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Nutrition;

/// <summary>
/// The SHA-256 of everything a recipe's nutrition depends on (nutrition plan section 5.5), stored as
/// <c>RecipeNutrition.InputHash</c> (32 bytes). Equal hashes and an equal <see cref="NutritionCalculator.Version"/> mean
/// the stored result is current. Pure and deterministic: invariant culture, decimals without trailing zeros
/// (1.50 and 1.5 hash the same), lines by position, products by id, weights and portions in a fixed order.
/// <para>It covers:</para>
/// <list type="bullet">
/// <item><see cref="NutritionCalculator.Version"/>, <c>BaseServings</c> and <c>FinalWeightGrams</c>;</item>
/// <item>every line: position, product, amount, upper bound, unit, optional flag, and whether its note mentions frying
/// (<see cref="FryingNote.Mentions"/>; the note text itself is not hashed);</item>
/// <item>for every product of the lines: the profile's <c>UpdatedAt</c> (as the plan says) <b>and</b> the values the
/// calculator reads (match status, negligible, density and its source, unit weights, reviewed pack, default amount per
/// line, portion grams per serving), so a change that
/// does not touch the profile row (a unit weight, a pack review, a food re-import) still changes the hash;</item>
/// <item>the matched food: id, source, flags, <c>UpdatedAt</c>, the seven values and every portion.</item>
/// </list>
/// </summary>
public static class NutritionInputHash
{
    /// <summary>The hash of <paramref name="recipe"/> with <paramref name="products"/> (only the products of its lines count).</summary>
    public static byte[] Compute(NutritionRecipeInput recipe, IReadOnlyDictionary<Guid, NutritionProductInput> products)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(products);

        var text = new StringBuilder();
        Append(text, "v", NutritionCalculator.Version.ToString(CultureInfo.InvariantCulture));
        Append(text, "s", recipe.BaseServings.ToString(CultureInfo.InvariantCulture));
        Append(text, "w", recipe.FinalWeightGrams?.ToString(CultureInfo.InvariantCulture));

        foreach (var line in recipe.Lines.OrderBy(l => l.Position).ThenBy(l => l.ProductId))
        {
            Append(
                text,
                "L",
                line.Position.ToString(CultureInfo.InvariantCulture),
                Id(line.ProductId),
                Num(line.Quantity.Amount),
                Num(line.Quantity.AmountMax),
                line.Quantity.Unit.ToString(),
                line.IsOptional ? "1" : "0",
                FryingNote.Mentions(line.Note) ? "1" : "0");
        }

        foreach (var productId in recipe.Lines.Select(l => l.ProductId).Distinct().Order())
        {
            if (!products.TryGetValue(productId, out var product))
            {
                Append(text, "P", Id(productId), "none");
                continue;
            }

            Append(
                text,
                "P",
                Id(productId),
                product.MatchStatus.ToString(),
                product.IsNegligible ? "1" : "0",
                Num(product.DensityGPerMl),
                product.DensitySource?.ToString(),
                Ticks(product.ProfileUpdatedAt),
                Pack(product.ReviewedTypicalPack),
                Num(product.DefaultAmountGrams),
                Num(product.PortionGramsPerServing));

            foreach (var weight in product.UnitWeights.OrderBy(w => w.Unit).ThenBy(w => w.Source).ThenBy(w => w.Status).ThenBy(w => w.GramsPerUnit))
            {
                Append(text, "U", weight.Unit.ToString(), Num(weight.GramsPerUnit), weight.Source.ToString(), weight.Status.ToString());
            }

            if (product.Food is not { } food)
            {
                Append(text, "F", "none");
                continue;
            }

            var v = food.Per100G;
            Append(
                text,
                "F",
                Id(food.FoodId),
                food.SourceCode,
                food.IsDish ? "1" : "0",
                food.IsEnergyFlagged ? "1" : "0",
                food.IsRetired ? "1" : "0",
                Ticks(food.UpdatedAt),
                Num(v.EnergyKcal),
                Num(v.ProteinG),
                Num(v.CarbohydrateG),
                Num(v.FatG),
                Num(v.FibreG),
                Num(v.SugarsG),
                Num(v.SaltG));

            var portions = food.Portions
                .OrderBy(p => p.Description, StringComparer.Ordinal)
                .ThenBy(p => p.Unit)
                .ThenBy(p => p.Amount)
                .ThenBy(p => p.GramWeight)
                .ThenBy(p => p.MillilitreVolume);
            foreach (var portion in portions)
            {
                Append(text, "Q", portion.Description, portion.Unit?.ToString(), Num(portion.Amount), Num(portion.GramWeight), Num(portion.MillilitreVolume));
            }
        }

        return SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()));
    }

    /// <summary>True when two hashes hold the same bytes.</summary>
    public static bool AreEqual(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b) => a.SequenceEqual(b);

    private static void Append(StringBuilder text, string tag, params string?[] fields)
    {
        text.Append(tag);
        foreach (var field in fields)
        {
            // A field separator plus a length prefix, so no field value can imitate a separator.
            var value = field ?? "\u2205";
            text.Append('|').Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
        }

        text.Append('\n');
    }

    private static string Id(Guid id) => id.ToString("N", CultureInfo.InvariantCulture);

    private static string? Num(decimal? value) =>
        value is { } v ? (v / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture) : null;

    private static string? Ticks(DateTime? value) => value?.Ticks.ToString(CultureInfo.InvariantCulture);

    private static string? Pack(Quantity? pack) =>
        pack is null ? null : string.Join('/', Num(pack.Amount) ?? "-", Num(pack.AmountMax) ?? "-", pack.Unit.ToString());
}

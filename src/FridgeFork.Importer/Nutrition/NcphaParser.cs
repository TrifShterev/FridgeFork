using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Importer.Nutrition;

/// <summary>How the "carbohydrate, total" column of НЦОЗА is stored (nutrition plan section 5.1).</summary>
internal enum NcphaCarbMethod
{
    /// <summary>The column is available carbohydrate: stored as is.</summary>
    Available,

    /// <summary>The column is carbohydrate by difference (fibre included): stored as CHO minus fibre, floored at 0.</summary>
    ByDifference,

    /// <summary>Neither could be shown: carbohydrate, and the energy that needs it, stay null.</summary>
    None,
}

/// <summary>Turns the НЦОЗА CSV into harmonised foods: EU energy factors, salt from sodium, sugars null.</summary>
internal static class NcphaParser
{
    /// <summary>Density of ethanol (g/ml), to turn vol% into grams per 100 g (foods and drinks are about 1 g/ml).</summary>
    private const decimal EthanolGramsPerMl = 0.789m;

    public static readonly NutritionSourceInfo Source = new(
        "ncpha",
        "НЦОЗА, Българска база данни за състав на храните",
        "Free to use (user decision, no written permission needed)",
        "НЦОЗА, Българска база данни за състав на храните (09.2021)",
        "https://ncpha.government.bg",
        "09.2021");

    public static (List<ParsedFood> Foods, ParseReport Report) Parse(IReadOnlyList<NcphaRow> rows, NcphaCarbMethod method)
    {
        var report = new ParseReport();
        var foods = new List<ParsedFood>(rows.Count);
        foreach (var row in rows.OrderBy(r => r.Code))
        {
            var fibre = row["Fibre_g"];
            var cho = row["Cho_g"];
            decimal? carbs = method switch
            {
                NcphaCarbMethod.Available => cho,
                NcphaCarbMethod.ByDifference => cho is null ? null : Math.Max(0m, cho.Value - (fibre ?? 0m)),
                _ => null,
            };

            var alcohol = row["AlcoholVol_pct"] is { } vol ? vol * EthanolGramsPerMl : (decimal?)null;
            var energy = EnergyFactors.Kcal(row["Protein_g"], carbs, row["Fat_g"], fibre, alcohol, null, null);
            if (energy is null)
            {
                report.WithoutEnergy++;
            }

            // No source energy to compare with, so the flag marks an implausible composition: macronutrients adding up to more than 100 g per 100 g.
            var implausible = row["Protein_g"] is { } p && row["Fat_g"] is { } f && carbs is { } c && p + f + c + (fibre ?? 0m) > 100.5m;
            if (implausible)
            {
                report.EnergyAbove10++;
                report.Flagged.Add($"ncpha {row.Code} {row.NameEn}: macronutrients add up to more than 100 g per 100 g");
            }

            var names = new List<(Language, string)>();
            if (row.NameBg.Length > 0)
            {
                names.Add((Language.Bg, row.NameBg));
            }

            if (row.NameEn.Length > 0)
            {
                names.Add((Language.En, row.NameEn));
            }

            foods.Add(new ParsedFood
            {
                SourceFoodId = row.Code.ToString(System.Globalization.CultureInfo.InvariantCulture),
                State = StateOf(row.NameEn),
                IsDish = false,
                EnergyKcal = energy,
                SourceEnergyKcal = null,
                ProteinG = row["Protein_g"],
                CarbohydrateG = carbs,
                FatG = row["Fat_g"],
                FibreG = fibre,
                SugarsG = null, // the table has added sugar only
                AlcoholG = alcohol,
                SaltG = row["Na_mg"] is { } na ? na * 2.5m / 1000m : null,
                IsEnergyFlagged = implausible,
                Names = names,
            });
        }

        report.Foods = foods.Count;
        report.Notes.Add($"Carbohydrate method: {method}. Sugars are null for every food (added sugar only in the source).");
        return (foods, report);
    }

    private static FoodState StateOf(string nameEn)
    {
        var text = nameEn.ToLowerInvariant();
        if (text.Contains("raw", StringComparison.Ordinal))
        {
            return FoodState.Raw;
        }

        return new[] { "boiled", "cooked", "roasted", "fried", "baked", "stewed", "grilled" }.Any(text.Contains) ? FoodState.Cooked : FoodState.Unknown;
    }
}

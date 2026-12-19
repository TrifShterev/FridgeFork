using FridgeFork.Application.Nutrition;
using System.Globalization;
using System.Text;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Importer.Nutrition;

/// <summary>
/// Reads the Fineli Release 20 basic package (ISO-8859-1, ';' separated, decimal comma; nutrition plan section 3.5):
/// foods, EN and FI names, the nutrients of the plan and the household portions.
/// </summary>
internal static class FineliParser
{
    public static readonly NutritionSourceInfo Source = new(
        "fineli",
        "Fineli, Finnish Food Composition Database",
        "CC BY 4.0",
        "Finnish Institute for Health and Welfare, Fineli",
        "https://fineli.fi",
        "20.0 (2019-06-27)");

    private static readonly Encoding Latin1 = Encoding.Latin1;

    public static (List<ParsedFood> Foods, ParseReport Report) Parse(string folder)
    {
        var report = new ParseReport();
        var foods = new Dictionary<string, FoodBuilder>(StringComparer.Ordinal);

        foreach (var row in ReadRows(Path.Combine(folder, "food.csv")))
        {
            var id = row["FOODID"];
            var type = row["FOODTYPE"];
            foods[id] = new FoodBuilder
            {
                Id = id,
                IsDish = string.Equals(type, "DISH", StringComparison.Ordinal),
                State = StateOf(row["PROCESS"]),
                EdiblePercent = Number(row["EDPORT"]),
            };
        }

        foreach (var (file, lang) in new[] { ("foodname_EN.csv", Language.En), ("foodname_FI.csv", Language.Fi) })
        {
            foreach (var row in ReadRows(Path.Combine(folder, file)))
            {
                if (foods.TryGetValue(row["FOODID"], out var food) && row["FOODNAME"].Trim() is { Length: > 0 } name)
                {
                    food.Names.Add((lang, name));
                }
            }
        }

        foreach (var row in ReadRows(Path.Combine(folder, "component_value.csv")))
        {
            if (!foods.TryGetValue(row["FOODID"], out var food))
            {
                continue;
            }

            var value = Number(row["BESTLOC"]);
            food.Values[row["EUFDNAME"]] = value;
        }

        foreach (var row in ReadRows(Path.Combine(folder, "foodaddunit.csv")))
        {
            if (foods.TryGetValue(row["FOODID"], out var food) && Number(row["MASS"]) is { } mass && Portion(row["FOODUNIT"], mass) is { } portion)
            {
                food.Portions.Add(portion);
            }
        }

        var result = new List<ParsedFood>(foods.Count);
        foreach (var food in foods.Values.OrderBy(f => int.Parse(f.Id, CultureInfo.InvariantCulture)))
        {
            result.Add(food.Build(report));
        }

        report.Foods = result.Count;
        report.Dishes = result.Count(f => f.IsDish);
        return (result, report);
    }

    private static FoodState StateOf(string process) => process switch
    {
        "RAW" or "DRIE" => FoodState.Raw, // dried = uncooked ingredient (dry beans, flour, dried fruit)
        "BOIL" or "BOILDR" or "BAK" or "FRIE" or "GRIL" or "ROAS" or "SMOK" or "MASH" => FoodState.Cooked,
        "IND" or "MIX" or "CANN" or "FROZ" or "SALT" or "SOUR" or "SEMI" => FoodState.Prepared,
        _ => FoodState.Unknown,
    };

    /// <summary>Household measures: DL, tablespoon, teaspoon, pieces, portions, kg and l. The mass is grams per one such measure.</summary>
    private static ParsedPortion? Portion(string unit, decimal mass) => unit switch
    {
        "DL" => new ParsedPortion("DL", Unit.Millilitre, 100m, mass, 100m),
        "RKL" => new ParsedPortion("RKL", Unit.Tablespoon, 1m, mass, 15m),
        "TL" => new ParsedPortion("TL", Unit.Teaspoon, 1m, mass, 5m),
        "KPL_S" or "KPL_M" or "KPL_L" or "KPL_VALM" => new ParsedPortion(unit, Unit.Piece, 1m, mass, null),
        "PORTS" or "PORTM" or "PORTL" => new ParsedPortion(unit, null, 1m, mass, null),
        "KG" => new ParsedPortion("KG", Unit.Kilogram, 1m, mass, null),
        "L" => new ParsedPortion("L", Unit.Litre, 1m, mass, 1000m),
        _ => null,
    };

    private static decimal? Number(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : decimal.Parse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>Rows keyed by header name. Header and cells are ';' separated; no quoting is used by the package.</summary>
    private static IEnumerable<Dictionary<string, string>> ReadRows(string path)
    {
        using var reader = new StreamReader(path, Latin1);
        var header = (reader.ReadLine() ?? throw new InvalidDataException($"{path} is empty.")).TrimStart('\uFEFF').Split(';');
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0)
            {
                continue;
            }

            var cells = line.Split(';');
            var row = new Dictionary<string, string>(header.Length, StringComparer.Ordinal);
            for (var i = 0; i < header.Length; i++)
            {
                row[header[i]] = i < cells.Length ? cells[i] : string.Empty;
            }

            yield return row;
        }
    }

    private sealed class FoodBuilder
    {
        public required string Id { get; init; }

        public bool IsDish { get; init; }

        public FoodState State { get; init; }

        public decimal? EdiblePercent { get; init; }

        public Dictionary<string, decimal?> Values { get; } = new(StringComparer.Ordinal);

        public List<(Language Lang, string Name)> Names { get; } = [];

        public List<ParsedPortion> Portions { get; } = [];

        private decimal? V(string key) => Values.TryGetValue(key, out var v) ? v : null;

        public ParsedFood Build(ParseReport report)
        {
            var protein = V("PROT");
            var fat = V("FAT");
            var carbs = V("CHOAVL");
            var fibre = V("FIBC");
            var alcohol = V("ALC");
            var energy = EnergyFactors.Kcal(protein, carbs, fat, fibre, alcohol, V("OA"), V("SUGOH"));
            var sourceEnergy = V("ENERC") is { } kj ? kj / EnergyFactors.KjPerKcal : (decimal?)null;
            var (relative, above5, above10) = EnergyCheck.Compare(energy, sourceEnergy);
            if (energy is null)
            {
                report.WithoutEnergy++;
            }

            if (above5)
            {
                report.EnergyAbove5++;
            }

            if (above10)
            {
                report.EnergyAbove10++;
                var name = Names.FirstOrDefault(n => n.Lang == Language.En).Name ?? Names.FirstOrDefault().Name ?? "?";
                report.Flagged.Add(string.Create(CultureInfo.InvariantCulture,
                    $"fineli {Id} {name}: recomputed {energy:0.#} kcal vs source {sourceEnergy:0.#} kcal ({relative:P1})"));
            }

            return new ParsedFood
            {
                SourceFoodId = Id,
                State = State,
                IsDish = IsDish,
                EdiblePercent = EdiblePercent,
                EnergyKcal = energy,
                SourceEnergyKcal = sourceEnergy,
                ProteinG = protein,
                CarbohydrateG = carbs,
                FatG = fat,
                FibreG = fibre,
                SugarsG = V("SUGAR"),
                AlcoholG = alcohol,
                SaltG = V("NACL") is { } mg ? mg / 1000m : null,
                IsEnergyFlagged = above10,
                Names = Names.Distinct().ToList(),
                Portions = Portions,
            };
        }
    }
}

internal sealed record NutritionSourceInfo(string Code, string Name, string Licence, string AttributionText, string Url, string ReleaseLabel);

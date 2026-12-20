using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Importer.Nutrition;

/// <summary>
/// Reads the three USDA FoodData Central downloads (SR Legacy CSV, Foundation Foods JSON, FNDDS JSON; nutrition plan
/// section 3) into harmonised foods: per 100 g, EU energy factors, available carbohydrate = by difference minus fibre,
/// salt from sodium, EN names, household portions. The big JSON files are streamed element by element.
/// </summary>
internal static partial class UsdaParser
{
    private const string Url = "https://fdc.nal.usda.gov";
    private const string Licence = "CC0 1.0";
    private const string Attribution = "U.S. Department of Agriculture, Agricultural Research Service. FoodData Central";

    public static readonly NutritionSourceInfo SrSource = new("usda-sr", "USDA FoodData Central, SR Legacy", Licence, Attribution, Url, "SR Legacy 2018-04");
    public static readonly NutritionSourceInfo FoundationSource = new("usda-foundation", "USDA FoodData Central, Foundation Foods", Licence, Attribution, Url, "Foundation Foods 2026-10");
    public static readonly NutritionSourceInfo FnddsSource = new("usda-fndds", "USDA FoodData Central, FNDDS", Licence, Attribution, Url, "FNDDS 2021-2023 (2024-10)");

    // Nutrient ids (verified against nutrient.csv of SR Legacy and the Foundation / FNDDS JSON, 19 Dec 2026).
    private const int Protein = 1003;
    private const int Fat = 1004;
    private const int CarbohydrateByDifference = 1005;
    private const int Energy = 1008;
    private const int Alcohol = 1018;
    private const int Fibre = 1079;
    private const int Sodium = 1093;
    private const int SugarsTotal = 2000;
    private const int SugarsTotalNlea = 1063;
    private const int EnergyAtwaterGeneral = 2047;
    private const int EnergyAtwaterSpecific = 2048;

    private static readonly (int Id, string Unit)[] ExpectedUnits =
    [
        (Protein, "g"), (Fat, "g"), (CarbohydrateByDifference, "g"), (Energy, "kcal"), (Alcohol, "g"), (Fibre, "g"),
        (Sodium, "mg"), (SugarsTotal, "g"), (SugarsTotalNlea, "g"), (EnergyAtwaterGeneral, "kcal"), (EnergyAtwaterSpecific, "kcal"),
    ];

    private static readonly HashSet<int> WantedNutrients = [.. ExpectedUnits.Select(x => x.Id)];

    private enum Kind
    {
        Sr,
        Foundation,
        Fndds,
    }

    // ------------------------------------------------------------------ SR Legacy (CSV)

    public static async Task<(List<ParsedFood> Foods, ParseReport Report)> ParseSrAsync(string folder, CancellationToken ct)
    {
        var report = new ParseReport();
        var nutrientUnits = new Dictionary<int, string>();
        await foreach (var row in ReadCsvAsync(Path.Combine(folder, "nutrient.csv"), ct))
        {
            nutrientUnits[Int(row["id"])] = row["unit_name"].ToLowerInvariant();
        }

        foreach (var (id, unit) in ExpectedUnits)
        {
            if (!nutrientUnits.TryGetValue(id, out var actual) || actual != unit)
            {
                throw new InvalidDataException($"nutrient.csv: nutrient {id} is '{(actual ?? "missing")}', expected unit '{unit}'. The nutrient ids of this release differ from the mapping.");
            }
        }

        var categories = new Dictionary<int, string>();
        await foreach (var row in ReadCsvAsync(Path.Combine(folder, "food_category.csv"), ct))
        {
            categories[Int(row["id"])] = row["description"];
        }

        var units = new Dictionary<int, string>();
        await foreach (var row in ReadCsvAsync(Path.Combine(folder, "measure_unit.csv"), ct))
        {
            units[Int(row["id"])] = row["name"];
        }

        var foods = new Dictionary<string, SrFood>(StringComparer.Ordinal);
        await foreach (var row in ReadCsvAsync(Path.Combine(folder, "food.csv"), ct))
        {
            if (row["data_type"] != "sr_legacy_food")
            {
                continue;
            }

            var category = row["food_category_id"].Length > 0 && categories.TryGetValue(Int(row["food_category_id"]), out var c) ? c : string.Empty;
            foods[row["fdc_id"]] = new SrFood(row["description"], category);
        }

        await foreach (var row in ReadCsvAsync(Path.Combine(folder, "food_nutrient.csv"), ct))
        {
            var nutrientId = Int(row["nutrient_id"]);
            if (WantedNutrients.Contains(nutrientId) && foods.TryGetValue(row["fdc_id"], out var food) && Dec(row["amount"]) is { } amount)
            {
                food.Nutrients[nutrientId] = (amount, nutrientUnits[nutrientId]);
            }
        }

        await foreach (var row in ReadCsvAsync(Path.Combine(folder, "food_portion.csv"), ct))
        {
            if (!foods.TryGetValue(row["fdc_id"], out var food))
            {
                continue;
            }

            var unitName = row["measure_unit_id"].Length > 0 && units.TryGetValue(Int(row["measure_unit_id"]), out var u) && u != "undetermined" ? u : string.Empty;
            var modifier = row["modifier"].Trim();
            var text = unitName.Length == 0 ? modifier : modifier.Length == 0 ? unitName : unitName + ", " + modifier;
            food.Portions.Add((text, Dec(row["amount"]) ?? 1m, Dec(row["gram_weight"]) ?? 0m));
        }

        var result = new List<ParsedFood>(foods.Count);
        foreach (var (id, food) in foods.OrderBy(f => long.Parse(f.Key, CultureInfo.InvariantCulture)))
        {
            Add(result, report, Kind.Sr, id, food.Description, food.Category, food.Nutrients, food.Portions, fnddsCategory: null);
        }

        return (result, report);
    }

    private sealed record SrFood(string Description, string Category)
    {
        public Dictionary<int, (decimal Amount, string Unit)> Nutrients { get; } = [];

        public List<(string Text, decimal Amount, decimal Grams)> Portions { get; } = [];
    }

    // ------------------------------------------------------------------ Foundation and FNDDS (JSON)

    public static async Task<(List<ParsedFood> Foods, ParseReport Report)> ParseFoundationAsync(string file, CancellationToken ct)
    {
        var report = new ParseReport();
        var result = new List<ParsedFood>();
        await foreach (var element in StreamArrayAsync(file, ct))
        {
            if (element.TryGetProperty("foodClass", out var cls) && cls.GetString() != "FinalFood")
            {
                continue;
            }

            var category = element.TryGetProperty("foodCategory", out var cat) && cat.TryGetProperty("description", out var cd) ? cd.GetString() ?? string.Empty : string.Empty;
            var portions = new List<(string Text, decimal Amount, decimal Grams)>();
            if (element.TryGetProperty("foodPortions", out var ps))
            {
                foreach (var p in ps.EnumerateArray())
                {
                    var unitName = p.TryGetProperty("measureUnit", out var mu) && mu.TryGetProperty("name", out var mn) && mn.GetString() is { } n && n != "undetermined" ? n : string.Empty;
                    var modifier = p.TryGetProperty("modifier", out var mod) ? (mod.GetString() ?? string.Empty).Trim() : string.Empty;
                    var text = unitName.Length == 0 ? modifier : modifier.Length == 0 ? unitName : unitName + ", " + modifier;
                    var amount = p.TryGetProperty("amount", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetDecimal() : 1m;
                    var grams = p.TryGetProperty("gramWeight", out var g) && g.ValueKind == JsonValueKind.Number ? g.GetDecimal() : 0m;
                    portions.Add((text, amount, grams));
                }
            }

            Add(result, report, Kind.Foundation, FdcId(element), element.GetProperty("description").GetString() ?? string.Empty, category, ReadNutrients(element), portions, fnddsCategory: null);
        }

        return (result.OrderBy(f => long.Parse(f.SourceFoodId, CultureInfo.InvariantCulture)).ToList(), report);
    }

    public static async Task<(List<ParsedFood> Foods, ParseReport Report)> ParseFnddsAsync(string file, CancellationToken ct)
    {
        var report = new ParseReport();
        var result = new List<ParsedFood>();
        await foreach (var element in StreamArrayAsync(file, ct))
        {
            var category = element.TryGetProperty("wweiaFoodCategory", out var cat) && cat.TryGetProperty("wweiaFoodCategoryDescription", out var cd) ? cd.GetString() ?? string.Empty : string.Empty;
            var portions = new List<(string Text, decimal Amount, decimal Grams)>();
            if (element.TryGetProperty("foodPortions", out var ps))
            {
                foreach (var p in ps.EnumerateArray())
                {
                    // "1 cup", "2 tbsp", "1 medium": the number is part of the description; the amount is parsed from it.
                    var text = p.TryGetProperty("portionDescription", out var d) ? (d.GetString() ?? string.Empty).Trim() : string.Empty;
                    var grams = p.TryGetProperty("gramWeight", out var g) && g.ValueKind == JsonValueKind.Number ? g.GetDecimal() : 0m;
                    portions.Add((text, 0m, grams));
                }
            }

            Add(result, report, Kind.Fndds, FdcId(element), element.GetProperty("description").GetString() ?? string.Empty, category, ReadNutrients(element), portions, fnddsCategory: category);
        }

        return (result.OrderBy(f => long.Parse(f.SourceFoodId, CultureInfo.InvariantCulture)).ToList(), report);
    }

    private static string FdcId(JsonElement element) => element.GetProperty("fdcId").GetInt64().ToString(CultureInfo.InvariantCulture);

    private static Dictionary<int, (decimal Amount, string Unit)> ReadNutrients(JsonElement element)
    {
        var result = new Dictionary<int, (decimal, string)>();
        if (!element.TryGetProperty("foodNutrients", out var nutrients))
        {
            return result;
        }

        foreach (var n in nutrients.EnumerateArray())
        {
            if (!n.TryGetProperty("nutrient", out var nutrient) || !nutrient.TryGetProperty("id", out var idElement) || !idElement.TryGetInt32(out var id)
                || !WantedNutrients.Contains(id) || !n.TryGetProperty("amount", out var amount) || amount.ValueKind != JsonValueKind.Number)
            {
                continue;
            }

            var unit = nutrient.TryGetProperty("unitName", out var u) ? (u.GetString() ?? string.Empty).ToLowerInvariant() : string.Empty;
            result[id] = (amount.GetDecimal(), unit);
        }

        return result;
    }

    /// <summary>Streams the elements of the single top-level array of <c>{ "Key": [ ... ] }</c> without loading the file.</summary>
    private static async IAsyncEnumerable<JsonElement> StreamArrayAsync(string file, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        var head = new byte[256];
        var read = await stream.ReadAsync(head, ct);
        var open = Array.IndexOf(head, (byte)'[', 0, read);
        if (open < 0)
        {
            throw new InvalidDataException($"{file}: no top-level array found.");
        }

        // The array is followed by the closing brace of the wrapper object; hide everything after the last bracket.
        var tail = new byte[256];
        stream.Position = Math.Max(0, stream.Length - tail.Length);
        var tailRead = await stream.ReadAsync(tail, ct);
        var close = Array.LastIndexOf(tail, (byte)']', tailRead - 1, tailRead);
        if (close < 0)
        {
            throw new InvalidDataException($"{file}: the top-level array is not closed.");
        }

        var end = stream.Length - tailRead + close + 1;
        stream.Position = open;
        await using var bounded = new BoundedStream(stream, end - open);
        await foreach (var element in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(bounded, cancellationToken: ct))
        {
            yield return element;
        }
    }

    // ------------------------------------------------------------------ shared harmonisation

    private static void Add(
        List<ParsedFood> foods,
        ParseReport report,
        Kind kind,
        string id,
        string description,
        string category,
        Dictionary<int, (decimal Amount, string Unit)> nutrients,
        List<(string Text, decimal Amount, decimal Grams)> rawPortions,
        string? fnddsCategory)
    {
        decimal? Get(int nutrientId, string wantedUnit)
        {
            if (!nutrients.TryGetValue(nutrientId, out var v))
            {
                return null;
            }

            // Convert the few units that may differ; anything else is not trusted.
            return (v.Unit, wantedUnit) switch
            {
                (var u, var w) when u == w => v.Amount,
                ("g", "mg") => v.Amount * 1000m,
                ("µg" or "ug", "mg") => v.Amount / 1000m,
                _ => null,
            };
        }

        var protein = Get(Protein, "g");
        var fat = Get(Fat, "g");
        var byDifference = Get(CarbohydrateByDifference, "g");
        var fibre = Get(Fibre, "g");
        var sugars = Get(SugarsTotal, "g") ?? Get(SugarsTotalNlea, "g");
        var alcohol = Get(Alcohol, "g");
        var sodiumMg = Get(Sodium, "mg");
        var sourceEnergy = Get(Energy, "kcal") ?? Get(EnergyAtwaterSpecific, "kcal") ?? Get(EnergyAtwaterGeneral, "kcal");

        if (protein is null && fat is null && byDifference is null && sourceEnergy is null)
        {
            // Nothing analysed (for example FNDDS "Milk, human"): not a usable reference food.
            report.SkippedFoods++;
            return;
        }

        var carbs = EnergyFactors.AvailableCarbohydrateFromByDifference(byDifference, fibre);
        var energy = EnergyFactors.Kcal(protein, carbs, fat, fibre, alcohol);
        var (_, above5, above10) = EnergyCheck.Compare(energy, sourceEnergy);

        var isDish = kind switch
        {
            Kind.Fndds => FnddsDish().IsMatch(fnddsCategory ?? string.Empty),
            _ => category is "Fast Foods" or "Meals, Entrees, and Side Dishes" or "Restaurant Foods" || description.StartsWith("Soup,", StringComparison.OrdinalIgnoreCase),
        };

        report.Foods++;
        if (isDish)
        {
            report.Dishes++;
        }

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
            report.Flagged.Add(string.Create(CultureInfo.InvariantCulture, $"{id} {description}: computed {energy:0.#} kcal, source {sourceEnergy:0.#} kcal"));
        }

        var portions = new List<ParsedPortion>();
        foreach (var (text, amountField, grams) in rawPortions)
        {
            if (UsdaPortions.Map(text, amountField, grams, parseLeadingAmount: kind == Kind.Fndds) is { } portion)
            {
                portions.Add(portion);
            }
            else
            {
                report.SkippedPortions++;
            }
        }

        foods.Add(new ParsedFood
        {
            SourceFoodId = id,
            State = StateOf(description, isDish, kind),
            IsDish = isDish,
            EdiblePercent = null,
            EnergyKcal = energy,
            SourceEnergyKcal = sourceEnergy,
            ProteinG = protein,
            CarbohydrateG = carbs,
            FatG = fat,
            FibreG = fibre,
            SugarsG = sugars,
            AlcoholG = alcohol,
            SaltG = sodiumMg is null ? null : sodiumMg.Value * 2.5m / 1000m,
            IsEnergyFlagged = above10,
            Names = [(Language.En, description.Trim())],
            Portions = portions,
        });
    }

    private static FoodState StateOf(string description, bool isDish, Kind kind)
    {
        var d = description.ToLowerInvariant();
        if (CookedWords().IsMatch(d))
        {
            return FoodState.Cooked;
        }

        if (RawWord().IsMatch(d))
        {
            return FoodState.Raw;
        }

        if (isDish || PreparedWord().IsMatch(d))
        {
            return FoodState.Prepared;
        }

        return FoodState.Unknown;
    }

    [GeneratedRegex(@"\b(cooked|boiled|baked|roasted|fried|grilled|steamed|braised|broiled|stewed|simmered|microwaved|toasted|scrambled|poached|pan-fried|deep-fried)\b")]
    private static partial Regex CookedWords();

    [GeneratedRegex(@"\braw\b")]
    private static partial Regex RawWord();

    [GeneratedRegex(@"\b(prepared|reconstituted|ready-to-eat|ready to eat|ready-to-serve)\b")]
    private static partial Regex PreparedWord();

    /// <summary>WWEIA categories made of mixed dishes and composed items.</summary>
    [GeneratedRegex(@"mixed dish|dishes|sandwich|burger|pizza|burrito|taco|soup|egg rolls|fried rice|macaroni and cheese|stir-fry|nachos|salad|ramen|turnover|baby food: (mixtures|meat and dinners)|mashed potatoes", RegexOptions.IgnoreCase)]
    private static partial Regex FnddsDish();

    // ------------------------------------------------------------------ CSV

    private static int Int(string value) => int.Parse(value, CultureInfo.InvariantCulture);

    private static decimal? Dec(string value) =>
        decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    private static async IAsyncEnumerable<Dictionary<string, string>> ReadCsvAsync(string path, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1 << 16);
        var header = await ReadRecordAsync(reader);
        if (header is null)
        {
            yield break;
        }

        while (await ReadRecordAsync(reader) is { } fields)
        {
            ct.ThrowIfCancellationRequested();
            if (fields.Count == 1 && fields[0].Length == 0)
            {
                continue;
            }

            var row = new Dictionary<string, string>(header.Count, StringComparer.Ordinal);
            for (var i = 0; i < header.Count; i++)
            {
                row[header[i]] = i < fields.Count ? fields[i] : string.Empty;
            }

            yield return row;
        }
    }

    /// <summary>One CSV record: comma separated, optional double quotes with "" as an escaped quote, quoted fields may span lines.</summary>
    private static async Task<List<string>?> ReadRecordAsync(StreamReader reader)
    {
        var line = await reader.ReadLineAsync();
        if (line is null)
        {
            return null;
        }

        var fields = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var i = 0;
        while (true)
        {
            if (i >= line.Length)
            {
                if (!inQuotes)
                {
                    break;
                }

                // A quoted field continues on the next line.
                field.Append('\n');
                line = await reader.ReadLineAsync();
                if (line is null)
                {
                    break;
                }

                i = 0;
                continue;
            }

            var c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == ',')
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else
            {
                field.Append(c);
            }

            i++;
        }

        fields.Add(field.ToString());
        return fields;
    }
}

/// <summary>
/// Maps a USDA portion text to a volume portion (cup, fl oz, tablespoon, teaspoon) or a countable one (piece, clove, head, slice, leaf,
/// sprig, bunch, handful); anything else is skipped. The source text is kept as the description (so "medium" stays visible to the
/// piece picker). A stick has no <c>Unit</c> value yet and is skipped.
/// </summary>
internal static partial class UsdaPortions
{
    private const decimal CupMl = 240m;
    private const decimal TablespoonMl = 15m;
    private const decimal TeaspoonMl = 5m;
    private const decimal FluidOunceMl = 29.5735m;

    [GeneratedRegex(@"^\s*(?<n>\d+(?:\.\d+)?(?:\s+\d+/\d+)?|\d+/\d+)\s+(?<rest>.+)$")]
    private static partial Regex LeadingNumber();

    // A measure may carry a preparation qualifier ("tsp, ground", "tbsp, leaves", "cup, packed", "cup, chopped") that says how the food sits in the measure;
    // "heaping" and the like, and fl oz with a qualifier, stay skipped.
    [GeneratedRegex(@"^(?<unit>cups?|tbsps?|tablespoons?|tsps?|teaspoons?|fl\.?\s?oz)(?:\s*\(.*\))?(?:,\s*(?<q>ground|leaves|whole|crushed|crumbled|dried|rubbed|flakes|seeds?|grated|minced|powder|fresh|packed|unpacked|sifted|unsifted|chopped|sliced|diced|shredded|halves|pieces|cubes))?$")]
    private static partial Regex Volume();

    [GeneratedRegex(@"^(?:(?:extra large|extra small|large|medium|small|jumbo)(?:\s+whole)?|each|pieces?|unit|whole|eggs?)(?:\s+eggs?)?$|^eggs?,\s*(?:extra large|large|medium|small|jumbo)$")]
    private static partial Regex PieceWords();

    [GeneratedRegex(@"\s*\([^)]*\)\s*$")]
    private static partial Regex TrailingParenthesis();

    [GeneratedRegex(@"^[a-z]+")]
    private static partial Regex FirstWord();

    [GeneratedRegex(@"\b(?<w>cloves?|heads?|bulbs?|slices?|wedges?|rings?|leaf|leaves|sprigs?|bunch(?:es)?|handfuls?)\b")]
    private static partial Regex CountKeyword();

    // First words of a portion that is a measure or a package, never a countable of the food itself.
    private static readonly HashSet<string> NotCountable = new(StringComparer.Ordinal)
    {
        "cup", "cups", "tbsp", "tbsps", "tsp", "tsps", "tablespoon", "tablespoons", "teaspoon", "teaspoons", "oz", "lb", "fl", "cubic", "serving", "package",
        "packet", "can", "jar", "bottle", "container", "bag", "box", "pint", "quart", "gallon", "liter", "ml", "stick", "drumstick", "breadstick",
    };

    // Whole items named by what they are ("1 medium", "1 fruit (2-3/8" dia)", "1 tomato").
    private static readonly HashSet<string> PieceFirstWords = new(StringComparer.Ordinal)
    {
        "fruit", "item", "large", "medium", "small", "extra", "jumbo", "each", "piece", "pieces", "unit", "whole", "egg", "eggs",
        "tomato", "tomatoes", "onion", "onions", "potato", "potatoes", "banana", "ear", "stalk", "spear", "pepper", "pod",
    };

    public static ParsedPortion? Map(string rawText, decimal amountField, decimal grams, bool parseLeadingAmount)
    {
        var text = Regex.Replace(rawText.Trim(), @"\s+", " ");
        if (text.Length == 0 || text.Length > 100 || grams <= 0m || grams >= 1_000_000m)
        {
            return null;
        }

        var amount = amountField;
        var rest = text.ToLowerInvariant();
        if (parseLeadingAmount)
        {
            var m = LeadingNumber().Match(rest);
            if (!m.Success || ParseNumber(m.Groups["n"].Value) is not { } n)
            {
                return null;
            }

            amount = n;
            rest = m.Groups["rest"].Value.Trim();
        }

        if (amount <= 0m || amount >= 100_000m)
        {
            return null;
        }

        if (Volume().Match(rest) is { Success: true } v)
        {
            var unit = v.Groups["unit"].Value;
            var qualified = v.Groups["q"].Success;
            if (unit.StartsWith("cup", StringComparison.Ordinal))
            {
                // A cup is stored as "amount x 240 ml weighs grams" so the density is grams per ml.
                return new ParsedPortion(text, Unit.Millilitre, amount * CupMl, grams, amount * CupMl);
            }

            if (unit.StartsWith("fl", StringComparison.Ordinal))
            {
                return qualified ? null : new ParsedPortion(text, Unit.Millilitre, amount * FluidOunceMl, grams, amount * FluidOunceMl);
            }

            return unit.StartsWith("tb", StringComparison.Ordinal)
                || unit.StartsWith("tablespoon", StringComparison.Ordinal)
                    ? new ParsedPortion(text, Unit.Tablespoon, amount, grams, amount * TablespoonMl)
                    : new ParsedPortion(text, Unit.Teaspoon, amount, grams, amount * TeaspoonMl);
        }

        var cleaned = TrailingParenthesis().Replace(rest, string.Empty).Trim();
        var first = FirstWord().Match(cleaned).Value;
        if (first.Length > 0 && !NotCountable.Contains(first) && CountKeyword().Match(cleaned) is { Success: true } k)
        {
            var counted = k.Groups["w"].Value switch
            {
                var w when w.StartsWith("clove", StringComparison.Ordinal) => Unit.Clove,
                var w when w.StartsWith("head", StringComparison.Ordinal) || w.StartsWith("bulb", StringComparison.Ordinal) => Unit.Head,
                var w when w.StartsWith("leaf", StringComparison.Ordinal) || w == "leaves" => Unit.Leaf,
                var w when w.StartsWith("sprig", StringComparison.Ordinal) => Unit.Sprig,
                var w when w.StartsWith("bunch", StringComparison.Ordinal) => Unit.Bunch,
                var w when w.StartsWith("handful", StringComparison.Ordinal) => Unit.Handful,
                _ => Unit.Slice,
            };
            return new ParsedPortion(text, counted, amount, grams, null);
        }

        if (PieceWords().IsMatch(cleaned) || (first.Length > 0 && PieceFirstWords.Contains(first)))
        {
            return new ParsedPortion(text, Unit.Piece, amount, grams, null);
        }

        return null;
    }

    private static decimal? ParseNumber(string value)
    {
        var total = 0m;
        foreach (var part in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Contains('/'))
            {
                var f = part.Split('/');
                if (!decimal.TryParse(f[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
                    || !decimal.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den) || den == 0m)
                {
                    return null;
                }

                total += num / den;
            }
            else if (decimal.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var whole))
            {
                total += whole;
            }
            else
            {
                return null;
            }
        }

        return total;
    }
}

/// <summary>Read-only view of the next <c>length</c> bytes of a stream.</summary>
internal sealed class BoundedStream(Stream inner, long length) : Stream
{
    private long remaining = length;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (remaining <= 0)
        {
            return 0;
        }

        var read = inner.Read(buffer[..(int)Math.Min(buffer.Length, remaining)]);
        remaining -= read;
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (remaining <= 0)
        {
            return 0;
        }

        var read = await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, remaining)], cancellationToken);
        remaining -= read;
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

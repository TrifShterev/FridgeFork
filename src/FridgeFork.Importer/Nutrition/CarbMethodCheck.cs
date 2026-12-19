using System.Globalization;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Nutrition;

/// <summary>
/// Decides what the "carbohydrate, total" column of НЦОЗА means (nutrition plan section 5.1) by comparing about 15 high-fibre
/// foods with their Fineli equivalents: <c>CHOAVL</c> (available) and <c>CHOCDF</c> (by difference; from the 74-nutrient package,
/// else CHOAVL + FIBC).
/// </summary>
internal sealed class CarbMethodCheck
{
    /// <summary>НЦОЗА food code, Fineli FOODID, label. Keyed by source ids so the list stays valid when names are edited.</summary>
    public static readonly IReadOnlyList<(int Ncpha, string Fineli, string Label)> Pairs = CarbPairs.All;

    private const int Needed = 12;
    private const decimal Tolerance = 0.10m;

    public sealed record PairResult(string Label, int NcphaCode, string FineliId, string FineliName, decimal? Ncpha, decimal? Available, decimal? Difference, bool NearAvailable, bool NearDifference);

    public List<PairResult> Results { get; } = [];

    public int NearAvailable => Results.Count(r => r.NearAvailable);

    public int NearDifference => Results.Count(r => r.NearDifference);

    public NcphaCarbMethod Verdict { get; private set; } = NcphaCarbMethod.None;

    public string Reason { get; private set; } = string.Empty;

    public static async Task<CarbMethodCheck> RunAsync(FridgeForkDbContext db, IReadOnlyList<NcphaRow> rows, string fullPackagePath, CancellationToken ct)
    {
        var check = new CarbMethodCheck();
        var byCode = rows.ToDictionary(r => r.Code);
        var ids = Pairs.Select(p => p.Fineli).ToList();
        var fineli = await db.FoodNutrition.AsNoTracking()
            .Where(f => f.Source!.Code == "fineli" && ids.Contains(f.SourceFoodId))
            .Select(f => new { f.SourceFoodId, f.CarbohydrateG, f.FibreG, Name = f.Names.Where(n => n.Lang == Language.En).Select(n => n.Name).FirstOrDefault() })
            .ToDictionaryAsync(f => f.SourceFoodId, ct);
        var chocdf = ReadChocdf(fullPackagePath, ids);

        foreach (var (code, fineliId, label) in Pairs)
        {
            if (!byCode.TryGetValue(code, out var row) || !fineli.TryGetValue(fineliId, out var f))
            {
                check.Results.Add(new PairResult(label, code, fineliId, "(missing)", null, null, null, false, false));
                continue;
            }

            var available = f.CarbohydrateG;
            var difference = chocdf.TryGetValue(fineliId, out var cd) ? cd : available + f.FibreG;
            var ncpha = row["Cho_g"];
            check.Results.Add(new PairResult(label, code, fineliId, f.Name ?? "?", ncpha, available, difference, Near(ncpha, available), Near(ncpha, difference)));
        }

        var compared = check.Results.Count(r => r.Ncpha is not null && r.Available is not null);
        if (check.NearAvailable >= Needed)
        {
            check.Verdict = NcphaCarbMethod.Available;
            check.Reason = $"{check.NearAvailable} of {compared} pairs are within 10 % of Fineli CHOAVL (needed {Needed}): stored as available carbohydrate.";
        }
        else if (check.NearDifference >= Needed || (check.NearDifference > check.NearAvailable && check.NearDifference >= 10))
        {
            check.Verdict = NcphaCarbMethod.ByDifference;
            check.Reason = $"only {check.NearAvailable} of {compared} pairs match CHOAVL, but {check.NearDifference} match by-difference carbohydrate (CHOCDF): stored as CHO minus fibre.";
        }
        else
        {
            check.Verdict = NcphaCarbMethod.None;
            check.Reason = $"neither definition fits: {check.NearAvailable} pairs near CHOAVL, {check.NearDifference} near CHOCDF, of {compared} compared (needed {Needed}): carbohydrate stays null.";
        }

        return check;
    }

    private static bool Near(decimal? ncpha, decimal? reference)
    {
        if (ncpha is null || reference is null)
        {
            return false;
        }

        // 10 % of the reference, but never tighter than 1 g (the values are per 100 g and carry 1 g of rounding noise).
        return Math.Abs(ncpha.Value - reference.Value) <= Math.Max(Tolerance * reference.Value, 1m);
    }

    private static Dictionary<string, decimal> ReadChocdf(string folder, IReadOnlyList<string> ids)
    {
        var result = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var file = Path.Combine(folder, "component_value.csv");
        if (!File.Exists(file))
        {
            return result;
        }

        var wanted = new HashSet<string>(ids, StringComparer.Ordinal);
        using var reader = new StreamReader(file, System.Text.Encoding.Latin1);
        reader.ReadLine();
        while (reader.ReadLine() is { } line)
        {
            var cells = line.Split(';');
            if (cells.Length > 2 && cells[1] == "CHOCDF" && wanted.Contains(cells[0]) && cells[2].Length > 0)
            {
                result[cells[0]] = decimal.Parse(cells[2].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }

        return result;
    }

    public void Print(TextWriter log)
    {
        log.WriteLine("Carbohydrate method check (НЦОЗА CHO vs Fineli, per 100 g; within 10 % or 1 g):");
        log.WriteLine("  label | НЦОЗА code CHO | Fineli id (name) CHOAVL CHOCDF | near CHOAVL / near CHOCDF");
        foreach (var r in Results)
        {
            log.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  {r.Label} | {r.NcphaCode}: {r.Ncpha} | {r.FineliId} ({r.FineliName}): {r.Available:0.##} / {r.Difference:0.##} | {(r.NearAvailable ? "yes" : "no")} / {(r.NearDifference ? "yes" : "no")}"));
        }

        log.WriteLine($"Verdict: {Verdict} - {Reason}");
    }
}

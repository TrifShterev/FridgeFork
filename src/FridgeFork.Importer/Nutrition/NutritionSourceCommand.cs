using System.Globalization;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Nutrition;

/// <summary>import-nutrition-source and nutrition-report.</summary>
internal static class NutritionSourceCommand
{
    public static FridgeForkDbContext Open(string connectionString)
    {
        var options = new DbContextOptionsBuilder<FridgeForkDbContext>();
        options.UseFridgeForkSqlServer(connectionString);
        var db = new FridgeForkDbContext(options.Options);
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
        return db;
    }

    public static async Task<int> ImportAsync(
        string source, string path, string connectionString, bool dryRun, string carbMethodOption, string? fineliFullPath, TextWriter log, CancellationToken ct)
    {
        var inv = CultureInfo.InvariantCulture;
        path = Path.GetFullPath(path);
        await using var db = Open(connectionString);
        var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
        if (pending.Count > 0)
        {
            await Console.Error.WriteLineAsync($"The target database has pending migrations ({string.Join(", ", pending)}). Run 'dotnet ef database update' first.");
            return 2;
        }

        var now = DateTime.UtcNow;
        switch (source.ToLowerInvariant())
        {
            case "fineli":
            {
                if (!Directory.Exists(path))
                {
                    await Console.Error.WriteLineAsync($"Folder not found: {path}");
                    return 2;
                }

                var (foods, report) = FineliParser.Parse(path);
                log.WriteLine(string.Create(inv, $"Fineli: {report.Foods:N0} foods ({report.Foods - report.Dishes:N0} single foods, {report.Dishes:N0} dishes), {foods.Sum(f => f.Names.Count):N0} names, {foods.Sum(f => f.Portions.Count):N0} portions."));
                log.WriteLine(string.Create(inv, $"Energy check (recomputed with the EU factors vs ENERC/4.184): above 5 %: {report.EnergyAbove5:N0}; above 10 % (flagged): {report.EnergyAbove10:N0} ({(double)report.EnergyAbove10 / Math.Max(1, report.Foods):P2} of foods); energy not computable: {report.WithoutEnergy:N0}."));
                foreach (var line in report.Flagged.Take(25))
                {
                    log.WriteLine("  flagged: " + line);
                }

                if (report.Flagged.Count > 25)
                {
                    log.WriteLine($"  ... and {report.Flagged.Count - 25:N0} more flagged.");
                }

                var counts = await NutritionSourceUpserter.UpsertAsync(db, FineliParser.Source, foods, now, dryRun, ct);
                log.WriteLine(NutritionSourceUpserter.Describe(counts, dryRun));
                return 0;
            }

            case "ncpha":
            {
                if (!File.Exists(path))
                {
                    await Console.Error.WriteLineAsync($"File not found: {path}");
                    return 2;
                }

                var rows = NcphaTable.Read(path);
                var validation = NcphaValidator.Validate(rows);
                log.WriteLine($"НЦОЗА CSV: {rows.Count:N0} foods. Validation gates: {(validation.Passed ? "passed" : $"{validation.Failures.Count} open problem(s) (the CSV is imported as it is; fix them in the CSV and re-run)")}.");

                var check = await CarbMethodCheck.RunAsync(db, rows, fineliFullPath ?? DefaultFullPath(), ct);
                check.Print(log);
                var method = carbMethodOption.ToLowerInvariant() switch
                {
                    "auto" => check.Verdict,
                    "available" => NcphaCarbMethod.Available,
                    "difference" => NcphaCarbMethod.ByDifference,
                    "none" => NcphaCarbMethod.None,
                    _ => throw new ArgumentException("--carb-method must be auto, available, difference or none."),
                };
                if (!string.Equals(carbMethodOption, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    log.WriteLine($"Carbohydrate method forced by --carb-method: {method} (the check said {check.Verdict}).");
                }

                var (foods, report) = NcphaParser.Parse(rows, method);
                foreach (var note in report.Notes)
                {
                    log.WriteLine(note);
                }

                log.WriteLine(string.Create(inv, $"Energy not computable (carbohydrate unknown or empty cell): {report.WithoutEnergy:N0} of {report.Foods:N0}. Flagged (macronutrients above 100 g per 100 g): {report.EnergyAbove10:N0}."));
                foreach (var line in report.Flagged)
                {
                    log.WriteLine("  flagged: " + line);
                }

                var counts = await NutritionSourceUpserter.UpsertAsync(db, NcphaParser.Source, foods, now, dryRun, ct);
                log.WriteLine(NutritionSourceUpserter.Describe(counts, dryRun));
                return 0;
            }

            case "usda-sr" or "usda-foundation" or "usda-fndds":
            {
                var sr = source.Equals("usda-sr", StringComparison.OrdinalIgnoreCase);
                if (sr ? !Directory.Exists(path) : !File.Exists(path))
                {
                    await Console.Error.WriteLineAsync($"{(sr ? "Folder" : "File")} not found: {path}");
                    return 2;
                }

                var (info, foods, report) = source.ToLowerInvariant() switch
                {
                    "usda-sr" => await WithInfo(UsdaParser.SrSource, UsdaParser.ParseSrAsync(path, ct)),
                    "usda-foundation" => await WithInfo(UsdaParser.FoundationSource, UsdaParser.ParseFoundationAsync(path, ct)),
                    _ => await WithInfo(UsdaParser.FnddsSource, UsdaParser.ParseFnddsAsync(path, ct)),
                };

                log.WriteLine(string.Create(inv, $"{info.Code}: {report.Foods:N0} foods ({report.Foods - report.Dishes:N0} single foods, {report.Dishes:N0} dishes; {report.SkippedFoods:N0} without any nutrient value skipped), {foods.Sum(f => f.Names.Count):N0} names, {foods.Sum(f => f.Portions.Count):N0} portions ({report.SkippedPortions:N0} source portions not mappable, skipped)."));
                log.WriteLine(string.Create(inv, $"Energy check (recomputed with the EU factors vs the source kcal): above 5 %: {report.EnergyAbove5:N0}; above 10 % (flagged): {report.EnergyAbove10:N0} ({(double)report.EnergyAbove10 / Math.Max(1, report.Foods):P2} of foods); energy not computable: {report.WithoutEnergy:N0}."));
                foreach (var line in report.Flagged.Take(25))
                {
                    log.WriteLine("  flagged: " + line);
                }

                if (report.Flagged.Count > 25)
                {
                    log.WriteLine($"  ... and {report.Flagged.Count - 25:N0} more flagged.");
                }

                var counts = await NutritionSourceUpserter.UpsertAsync(db, info, foods, now, dryRun, ct);
                log.WriteLine(NutritionSourceUpserter.Describe(counts, dryRun));
                return 0;
            }

            default:
                await Console.Error.WriteLineAsync($"Unknown source '{source}'. Supported: fineli, ncpha, usda-sr, usda-foundation, usda-fndds.");
                return 2;
        }
    }

    private static async Task<(NutritionSourceInfo Info, List<ParsedFood> Foods, ParseReport Report)> WithInfo(
        NutritionSourceInfo info, Task<(List<ParsedFood> Foods, ParseReport Report)> parse)
    {
        var (foods, report) = await parse;
        return (info, foods, report);
    }

    private static string DefaultFullPath() =>
        Path.Combine(ImporterSettings.RepositoryRoot(), ".local", "nutrition-sources", "fineli-rel20", "full74");

    public static async Task<int> ReportAsync(string connectionString, TextWriter log, CancellationToken ct)
    {
        await using var db = Open(connectionString);
        var sources = await db.NutritionSources.AsNoTracking().OrderBy(s => s.Id).ToListAsync(ct);
        if (sources.Count == 0)
        {
            log.WriteLine("No nutrition source is loaded yet. Run import-nutrition-source.");
            return 0;
        }

        foreach (var source in sources)
        {
            var foods = db.FoodNutrition.AsNoTracking().Where(f => f.SourceId == source.Id);
            var total = await foods.CountAsync(ct);
            var dishes = await foods.CountAsync(f => f.IsDish, ct);
            var retired = await foods.CountAsync(f => f.IsRetired, ct);
            var flagged = await foods.CountAsync(f => f.IsEnergyFlagged, ct);
            var noEnergy = await foods.CountAsync(f => f.EnergyKcal == null, ct);
            var noSugars = await foods.CountAsync(f => f.SugarsG == null, ct);
            var noCarbs = await foods.CountAsync(f => f.CarbohydrateG == null, ct);
            var names = await db.FoodNutritionNames.AsNoTracking().Where(n => foods.Any(f => f.Id == n.FoodNutritionId)).GroupBy(n => n.Lang).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
            var portions = await db.FoodPortions.AsNoTracking().Where(p => foods.Any(f => f.Id == p.FoodNutritionId)).GroupBy(p => p.Unit).Select(g => new { g.Key, Count = g.Count() }).OrderBy(g => g.Key).ToListAsync(ct);

            log.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[{source.Code}] {source.Name}, release {source.ReleaseLabel}, imported {source.ImportedAt:yyyy-MM-dd HH:mm} UTC"));
            log.WriteLine($"  attribution: {source.AttributionText}; licence: {source.Licence}");
            log.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  foods {total:N0} (dishes {dishes:N0}, retired {retired:N0}); energy flagged {flagged:N0}; without energy {noEnergy:N0}, without carbohydrate {noCarbs:N0}, without sugars {noSugars:N0}"));
            log.WriteLine("  names: " + (names.Count == 0 ? "none" : string.Join(", ", names.Select(n => $"{n.Key} {n.Count:N0}"))));
            log.WriteLine("  portions per unit: " + (portions.Count == 0 ? "none" : string.Join(", ", portions.Select(p => $"{(p.Key == null ? "none" : p.Key.ToString())} {p.Count:N0}"))));
        }

        var profiles = await db.ProductNutritionProfiles.CountAsync(ct);
        var unitWeights = await db.ProductUnitWeights.CountAsync(ct);
        var recipeRows = await db.RecipeNutrition.CountAsync(ct);
        log.WriteLine($"Profiles: {profiles:N0}; unit weights: {unitWeights:N0}; recipe nutrition rows: {recipeRows:N0}.");
        await NutritionMatchReport.PrintAsync(db, log, ct);
        return 0;
    }
}

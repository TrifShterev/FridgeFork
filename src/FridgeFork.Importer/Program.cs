using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using FridgeFork.Importer;
using FridgeFork.Importer.Inventory;
using FridgeFork.Importer.Loading;
using FridgeFork.Importer.Mapping;
using FridgeFork.Importer.Source;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

// FridgeFork.Importer: one-time import of the Bulgarian source catalogue.
//   inventory  describe the restored MoiteRecepti database  -> db/inventory/report.md
//   map        map the whole source in memory (dry run)      -> db/inventory/map-report.md
//   load       upsert the mapped catalogue into a FridgeFork database, idempotent by ExternalId
// classify and translate arrive in Wave 1.3 (ai-integration's ICatalogueClassifier / ITranslationService).

Console.OutputEncoding = Encoding.UTF8;
var inv = CultureInfo.InvariantCulture;

var root = new RootCommand("FridgeFork catalogue importer (MoiteRecepti -> FridgeFork).");

// ------------------------------------------------------------------ inventory
var inventoryOutput = new Option<string>("--output")
{
    Description = "Report path. Default: db/inventory/report.md under the repository root.",
};
var inventory = new Command("inventory", "Describe the source database: tables, columns, counts, quantity samples, categories.");
inventory.Options.Add(inventoryOutput);
inventory.SetAction(async (parse, cancellationToken) =>
{
    var settings = ImporterSettings.Load();
    var output = parse.GetValue(inventoryOutput) ?? Path.Combine(ImporterSettings.RepositoryRoot(), "db", "inventory", "report.md");
    return await InventoryCommand.RunAsync(settings.SourceConnectionString, output, cancellationToken);
});
root.Subcommands.Add(inventory);

// ------------------------------------------------------------------ map
var mapReport = new Option<string>("--report")
{
    Description = "Dry-run report path. Default: db/inventory/map-report.md under the repository root.",
};
var map = new Command("map", "Map the whole source in memory and report statistics. Writes nothing to a database.");
map.Options.Add(mapReport);
map.SetAction(async (parse, cancellationToken) =>
{
    var settings = ImporterSettings.Load();
    var catalogue = await ReadAndMapAsync(settings.SourceConnectionString, cancellationToken);

    var path = Path.GetFullPath(parse.GetValue(mapReport) ?? Path.Combine(ImporterSettings.RepositoryRoot(), "db", "inventory", "map-report.md"));
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    await File.WriteAllTextAsync(path, MapReport.Build(catalogue), new UTF8Encoding(false), cancellationToken);

    MapReport.PrintSummary(catalogue, Console.Out);
    Console.WriteLine($"Report written to {path}");
    return 0;
});
root.Subcommands.Add(map);

// ------------------------------------------------------------------ load
var target = new Option<string>("--target")
{
    Description = "Target connection string. Default: ConnectionStrings:Target (appsettings, user-secrets, FRIDGEFORK_ env).",
};
var filter = new Option<ImportFilterKind>("--filter")
{
    Description = "Which recipes to load: All, Quality or Menu (see db/inventory/map-report.md).",
    DefaultValueFactory = _ => ImportFilterKind.Quality,
};
var limit = new Option<int?>("--limit")
{
    Description = "Load only the first N kept recipes (by source id), for smoke tests.",
};
var dryRun = new Option<bool>("--dry-run")
{
    Description = "Map and filter, print what would be loaded, and write nothing.",
};
var load = new Command("load", "Upsert the mapped catalogue into a FridgeFork database (idempotent: keyed by ExternalId).");
load.Options.Add(target);
load.Options.Add(filter);
load.Options.Add(limit);
load.Options.Add(dryRun);
load.SetAction(async (parse, cancellationToken) =>
{
    var settings = ImporterSettings.Load();
    var catalogue = await ReadAndMapAsync(settings.SourceConnectionString, cancellationToken);

    var chosen = parse.GetValue(filter);
    IEnumerable<MappedRecipe> selected = catalogue.Recipes.Where(r => ImportFilter.Keeps(r, chosen)).OrderBy(r => r.SourceId);
    if (parse.GetValue(limit) is { } max)
    {
        selected = selected.Take(max);
    }

    var recipes = selected.ToList();
    Console.WriteLine(string.Create(inv, $"Filter {chosen}: {recipes.Count:N0} of {catalogue.Recipes.Count:N0} recipes selected."));

    if (parse.GetValue(dryRun))
    {
        var keys = recipes.SelectMany(r => r.Ingredients).Select(i => i.ProductKey).Distinct(StringComparer.Ordinal).Count();
        Console.WriteLine(string.Create(inv, $"Dry run: would upsert {keys:N0} products, {recipes.Count:N0} recipes, {recipes.Sum(r => r.Ingredients.Count):N0} ingredient lines, {recipes.Sum(r => r.StepsBg.Count):N0} steps."));
        return 0;
    }

    var connectionString = parse.GetValue(target) ?? settings.TargetConnectionString;
    var options = new DbContextOptionsBuilder<FridgeForkDbContext>();
    options.UseFridgeForkSqlServer(connectionString);
    await using var db = new FridgeForkDbContext(options.Options);
    db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));

    var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
    if (pending.Count > 0)
    {
        await Console.Error.WriteLineAsync($"The target database has pending migrations ({string.Join(", ", pending)}). Run 'dotnet ef database update' first.");
        return 2;
    }

    var stopwatch = Stopwatch.StartNew();
    var result = await new CatalogueLoader(db, Console.Out).LoadAsync(catalogue.Products, recipes, cancellationToken);
    Console.WriteLine(string.Create(inv, $"Products: {result.ProductsInserted:N0} inserted, {result.ProductsUpdated:N0} updated, {result.ProductsUnchanged:N0} unchanged."));
    Console.WriteLine(string.Create(inv, $"Recipes:  {result.RecipesInserted:N0} inserted, {result.RecipesUpdated:N0} updated, {result.RecipesFrozen:N0} frozen (translated, structure kept), {result.RecipesUnchanged:N0} unchanged."));
    Console.WriteLine(string.Create(inv, $"Done in {stopwatch.Elapsed:mm\\:ss}."));
    return 0;
});
root.Subcommands.Add(load);

// ------------------------------------------------------------------ parse-quantity (diagnostics)
var samples = new Argument<string[]>("text") { Description = "Quantity strings to parse.", Arity = ArgumentArity.OneOrMore };
var parseQuantity = new Command("parse-quantity", "Show how quantity strings parse (diagnostics; no database).");
parseQuantity.Arguments.Add(samples);
parseQuantity.SetAction(parse =>
{
    var parser = new FridgeFork.Importer.Parsing.BulgarianQuantityParser();
    foreach (var sample in parse.GetValue(samples) ?? [])
    {
        var result = parser.Parse(sample);
        Console.WriteLine(string.Create(inv,
            $"{sample,-28} -> {result.Kind,-12} amount={result.Quantity.Amount?.ToString(inv) ?? "-"} max={result.Quantity.AmountMax?.ToString(inv) ?? "-"} unit={result.Quantity.Unit} optional={result.IsOptional} note={result.Note ?? "-"}"));
    }

    return 0;
});
root.Subcommands.Add(parseQuantity);

return await root.Parse(args).InvokeAsync();

static async Task<MappedCatalogue> ReadAndMapAsync(string sourceConnectionString, CancellationToken cancellationToken)
{
    var stopwatch = Stopwatch.StartNew();
    var source = await new SourceReader(sourceConnectionString).ReadAllAsync(cancellationToken);
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"Read {source.Recipes.Count:N0} recipes, {source.RecipeIngredients.Count:N0} ingredient lines, {source.Ingredients.Count:N0} names, {source.Categories.Count:N0} categories in {stopwatch.Elapsed.TotalSeconds:F1}s."));

    var catalogue = new CatalogueMapper().Map(source);
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Mapped in {stopwatch.Elapsed.TotalSeconds:F1}s."));
    return catalogue;
}

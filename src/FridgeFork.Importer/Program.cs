using System.CommandLine;
using System.Globalization;
using System.Text;
using FridgeFork.Importer;
using FridgeFork.Importer.Inventory;
using FridgeFork.Importer.Mapping;
using FridgeFork.Importer.Pipeline;

// FridgeFork.Importer: one-time import of the Bulgarian source catalogue into a curated launch set.
//   inventory       describe the restored MoiteRecepti database          -> db/inventory/report.md
//   map             map the whole source in memory (dry run)             -> db/inventory/map-report.md
//   classify        AI course/cuisine/difficulty for the Quality pool, category/staple for its products
//   select          pick ~2,000 recipes, balanced by course x cuisine    -> db/inventory/selection-report.md
//   rewrite         rewrite the selected recipes in new Bulgarian wording (original text is never stored)
//   translate       EN and FI drafts from the rewritten text, plus product names
//   load            upsert complete recipes into FridgeFork, idempotent by ExternalId
//   status          progress, failures, unmapped ingredients
//   purge-original  remove rows left by the first (original-text) loader
// Pipeline state lives in .local/importer/ (JSON lines, resumable). Every AI stage stops cleanly on a provider error
// and resumes on the next run. Ai:Provider defaults to Fake (no real calls).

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
    var catalogue = await CatalogueSource.ReadAndMapAsync(settings.SourceConnectionString, cancellationToken);

    var path = Path.GetFullPath(parse.GetValue(mapReport) ?? Path.Combine(ImporterSettings.RepositoryRoot(), "db", "inventory", "map-report.md"));
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    await File.WriteAllTextAsync(path, MapReport.Build(catalogue), new UTF8Encoding(false), cancellationToken);

    MapReport.PrintSummary(catalogue, Console.Out);
    Console.WriteLine($"Report written to {path}");
    return 0;
});
root.Subcommands.Add(map);

// ------------------------------------------------------------------ pipeline verbs
Option<int?> NewLimit() => new("--limit") { Description = "Process only the first N items of this stage (smoke runs)." };
Option<bool> NewReset() => new("--reset-failures") { Description = "Give the retryable failures of this stage fresh attempts (max 3 per key)." };

// classify
var poolSize = new Option<int>("--pool-size")
{
    Description = "Classify a stable pseudo-random sample of this many Quality dishes (0 = the whole Quality pool).",
    DefaultValueFactory = _ => 12000,
};
var classifyLimit = NewLimit();
var classifyReset = NewReset();
var classify = new Command("classify", "AI-suggest course, cuisine and difficulty for the Quality pool (title + ingredient names only), and category + pantry staple for its products.");
classify.Options.Add(poolSize);
classify.Options.Add(classifyLimit);
classify.Options.Add(classifyReset);
classify.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ClassifyAsync(parse.GetValue(poolSize), parse.GetValue(classifyLimit), parse.GetValue(classifyReset), ct));
root.Subcommands.Add(classify);

// select
var count = new Option<int>("--count") { Description = "How many recipes to select.", DefaultValueFactory = _ => 2000 };
var topUp = new Option<bool>("--top-up") { Description = "Keep the previous selection, drop recipes whose rewrite or translation failed for good, and fill up to --count from the pool." };
var selectReport = new Option<string>("--report") { Description = "Selection report path. Default: db/inventory/selection-report.md." };
var select = new Command("select", "Pick the launch set: balanced across course x cuisine, weighted toward common products. Deterministic.");
select.Options.Add(count);
select.Options.Add(topUp);
select.Options.Add(selectReport);
select.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).SelectAsync(parse.GetValue(count), parse.GetValue(topUp), parse.GetValue(selectReport), ct));
root.Subcommands.Add(select);

// rewrite
var rewriteLimit = NewLimit();
var rewriteReset = NewReset();
var rewrite = new Command("rewrite", "Rewrite the selected recipes in new Bulgarian wording (the original text is never stored).");
rewrite.Options.Add(rewriteLimit);
rewrite.Options.Add(rewriteReset);
rewrite.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).RewriteAsync(parse.GetValue(rewriteLimit), parse.GetValue(rewriteReset), ct));
root.Subcommands.Add(rewrite);

// translate
var translateLimit = NewLimit();
var translateReset = NewReset();
var translate = new Command("translate", "Translate the rewritten recipes (BG source) and their product names to EN and FI drafts.");
translate.Options.Add(translateLimit);
translate.Options.Add(translateReset);
translate.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).TranslateAsync(parse.GetValue(translateLimit), parse.GetValue(translateReset), ct));
root.Subcommands.Add(translate);

// load
var target = new Option<string>("--target")
{
    Description = "Target connection string. Default: ConnectionStrings:Target (appsettings, user-secrets, FRIDGEFORK_ env).",
};
var loadLimit = NewLimit();
var dryRun = new Option<bool>("--dry-run")
{
    Description = "Join the staged results, print what would be loaded, and write nothing.",
};
var load = new Command("load", "Upsert the selected, rewritten and translated recipes into a FridgeFork database (idempotent: keyed by ExternalId). Never writes original source text.");
load.Options.Add(target);
load.Options.Add(loadLimit);
load.Options.Add(dryRun);
load.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).LoadAsync(parse.GetValue(target), parse.GetValue(loadLimit), parse.GetValue(dryRun), ct));
root.Subcommands.Add(load);

// status
var statusReport = new Option<string>("--report") { Description = "Also write the status as markdown to this path (counts only)." };
var status = new Command("status", "Show progress per stage, failures, and the unmapped-ingredient count (Gate 1).");
status.Options.Add(statusReport);
status.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).StatusAsync(parse.GetValue(statusReport), ct));
root.Subcommands.Add(status);

// purge-original
var purgeTarget = new Option<string>("--target") { Description = "Target connection string. Default: ConnectionStrings:Target." };
var confirm = new Option<bool>("--confirm") { Description = "Actually delete. Without it, only counts." };
var purge = new Command("purge-original", "Remove catalogue recipes that hold original source text (rows from the first loader, without the 'r1:' stamp).");
purge.Options.Add(purgeTarget);
purge.Options.Add(confirm);
purge.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).PurgeOriginalAsync(parse.GetValue(purgeTarget), parse.GetValue(confirm), ct));
root.Subcommands.Add(purge);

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

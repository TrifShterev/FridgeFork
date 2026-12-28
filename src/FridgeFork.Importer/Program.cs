using System.CommandLine;
using System.Globalization;
using System.Text;
using FridgeFork.Importer;
using FridgeFork.Importer.Copy;
using FridgeFork.Importer.Csv;
using FridgeFork.Importer.Inventory;
using FridgeFork.Importer.Mapping;
using FridgeFork.Importer.Nutrition;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Seeding;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

// FridgeFork.Importer: one-time import of the Bulgarian source catalogue into a curated launch set.
//   inventory       describe the restored MoiteRecepti database          -> db/inventory/report.md
//   map             map the whole source in memory (dry run)             -> db/inventory/map-report.md
//   classify        AI course/cuisine/difficulty for the Quality pool, category/staple for its products
//   classify-diets  AI diet traits for products and Mediterranean flag for recipes, in the FridgeFork DB (--all to redo Suggested)
//   select          pick ~2,000 recipes, balanced by course x cuisine    -> db/inventory/selection-report.md
//   translate       EN and FI drafts from the original BG text of the selected recipes, plus product names
//   load            upsert complete recipes into FridgeFork (original BG text as Source + SourceUrl), idempotent by ExternalId
//   import-ids      targeted import of named source recipe ids (classify, optional --cuisine override, translate, load)
//   import-csv      English recipe CSV (Kaggle "Food Ingredients and Recipe Dataset with Images", CC BY-SA 3.0) + photos: structure, products, BG/FI drafts, load (EN = Source), photos; resumable in .local/importer/csv/
//   rematch-csv-lines  re-resolve Kaggle (epi:*) ingredient lines against current EN product names; moves stale ones with --apply (dry run by default)
//   seed            idempotent e2e test data (--profile e2e): recipes, products, test admin + user
//   create-admin    create or promote an Admin/SuperAdmin (--role), or rename an account (--rename-from); password from stdin or a prompt
//   draft-shop-hints  AI Draft shop search terms + typical packs for top products [--lang fi] [--top 500] [--only-missing]
//   export-shop-hints / import-shop-hints  carry Reviewed shop terms, packs and corrected product names between databases via db/catalogue/shop-hints.json
//   draft-allergens  AI Suggested EU allergens for top products [--top 1000] [--only-missing] [--batch]
//   export-allergens / import-allergens  carry Confirmed product allergens between databases via db/catalogue/allergens.json (conflicts are reported, never overwritten)
//   extract-ncpha / import-nutrition-source / nutrition-report  nutrition reference data (Fineli, НЦОЗА): docs/nutrition-plan.md
//   match-nutrition / derive-unit-weights / export-nutrition-mappings / import-nutrition-mappings  product nutrition mapping (plan M2-M4)
//   export-nutrition-reviews / import-nutrition-reviews  carry Admin-accepted recipe nutrition reviews between databases via db/catalogue/nutrition-reviews.json
//   apply-label-consensus  dish types and yield groups agreed by two models (final-weight plan E2); no AI
//   copy-catalogue  copy the reviewed catalogue into an empty, migrated database (target: env var FRIDGEFORK_CopyCatalogue__Target); no personal data, no photos; [--dry-run] [--resume]
//   status        progress, failures, unmapped ingredients
// Pipeline state lives in .local/importer/ (JSON lines, resumable; open translate batches in translate-batches.json).
// Every AI stage stops cleanly on a provider error and resumes on the next run; translate exits 0 while batches are pending. Ai:Provider defaults to Fake (no real calls).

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
var topUp = new Option<bool>("--top-up") { Description = "Keep the previous selection, drop recipes whose translation failed for good, and fill up to --count from the pool." };
var selectReport = new Option<string>("--report") { Description = "Selection report path. Default: db/inventory/selection-report.md." };
var select = new Command("select", "Pick the launch set: balanced across course x cuisine, weighted toward common products. Deterministic.");
select.Options.Add(count);
select.Options.Add(topUp);
select.Options.Add(selectReport);
select.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).SelectAsync(parse.GetValue(count), parse.GetValue(topUp), parse.GetValue(selectReport), ct));
root.Subcommands.Add(select);

// translate
var translateLimit = NewLimit();
var translateReset = NewReset();
var translateInstant = new Option<bool>("--instant") { Description = "Use the synchronous (one request at a time) path instead of the resumable provider batch flow." };
var translate = new Command("translate", "Translate the selected recipes (original BG text, read from the source) and their product names to EN and FI drafts. Default: resumable provider batches (submit, poll, collect; re-run later while batches are pending).");
translate.Options.Add(translateLimit);
translate.Options.Add(translateReset);
translate.Options.Add(translateInstant);
translate.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).TranslateAsync(parse.GetValue(translateLimit), parse.GetValue(translateReset), parse.GetValue(translateInstant), ct));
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
var load = new Command("load", "Upsert the selected and translated recipes into a FridgeFork database (idempotent: keyed by ExternalId). Writes the original BG title and steps as the Source translation, plus SourceUrl; no photos. Replaces BG text that differs from the source.");
load.Options.Add(target);
load.Options.Add(loadLimit);
load.Options.Add(dryRun);
var loadDiets = new Option<bool>("--classify-diets") { Description = "After loading, run the diet classification stage for rows that still lack it (AI calls; off by default)." };
load.Options.Add(loadDiets);
load.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).LoadAsync(parse.GetValue(target), parse.GetValue(loadLimit), parse.GetValue(dryRun), parse.GetValue(loadDiets), ct));
root.Subcommands.Add(load);

// import-ids
var idsOption = new Option<string[]>("--ids") { Description = "Source recipe ids (Recipes.Id), comma or space separated.", Required = true, AllowMultipleArgumentsPerToken = true };
var idsCuisine = new Option<string>("--cuisine") { Description = "Force this cuisine (e.g. Nordic) instead of the AI's, for the named recipes. Default: keep the AI cuisine." };
var idsTarget = new Option<string>("--target") { Description = "Target connection string. Default: ConnectionStrings:Target." };
var idsDryRun = new Option<bool>("--dry-run") { Description = "Resolve the ids and report; make no AI call and write nothing to a database." };
var idsReset = NewReset();
var idsDiets = new Option<bool>("--classify-diets") { Description = "After loading, run the diet classification stage for rows that still lack it (AI calls; off by default)." };
var importIds = new Command("import-ids", "Bring the named source recipes through classify (if needed), cuisine override (--cuisine), instant EN/FI translation and load in one run, plus the products they need. Staged results are reused (append only); idempotent by ExternalId. Recipes already loaded are updated in place (frozen if reviewed). The ids are added to the selection file.");
foreach (var option in new Option[] { idsOption, idsCuisine, idsTarget, idsDryRun, idsReset, idsDiets })
{
    importIds.Options.Add(option);
}

importIds.SetAction(async (parse, ct) =>
{
    IReadOnlyList<string> ids;
    try
    {
        ids = TargetedImport.ParseIds(parse.GetValue(idsOption));
    }
    catch (ArgumentException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 2;
    }

    return await new PipelineRunner(ImporterSettings.Load()).ImportIdsAsync(
        ids, parse.GetValue(idsCuisine), parse.GetValue(idsTarget), parse.GetValue(idsDryRun), parse.GetValue(idsReset), parse.GetValue(idsDiets), ct);
});
root.Subcommands.Add(importIds);

// import-csv
var csvPath = new Option<string>("--csv") { Description = "The English recipe CSV. Default: DataInit/Recipes and pictures/Food Ingredients and Recipe Dataset with Image Name Mapping.csv." };
var csvImages = new Option<string>("--images") { Description = "Folder of the photos (<Image_Name>.jpg). Default: DataInit/Recipes and pictures/Food Images/Food Images." };
var csvCount = new Option<int>("--count") { Description = "How many CSV rows to take from the top of the file.", DefaultValueFactory = _ => 2000 };
var csvLimit = NewLimit();
var csvTarget = new Option<string>("--target") { Description = "Target connection string. Default: ConnectionStrings:Target." };
var csvDryRun = new Option<bool>("--dry-run") { Description = "Read the CSV, join the staged results and the existing products, print what would be loaded. No AI call, nothing written." };
var csvReset = NewReset();
var csvSkipPhotos = new Option<bool>("--skip-photos") { Description = "Do not store the recipe photos." };
var csvParallel = new Option<int>("--parallel") { Description = "How many AI batches run at the same time in each AI stage (1-256). The process-wide request gate (Ai:OpenRouter:RequestsPerMinute) still paces how fast calls start.", DefaultValueFactory = _ => 8 };
var csvStructureBatch = new Option<int>("--structure-batch") { Description = "Recipes per structuring call (1-25). Smaller batches mean smaller outputs and fewer truncations.", DefaultValueFactory = _ => 5 };
var csvTranslateBatch = new Option<int>("--translate-batch") { Description = "Recipes per recipe-translation call (1-50). Product classification and translation use their own (large) default batches.", DefaultValueFactory = _ => 10 };
var importCsv = new Command("import-csv", "Import the English recipe CSV (Kaggle Food Ingredients and Recipe Dataset with Images, CC BY-SA 3.0) with its photos: structure (AI), match/create products, translate to BG and FI drafts (AI), load with EN as Source, store photos. Resumable (state in .local/importer/csv/) and idempotent by ExternalId 'epi:<row index>'. AI stages run --parallel batches at once.");
foreach (var option in new Option[] { csvPath, csvImages, csvCount, csvLimit, csvTarget, csvDryRun, csvReset, csvSkipPhotos, csvParallel, csvStructureBatch, csvTranslateBatch })
{
    importCsv.Options.Add(option);
}

importCsv.SetAction(async (parse, ct) =>
{
    var maxParallel = parse.GetValue(csvParallel);
    var structureBatch = parse.GetValue(csvStructureBatch);
    var translateBatch = parse.GetValue(csvTranslateBatch);
    if (maxParallel is < 1 or > 256|| structureBatch is < 1 or > 25 || translateBatch is < 1 or > 50)
    {
        Console.Error.WriteLine("--parallel must be 1-256, --structure-batch 1-25 and --translate-batch 1-50.");
        return 2;
    }

    var settings = ImporterSettings.Load();
    var data = Path.Combine(ImporterSettings.RepositoryRoot(), "DataInit", "Recipes and pictures");
    var csvOptions = new CsvImportOptions(
        Path.GetFullPath(parse.GetValue(csvPath) ?? Path.Combine(data, "Food Ingredients and Recipe Dataset with Image Name Mapping.csv")),
        Path.GetFullPath(parse.GetValue(csvImages) ?? Path.Combine(data, "Food Images", "Food Images")),
        parse.GetValue(csvCount),
        parse.GetValue(csvLimit),
        parse.GetValue(csvTarget),
        parse.GetValue(csvDryRun),
        parse.GetValue(csvReset),
        parse.GetValue(csvSkipPhotos),
        maxParallel,
        structureBatch,
        translateBatch);
    return await new CsvImportRunner(settings).RunAsync(csvOptions, ct);
});
root.Subcommands.Add(importCsv);

// rematch-csv-lines
var rmTarget = new Option<string>("--target") { Description = "Target connection string. Default: ConnectionStrings:Target." };
var rmApply = new Option<bool>("--apply") { Description = "Move the stale lines (and bump Recipes.UpdatedAt). Without it the verb is a dry run." };
var rmOnly = new Option<string>("--only") { Description = "Comma-separated product ExternalIds (the line's current product): only their lines are moved, other groups are just reported." };
var rmDry = new Option<bool>("--dry-run") { Description = "Report only, write nothing (the default; wins over --apply)." };
var rematchCsvLines = new Command("rematch-csv-lines", "Re-resolve the ingredient lines of Kaggle (epi:*) recipes against the current catalogue EN names/synonyms (same rules as import-csv) and move lines still attached to a product that no longer matches their source name. Dry run unless --apply; skips admin-edited recipes and unresolved names; writes .local/importer/rematch-csv-lines-report.csv. No AI. Run calc-nutrition --all afterwards.");
rematchCsvLines.Options.Add(rmTarget);
rematchCsvLines.Options.Add(rmApply);
rematchCsvLines.Options.Add(rmOnly);
rematchCsvLines.Options.Add(rmDry);
rematchCsvLines.SetAction(async (parse, ct) =>
{
    var settings = ImporterSettings.Load();
    var builder = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<FridgeFork.Infrastructure.Persistence.FridgeForkDbContext>();
    builder.UseFridgeForkSqlServer(parse.GetValue(rmTarget) ?? settings.TargetConnectionString);
    await using var db = new FridgeFork.Infrastructure.Persistence.FridgeForkDbContext(builder.Options);
    db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
    if ((await db.Database.GetPendingMigrationsAsync(ct)).Any())
    {
        Console.Error.WriteLine("The target database has pending migrations. Run 'dotnet ef database update' first.");
        return 2;
    }

    var apply = parse.GetValue(rmApply) && !parse.GetValue(rmDry);
    return await RematchCsvLinesCommand.RunAsync(db, Path.Combine(settings.StagingDirectory, "csv"), settings.StagingDirectory, apply, (parse.GetValue(rmOnly) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal), Console.Out, ct);
});
root.Subcommands.Add(rematchCsvLines);

// classify-diets
var dietsTarget = new Option<string>("--target") { Description = "Target connection string. Default: ConnectionStrings:Target." };
var dietsAll = new Option<bool>("--all") { Description = "Re-classify every Suggested row too (Confirmed rows are never touched)." };
var dietsLimit = NewLimit();
var dietsReset = NewReset();
var dietsOnly = new Option<string>("--only") { Description = "Classify only 'products' or only 'recipes' (default: both)." };
var classifyDiets = new Command("classify-diets", "AI-suggest diet traits for the products used by loaded recipes and the Mediterranean flag for recipes, read from and written to the FridgeFork database (Suggested, never over Confirmed; recipes track their own DietStatus, independent of course/cuisine review). Use --only products|recipes to run one half. Resumable and idempotent.");
foreach (var option in new Option[] { dietsTarget, dietsAll, dietsLimit, dietsReset, dietsOnly })
{
    classifyDiets.Options.Add(option);
}

classifyDiets.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ClassifyDietsAsync(parse.GetValue(dietsTarget), parse.GetValue(dietsAll), parse.GetValue(dietsLimit), parse.GetValue(dietsReset), parse.GetValue(dietsOnly), ct));
root.Subcommands.Add(classifyDiets);

// draft-shop-hints
var hintsTarget = new Option<string>("--target") { Description = "Target connection string. Default: ConnectionStrings:Target." };
var hintsLang = new Option<string[]>("--lang") { Description = "Target language(s): fi, en, bg (repeat or comma-separate). Default: fi.", DefaultValueFactory = _ => ["fi"], AllowMultipleArgumentsPerToken = true };
var hintsTop = new Option<int>("--top") { Description = "How many products (most used on shopping lists, then in recipes).", DefaultValueFactory = _ => 500 };
var hintsOnlyMissing = new Option<bool>("--only-missing") { Description = "Skip products that already have a term in the target language (any status)." };
var draftShopHints = new Command("draft-shop-hints", "AI-draft web-shop search terms and typical packs for the top products (Draft only, never over Reviewed). Resumable: re-run while the batch is pending.");
foreach (var option in new Option[] { hintsTarget, hintsLang, hintsTop, hintsOnlyMissing })
{
    draftShopHints.Options.Add(option);
}

draftShopHints.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).DraftShopHintsAsync(parse.GetValue(hintsTarget), parse.GetValue(hintsLang)!, parse.GetValue(hintsTop), parse.GetValue(hintsOnlyMissing), ct));
root.Subcommands.Add(draftShopHints);

// export-shop-hints / import-shop-hints
var shTarget = new Option<string>("--target") { Description = "Target connection string. Default: ConnectionStrings:Target." };
var shOut = new Option<string>("--out") { Description = "Output file. Default: db/catalogue/shop-hints.json under the repository root." };
var exportShopHints = new Command("export-shop-hints", "Write the reviewed shop hints of the target database to a deterministic JSON file keyed by Product.ExternalId. "
    + "Included: products with a Reviewed term or Reviewed pack, or with names edited by an admin (audit products.names-updated); for those, every name with status Reviewed or Source, Reviewed terms and Reviewed packs only (Draft never exported). Products without ExternalId are skipped and counted.");
exportShopHints.Options.Add(shTarget);
exportShopHints.Options.Add(shOut);
exportShopHints.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ExportShopHintsAsync(parse.GetValue(shTarget), parse.GetValue(shOut), ct));
root.Subcommands.Add(exportShopHints);

var shIn = new Option<string>("--in") { Description = "Input file. Default: db/catalogue/shop-hints.json under the repository root." };
var shDry = new Option<bool>("--dry-run") { Description = "Print the summary and write nothing." };
var importShopHints = new Command("import-shop-hints", "Apply a shop-hints file to the target database (idempotent). Products match by ExternalId (unknown ones are reported, never created). Names overwrite when different (Source stays Source, else Reviewed; synonyms kept; a missing translation row is created Reviewed). Terms and packs are set Reviewed; values absent from the file are never touched. Writes no AuditLog rows.");
importShopHints.Options.Add(shTarget);
importShopHints.Options.Add(shIn);
importShopHints.Options.Add(shDry);
importShopHints.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ImportShopHintsAsync(parse.GetValue(shTarget), parse.GetValue(shIn), parse.GetValue(shDry), ct));
root.Subcommands.Add(importShopHints);

// draft-allergens / export-allergens / import-allergens
var alTarget = new Option<string>("--target") { Description = "Target connection string. Default: ConnectionStrings:Target." };
var alTop = new Option<int>("--top") { Description = "How many products (most used in recipes first).", DefaultValueFactory = _ => 1000 };
var alOnlyMissing = new Option<bool>("--only-missing") { Description = "Only products whose allergens are Unclassified (skip earlier Suggested drafts too)." };
var alBatch = new Option<bool>("--batch") { Description = "Use the provider batch API. The batch id is kept in .local/importer/allergens-batch.json; re-run to poll and store." };
var draftAllergens = new Command("draft-allergens", "AI-draft the EU Annex II allergens of the most used products (Suggested with confidence and reason; Confirmed is never touched). Active products only.");
foreach (var option in new Option[] { alTarget, alTop, alOnlyMissing, alBatch })
{
    draftAllergens.Options.Add(option);
}

draftAllergens.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).DraftAllergensAsync(parse.GetValue(alTarget), parse.GetValue(alTop), parse.GetValue(alOnlyMissing), parse.GetValue(alBatch), ct));
root.Subcommands.Add(draftAllergens);

var alOut = new Option<string>("--out") { Description = "Output file. Default: db/catalogue/allergens.json under the repository root." };
var exportAllergens = new Command("export-allergens", "Write the Confirmed allergens of the target database to a deterministic JSON file keyed by Product.ExternalId (no reviewer ids). Products without ExternalId are skipped and counted.");
exportAllergens.Options.Add(alTarget);
exportAllergens.Options.Add(alOut);
exportAllergens.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ExportAllergensAsync(parse.GetValue(alTarget), parse.GetValue(alOut), ct));
root.Subcommands.Add(exportAllergens);

var alIn = new Option<string>("--in") { Description = "Input file. Default: db/catalogue/allergens.json under the repository root." };
var alDry = new Option<bool>("--dry-run") { Description = "Print the plan and write nothing." };
var importAllergens = new Command("import-allergens", "Apply a reviewed allergens file (idempotent). Products match by ExternalId (unknown ones are reported, never created). A product already Confirmed with different allergens is a conflict and is not overwritten. Writes no AuditLog rows.");
importAllergens.Options.Add(alTarget);
importAllergens.Options.Add(alIn);
importAllergens.Options.Add(alDry);
importAllergens.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ImportAllergensAsync(parse.GetValue(alTarget), parse.GetValue(alIn), parse.GetValue(alDry), ct));
root.Subcommands.Add(importAllergens);

// copy-catalogue
var ccDry = new Option<bool>("--dry-run") { Description = "Run every check and print the counts; write nothing." };
var ccResume = new Option<bool>("--resume") { Description = "Continue a copy this command started and did not finish: keeps the tables that equal the source, loads the empty ones. Never deletes." };
var copyCatalogue = new Command("copy-catalogue", "Copy the reviewed catalogue (catalogue tables only, no users or other personal data, no logs) from ConnectionStrings:Target into the empty, migrated database given in the environment variable " + CatalogueCopyCommand.TargetVariable + ". Verifies counts and content afterwards. Photos are copied separately. No AI.");
copyCatalogue.Options.Add(ccDry);
copyCatalogue.Options.Add(ccResume);
copyCatalogue.SetAction(async (parse, ct) =>
    await CatalogueCopyCommand.RunAsync(
        ImporterSettings.Load().TargetConnectionString,
        Environment.GetEnvironmentVariable(CatalogueCopyCommand.TargetVariable),
        parse.GetValue(ccDry),
        parse.GetValue(ccResume),
        Console.Out,
        Console.Error,
        ct));
root.Subcommands.Add(copyCatalogue);

// ------------------------------------------------------------------ status
var statusReport = new Option<string>("--report") { Description = "Also write the status as markdown to this path (counts only)." };
var status = new Command("status", "Show progress per stage, failures, and the unmapped-ingredient count (Gate 1).");
status.Options.Add(statusReport);
status.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).StatusAsync(parse.GetValue(statusReport), ct));
root.Subcommands.Add(status);

// ------------------------------------------------------------------ extract-ncpha
var encPdf = new Option<string>("--pdf") { Description = "The НЦОЗА PDF (DB_chemical_composition-09.2021.pdf).", Required = true };
var encOut = new Option<string>("--out") { Description = "Output CSV. Default: db/nutrition/ncpha-2021-09.csv under the repository root." };
var encExe = new Option<string>("--pdftotext") { Description = "Path of Poppler's pdftotext (needs -bbox-layout and -enc). Default: the winget Poppler install, else pdftotext on PATH." };
var extractNcpha = new Command("extract-ncpha", "One-off: read the НЦОЗА table from the PDF by word positions (pdftotext -bbox-layout) and write it as CSV. Validation gates (828 food codes, every number parses, protein+fat+CHO+fibre <= 100 g) are printed and fail the run; the CSV is written either way so rows can be fixed by hand.");
extractNcpha.Options.Add(encPdf);
extractNcpha.Options.Add(encOut);
extractNcpha.Options.Add(encExe);
extractNcpha.SetAction(async (parse, ct) =>
    await NcphaExtractCommand.RunAsync(
        parse.GetValue(encPdf)!,
        parse.GetValue(encOut) ?? Path.Combine(ImporterSettings.RepositoryRoot(), "db", "nutrition", "ncpha-2021-09.csv"),
        parse.GetValue(encExe),
        Console.Out,
        ct));
root.Subcommands.Add(extractNcpha);

// ------------------------------------------------------------------ import-nutrition-source / nutrition-report
var insSource = new Option<string>("--source") { Description = "fineli, ncpha, usda-sr, usda-foundation or usda-fndds.", Required = true };
var insPath = new Option<string>("--path") { Description = "fineli: the folder of the Release 20 basic package. ncpha: the CSV written by extract-ncpha (db/nutrition/ncpha-2021-09.csv). usda-sr: the SR Legacy CSV folder; usda-foundation: the Foundation Foods JSON; usda-fndds: surveyDownload.json (all under .local/nutrition-sources/usda/).", Required = true };
var insTarget = new Option<string>("--target") { Description = "Target connection string. Default: ConnectionStrings:Target." };
var insDry = new Option<bool>("--dry-run") { Description = "Parse and report; write nothing." };
var insCarb = new Option<string>("--carb-method") { Description = "ncpha only: auto (decide from the Fineli comparison, default), available, difference or none.", DefaultValueFactory = _ => "auto" };
var insFull = new Option<string>("--fineli-full-path") { Description = "ncpha only: folder of the 74-nutrient Fineli package (for CHOCDF). Default: .local/nutrition-sources/fineli-rel20/full74." };
var importNutritionSource = new Command("import-nutrition-source", "Load a nutrition reference source (per 100 g edible portion, EU energy factors, null = not analysed) with its names and household portions. Idempotent by (source, source food id); foods missing from the file are marked retired.");
foreach (var option in new Option[] { insSource, insPath, insTarget, insDry, insCarb, insFull })
{
    importNutritionSource.Options.Add(option);
}

importNutritionSource.SetAction(async (parse, ct) =>
{
    try
    {
        return await NutritionSourceCommand.ImportAsync(
            parse.GetValue(insSource)!,
            parse.GetValue(insPath)!,
            parse.GetValue(insTarget) ?? ImporterSettings.Load().TargetConnectionString,
            parse.GetValue(insDry),
            parse.GetValue(insCarb)!,
            parse.GetValue(insFull),
            Console.Out,
            ct);
    }
    catch (ArgumentException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 2;
    }
});
root.Subcommands.Add(importNutritionSource);

var nrTarget = new Option<string>("--target") { Description = "Target connection string. Default: ConnectionStrings:Target." };
var nutritionReport = new Command("nutrition-report", "Counts per nutrition source: foods, dishes, flagged energy, names per language, portions per unit, and the product/recipe nutrition tables.");
nutritionReport.Options.Add(nrTarget);
nutritionReport.SetAction(async (parse, ct) =>
    await NutritionSourceCommand.ReportAsync(parse.GetValue(nrTarget) ?? ImporterSettings.Load().TargetConnectionString, Console.Out, ct));
root.Subcommands.Add(nutritionReport);

// ------------------------------------------------------------------ match-nutrition / derive-unit-weights / nutrition mappings
var mnTarget = new Option<string>("--target") { Description = "Target connection string. Default: ConnectionStrings:Target." };
var mnTop = new Option<int>("--top") { Description = "How many products (most used in recipes first).", DefaultValueFactory = _ => 1000 };
var mnAi = new Option<bool>("--ai") { Description = "Send the products without an unambiguous exact match (up to 8 candidates each) to the AI chooser." };
var mnBatch = new Option<bool>("--batch") { Description = "With --ai: use the provider batch API. State in .local/importer/nutrition/match-batch.json; re-run to poll and store." };
var mnOnlyUnmatched = new Option<bool>("--only-unmatched") { Description = "Skip products that already have a Suggested or NoMatch profile." };
var mnDry = new Option<bool>("--dry-run") { Description = "Report only: no database writes and no AI call (with --ai it prints how many products and calls would be sent)." };
var matchNutrition = new Command("match-nutrition", "Match products to reference foods: deterministic candidates (exact, synonym, all tokens, head word), then with --ai the AI chooser. Writes Suggested profiles; Confirmed and Admin ones are never touched. Idempotent.");
foreach (var option in new Option[] { mnTarget, mnTop, mnAi, mnBatch, mnOnlyUnmatched, mnDry })
{
    matchNutrition.Options.Add(option);
}

matchNutrition.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).MatchNutritionAsync(
        parse.GetValue(mnTarget),
        new MatchOptions(parse.GetValue(mnTop), parse.GetValue(mnAi), parse.GetValue(mnBatch), parse.GetValue(mnOnlyUnmatched), parse.GetValue(mnDry)),
        ct));
root.Subcommands.Add(matchNutrition);

var uwTop = new Option<int>("--top") { Description = "How many products (most used first).", DefaultValueFactory = _ => 2000 };
var uwDry = new Option<bool>("--dry-run") { Description = "Report only; write nothing." };
var uwNoDonor = new Option<bool>("--no-donor") { Description = "Use only the matched food's own portions (piece, tablespoon, teaspoon); no USDA donor portions and no clove/head/slice/leaf/sprig/bunch/handful weights." };
var deriveUnitWeights = new Command("derive-unit-weights", "Derive densities and piece/tablespoon/teaspoon (and, when recipes use them, clove/head/slice/leaf/sprig/bunch/handful) weights from the matched food's portions, borrowing missing ones from the closest USDA food (Suggested, traceable by FoodPortionId), and container weights from Reviewed TypicalPacks. Confirmed and Admin values are never overwritten. Water-like liquids get an explicit 1 g/ml (source Default). Writes .local/importer/unit-weights-report.csv.");
deriveUnitWeights.Options.Add(uwNoDonor);
deriveUnitWeights.Options.Add(mnTarget);
deriveUnitWeights.Options.Add(uwTop);
deriveUnitWeights.Options.Add(uwDry);
deriveUnitWeights.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).DeriveUnitWeightsAsync(parse.GetValue(mnTarget), parse.GetValue(uwTop), parse.GetValue(uwDry), parse.GetValue(uwNoDonor), ct));
root.Subcommands.Add(deriveUnitWeights);

var nmOut = new Option<string>("--out") { Description = "Output file. Default: db/catalogue/nutrition-mappings.json under the repository root." };
var exportNutritionMappings = new Command("export-nutrition-mappings", "Write the Confirmed and Admin product-to-food mappings, densities and unit weights to a deterministic JSON file keyed by Product.ExternalId (foods by source code and source food id; no reviewer ids). --dry-run prints the counts only.");
exportNutritionMappings.Options.Add(mnTarget);
exportNutritionMappings.Options.Add(nmOut);
exportNutritionMappings.Options.Add(mnDry);
exportNutritionMappings.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ExportNutritionMappingsAsync(parse.GetValue(mnTarget), parse.GetValue(nmOut), parse.GetValue(mnDry), ct));
root.Subcommands.Add(exportNutritionMappings);

var nmIn = new Option<string>("--in") { Description = "Input file. Default: db/catalogue/nutrition-mappings.json under the repository root." };
var importNutritionMappings = new Command("import-nutrition-mappings", "Apply a nutrition mappings file (idempotent). Products match by ExternalId and foods by source code + source food id (unknown ones are reported, never created). A Confirmed/Admin value that differs is a conflict and is kept. Writes no AuditLog rows.");
importNutritionMappings.Options.Add(mnTarget);
importNutritionMappings.Options.Add(nmIn);
importNutritionMappings.Options.Add(mnDry);
importNutritionMappings.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ImportNutritionMappingsAsync(parse.GetValue(mnTarget), parse.GetValue(nmIn), parse.GetValue(mnDry), ct));
root.Subcommands.Add(importNutritionMappings);

// ------------------------------------------------------------------ final-weight labels (nutrition round E)
var lbAi = new Option<bool>("--ai") { Description = "Send what the rules cannot settle to the AI (paid unless Ai:Provider is Fake)." };
var lbDry = new Option<bool>("--dry-run") { Description = "Write the CSV report under .local/importer/ and the counts; change nothing and call no AI." };
var classifyYieldGroups = new Command("classify-yield-groups", "Set each product profile's yield group by rules, then with --ai for the rest. Admin labels are never touched. Idempotent.");
var classifyDishTypes = new Command("classify-dish-types", "Set each recipe's dish type by rules, then with --ai for the rest. Admin labels are never touched. Idempotent.");
foreach (var command in new[] { classifyYieldGroups, classifyDishTypes })
{
    command.Options.Add(mnTarget);
    command.Options.Add(lbAi);
    command.Options.Add(lbDry);
    root.Subcommands.Add(command);
}

var lbScope = new Option<string>("--ai-scope") { Description = "With --ai: 'all' (default) sends every unsure recipe; 'high-medium' only those whose nutrition status is High or Medium.", DefaultValueFactory = _ => "all" };
lbScope.AcceptOnlyFromAmong("all", "high-medium");
classifyDishTypes.Options.Add(lbScope);
classifyYieldGroups.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ClassifyYieldGroupsAsync(parse.GetValue(mnTarget), parse.GetValue(lbAi), parse.GetValue(lbDry), ct));
classifyDishTypes.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ClassifyDishTypesAsync(parse.GetValue(mnTarget), parse.GetValue(lbAi), parse.GetValue(lbScope) == "high-medium", parse.GetValue(lbDry), ct));

var clModel = new Option<string>("--model") { Description = "Model slug from the AI model catalogue; every call goes to it (no fallback).", Required = true };
var clOut = new Option<string>("--out") { Description = "Report folder. Default: .local/importer/compare." };
var compareLabels = new Command("compare-labels", "Ask one pinned model for the dish types and yield groups of the items the AI was asked for, and write a side-by-side report. Writes no labels. Paid unless Ai:Provider is Fake; stops above USD 5.");
compareLabels.Options.Add(mnTarget);
compareLabels.Options.Add(clModel);
compareLabels.Options.Add(clOut);
compareLabels.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).CompareLabelsAsync(parse.GetValue(mnTarget), parse.GetValue(clModel)!, parse.GetValue(clOut), ct));
root.Subcommands.Add(compareLabels);

var acIn = new Option<string>("--in") { Description = "Folder of the compare-labels reports. Default: .local/importer/compare." };
var applyLabelConsensus = new Command("apply-label-consensus", "Write the consensus of the two compare-labels reports: agreeing dish types stay High, others become Low; yield groups change only to a High-confidence group of the pinned model. Rule and Admin labels are never touched. No AI. Idempotent.");
applyLabelConsensus.Options.Add(mnTarget);
applyLabelConsensus.Options.Add(acIn);
applyLabelConsensus.Options.Add(mnDry);
applyLabelConsensus.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ApplyLabelConsensusAsync(parse.GetValue(mnTarget), parse.GetValue(acIn), parse.GetValue(mnDry), ct));
root.Subcommands.Add(applyLabelConsensus);

var dtOut = new Option<string>("--out") { Description = "Output file. Default: db/catalogue/dish-types.json under the repository root." };
var exportDishTypes = new Command("export-dish-types", "Write the AI and admin recipe dish types to a deterministic JSON file keyed by Recipe.ExternalId (Rule labels are re-derivable and left out).");
exportDishTypes.Options.Add(mnTarget);
exportDishTypes.Options.Add(dtOut);
exportDishTypes.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ExportDishTypesAsync(parse.GetValue(mnTarget), parse.GetValue(dtOut), ct));
root.Subcommands.Add(exportDishTypes);

var dtIn = new Option<string>("--in") { Description = "Input file. Default: db/catalogue/dish-types.json under the repository root." };
var importDishTypes = new Command("import-dish-types", "Apply a dish types file (idempotent). Recipes match by ExternalId (unknown ones are reported); an Admin label is never overwritten. Writes no AuditLog rows.");
importDishTypes.Options.Add(mnTarget);
importDishTypes.Options.Add(dtIn);
importDishTypes.Options.Add(mnDry);
importDishTypes.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ImportDishTypesAsync(parse.GetValue(mnTarget), parse.GetValue(dtIn), parse.GetValue(mnDry), ct));
root.Subcommands.Add(importDishTypes);

// ------------------------------------------------------------------ recipe nutrition reviews (recipe review plan section 3.4)
var nrOut = new Option<string>("--out") { Description = "Output file. Default: db/catalogue/nutrition-reviews.json under the repository root." };
var exportNutritionReviews = new Command("export-nutrition-reviews", "Write the recipe nutrition reviews an Admin accepted (still valid ones) to a deterministic JSON file keyed by Recipe.ExternalId. No reviewer ids.");
exportNutritionReviews.Options.Add(mnTarget);
exportNutritionReviews.Options.Add(nrOut);
exportNutritionReviews.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ExportNutritionReviewsAsync(parse.GetValue(mnTarget), parse.GetValue(nrOut), ct));
root.Subcommands.Add(exportNutritionReviews);

var nrIn = new Option<string>("--in") { Description = "Input file. Default: db/catalogue/nutrition-reviews.json under the repository root." };
var importNutritionReviews = new Command("import-nutrition-reviews", "Apply a nutrition reviews file (idempotent). Recipes match by ExternalId (unknown ones are reported); a valid local acceptance stays. Run calc-nutrition first. Writes no AuditLog rows.");
importNutritionReviews.Options.Add(mnTarget);
importNutritionReviews.Options.Add(nrIn);
importNutritionReviews.Options.Add(mnDry);
importNutritionReviews.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ImportNutritionReviewsAsync(parse.GetValue(mnTarget), parse.GetValue(nrIn), parse.GetValue(mnDry), ct));
root.Subcommands.Add(importNutritionReviews);

// ------------------------------------------------------------------ calc-nutrition / servings verification (plan M6, M6b)
var cnTarget = new Option<string>("--target") { Description = "Target connection string. Default: ConnectionStrings:Target." };
var cnAll = new Option<bool>("--all") { Description = "Calculate every recipe that is not soft-deleted." };
var cnStale = new Option<bool>("--stale") { Description = "Calculate stale rows, rows of an older calculator version and recipes without a row (the default)." };
var cnRecipe = new Option<string>("--recipe") { Description = "Calculate one recipe by slug." };
var cnDry = new Option<bool>("--dry-run") { Description = "Calculate and report; write no RecipeNutrition rows." };
var calcNutrition = new Command("calc-nutrition", "Calculate recipe nutrition (INutritionInputReader -> NutritionCalculator -> IRecipeNutritionStore, batches of 500) and write .local/importer/nutrition-calc-report.csv: status per content source, NeedsReview, exclusion reasons and the top blockers. No AI. Idempotent.");
foreach (var option in new Option[] { cnTarget, cnAll, cnStale, cnRecipe, cnDry })
{
    calcNutrition.Options.Add(option);
}

calcNutrition.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).CalcNutritionAsync(parse.GetValue(cnTarget), parse.GetValue(cnAll), parse.GetValue(cnStale), parse.GetValue(cnRecipe), parse.GetValue(cnDry), ct));
root.Subcommands.Add(calcNutrition);

var vsTarget = new Option<string>("--target") { Description = "Target connection string. Default: ConnectionStrings:Target." };
var vsScope = new Option<string>("--scope") { Description = "kaggle (AiEstimated, not admin-edited), gotvach-default (source portions outside 1-50) or all.", DefaultValueFactory = _ => "all" };
var vsBatch = new Option<bool>("--batch") { Description = "Use the provider batch API (bulk-verify-servings). State in .local/importer/servings/batches.json; re-run to poll and store." };
var vsDry = new Option<bool>("--dry-run") { Description = "Count only: scope sizes, explicit yields, estimated calls and tokens. No AI call, nothing written." };
var vsLimit = NewLimit();
var verifyServings = new Command("verify-servings", "Second opinion on AI-estimated servings (plan 5.6): explicit yield in the original Kaggle text first (no AI), then the independent model (title, course, cuisine, ingredient lines, steps and nutrition hints; never the current servings). Stores the answers under .local/importer/servings/ and writes servings-report.csv; applies nothing. Resumable.");
foreach (var option in new Option[] { vsTarget, vsScope, vsBatch, vsDry, vsLimit })
{
    verifyServings.Options.Add(option);
}

verifyServings.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).VerifyServingsAsync(parse.GetValue(vsTarget), parse.GetValue(vsScope)!, parse.GetValue(vsBatch), parse.GetValue(vsDry), parse.GetValue(vsLimit), ct));
root.Subcommands.Add(verifyServings);

var asDry = new Option<bool>("--dry-run") { Description = "Print what would change and write servings-report.csv; write nothing to the database." };
var asMinConfidence = new Option<string>("--min-confidence") { Description = "Lowest model confidence to apply: 'low' (default) applies every staged answer; 'high' applies only high-confidence model answers (explicit yields from the recipe text always apply). Skipped answers are not written, change nothing on the recipe and stay staged.", DefaultValueFactory = _ => "low" };
asMinConfidence.AcceptOnlyFromAmong("low", "high");
var applyServings = new Command("apply-servings", "Apply the staged servings answers: explicit -> SourceText; equal -> AiVerified; different -> BaseServings changed, AiCorrected. Refuses (no writes) when more than 50 % would change. Never touches admin-edited recipes or Admin servings. Marks the affected nutrition rows stale.");
applyServings.Options.Add(vsTarget);
applyServings.Options.Add(asDry);
applyServings.Options.Add(asMinConfidence);
applyServings.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ApplyServingsAsync(parse.GetValue(vsTarget), parse.GetValue(asDry), ct, string.Equals(parse.GetValue(asMinConfidence), "high", StringComparison.OrdinalIgnoreCase)));
root.Subcommands.Add(applyServings);

var esOut = new Option<string>("--out") { Description = "Output file. Default: db/catalogue/servings.json under the repository root." };
var exportServings = new Command("export-servings", "Write the verified servings (SourceText, AiVerified, AiCorrected) of the target database to a deterministic JSON file keyed by Recipe.ExternalId, with the source and the old value.");
exportServings.Options.Add(vsTarget);
exportServings.Options.Add(esOut);
exportServings.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ExportServingsAsync(parse.GetValue(vsTarget), parse.GetValue(esOut), ct));
root.Subcommands.Add(exportServings);

var isIn = new Option<string>("--in") { Description = "Input file. Default: db/catalogue/servings.json under the repository root." };
var importServings = new Command("import-servings", "Apply a servings file (idempotent). Recipes match by ExternalId (unknown ones are reported); admin-edited recipes and Admin servings are never touched. Marks the affected nutrition rows stale.");
importServings.Options.Add(vsTarget);
importServings.Options.Add(isIn);
importServings.Options.Add(asDry);
importServings.SetAction(async (parse, ct) =>
    await new PipelineRunner(ImporterSettings.Load()).ImportServingsAsync(parse.GetValue(vsTarget), parse.GetValue(isIn), parse.GetValue(asDry), ct));
root.Subcommands.Add(importServings);

// ------------------------------------------------------------------ seed (e2e profile)
var seedProfile = new Option<string>("--profile") { Description = "Seed profile. Only 'e2e' exists.", DefaultValueFactory = _ => "e2e" };
var seedTarget = new Option<string>("--target") { Description = "Target connection string. Default: ConnectionStrings:E2E (FridgeFork_E2E on the local instance)." };
var seedReset = new Option<bool>("--reset") { Description = "Restore every seeded recipe to its seed state (undo review actions) and empty the seeded users' shopping lists." };
var adminEmailOpt = new Option<string>("--admin-email") { Description = "Test admin e-mail.", DefaultValueFactory = _ => new SeedOptions("").AdminEmail };
var adminPasswordOpt = new Option<string>("--admin-password") { Description = "Test admin password (test value, not a secret).", DefaultValueFactory = _ => new SeedOptions("").AdminPassword };
var adminTotpOpt = new Option<string>("--admin-totp-key") { Description = "Test admin authenticator key (base32).", DefaultValueFactory = _ => new SeedOptions("").AdminTotpKey };
var userEmailOpt = new Option<string>("--user-email") { Description = "Test user e-mail.", DefaultValueFactory = _ => new SeedOptions("").UserEmail };
var userPasswordOpt = new Option<string>("--user-password") { Description = "Test user password (test value, not a secret).", DefaultValueFactory = _ => new SeedOptions("").UserPassword };
var seed = new Command("seed", "Idempotent test data: ~40 catalogue recipes, products, a test admin (2FA enrolled) and a test user. Safe to re-run.");
foreach (var option in new Option[] { seedProfile, seedTarget, seedReset, adminEmailOpt, adminPasswordOpt, adminTotpOpt, userEmailOpt, userPasswordOpt })
{
    seed.Options.Add(option);
}

seed.SetAction(async (parse, ct) =>
{
    if (!string.Equals(parse.GetValue(seedProfile), "e2e", StringComparison.OrdinalIgnoreCase))
    {
        Console.Error.WriteLine("Unknown profile. Only 'e2e' exists.");
        return 2;
    }

    var options = new SeedOptions(
        parse.GetValue(seedTarget) ?? ImporterSettings.Load().E2eConnectionString,
        parse.GetValue(adminEmailOpt)!,
        parse.GetValue(adminPasswordOpt)!,
        parse.GetValue(adminTotpOpt)!,
        parse.GetValue(userEmailOpt)!,
        parse.GetValue(userPasswordOpt)!,
        parse.GetValue(seedReset));
    await E2eSeeder.RunAsync(options, Console.Out, ct);
    return 0;
});
root.Subcommands.Add(seed);

// ------------------------------------------------------------------ create-admin
var caEmail = new Option<string>("--email") { Description = "Admin e-mail.", Required = true };
var caName = new Option<string>("--display-name") { Description = "Display name." };
var caTarget = new Option<string>("--target") { Description = "Target connection string. Default: ConnectionStrings:Target." };
var caReset = new Option<bool>("--reset-password") { Description = "Also set a new password for an existing user." };
var caRole = new Option<string>("--role") { Description = "Role level to grant: Admin (default) or SuperAdmin (SuperAdmin grants both SuperAdmin and Admin).", DefaultValueFactory = _ => "Admin" };
var caRenameFrom = new Option<string>("--rename-from") { Description = "Existing account e-mail to rename to --email (e-mail and user name). Keeps its password (unless --reset-password), authenticator key and 2FA. Fails if --email belongs to another account or the old e-mail is not found." };
var createAdmin = new Command("create-admin", "Create an Admin or SuperAdmin, or promote an existing user (--role Admin|SuperAdmin), optionally renaming an account (--rename-from <oldEmail>). No TOTP is enrolled for a new account (done at first login). The password is read from stdin or a masked prompt, never from an argument.");
foreach (var option in new Option[] { caEmail, caName, caTarget, caReset, caRole, caRenameFrom })
{
    createAdmin.Options.Add(option);
}

createAdmin.SetAction(async (parse, ct) =>
    await CreateAdminCommand.RunAsync(
        parse.GetValue(caTarget) ?? ImporterSettings.Load().TargetConnectionString,
        parse.GetValue(caEmail)!,
        parse.GetValue(caName),
        parse.GetValue(caReset),
        parse.GetValue(caRole),
        parse.GetValue(caRenameFrom),
        Console.Out,
        ct));
root.Subcommands.Add(createAdmin);

// ------------------------------------------------------------------ repair-slugs
var rsTarget = new Option<string>("--target") { Description = "Target connection string. Default: ConnectionStrings:Target." };
var rsDry = new Option<bool>("--dry-run") { Description = "Print the count and a sample; write nothing." };
var repairSlugs = new Command("repair-slugs", "Rewrite recipe slugs containing characters outside [a-z0-9-] (e.g. ':' from Kaggle ExternalIds). Idempotent; saves an old/new CSV under .local/importer/ first.");
repairSlugs.Options.Add(rsTarget);
repairSlugs.Options.Add(rsDry);
repairSlugs.SetAction(async (parse, ct) =>
    await RepairSlugsCommand.RunAsync(
        parse.GetValue(rsTarget) ?? ImporterSettings.Load().TargetConnectionString,
        parse.GetValue(rsDry),
        Path.Combine(Directory.GetCurrentDirectory(), ".local", "importer"),
        Console.Out,
        ct));
root.Subcommands.Add(repairSlugs);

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

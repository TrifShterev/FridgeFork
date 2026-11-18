using System.Globalization;
using System.Text;
using System.Text.Json;
using FridgeFork.Vision.Benchmark;

// Manual vision benchmark (docs/snapmyfridge-plan.md, section 14). Not part of FridgeFork.sln, dotnet test or CI.
// It refuses to run unless FRIDGEFORK_VISION_BENCHMARK=1 is set, and it makes real OpenRouter calls.
const string EnableVariable = "FRIDGEFORK_VISION_BENCHMARK";

if (Environment.GetEnvironmentVariable(EnableVariable) != "1")
{
    Console.Error.WriteLine($"The vision benchmark is manual and makes real OpenRouter calls. Set {EnableVariable}=1 to run it.");
    return 2;
}

BenchmarkArgs options;
try
{
    options = BenchmarkCli.Parse(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}

if (options.Help)
{
    Console.WriteLine(BenchmarkCli.Usage);
    return 0;
}

try
{
    var repoRoot = RepoPaths.FindRepoRoot();
    return options.Compare
        ? Compare(options, repoRoot)
        : await RunAsync(options, repoRoot);
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled. No summary was written.");
    return 130;
}
catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException)
{
    // The message only: no stack trace, so nothing from the configuration is echoed.
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static async Task<int> RunAsync(BenchmarkArgs options, string repoRoot)
{
    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        cancellation.Cancel();
    };

    var datasetDir = options.DatasetDir ?? Path.Combine(repoRoot, ".local", "vision-dataset");
    var images = await GroundTruthLoader.LoadAsync(datasetDir, options.FilesGlob, options.Subset, cancellation.Token);

    var runId = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
    var outDir = options.OutDir ?? Path.Combine(repoRoot, ".local", "vision-benchmark", runId);
    Directory.CreateDirectory(outDir);

    var userSecretsId = BenchmarkRunner.ApiUserSecretsId(repoRoot);
    Console.Error.WriteLine($"{images.Count} photos; {options.Models.Count} model(s); image part {(options.ImageFirst ? "first" : "after the text")}; output {outDir}");

    var rows = new List<CallRecord>();
    var configs = new List<ConfigSummary>();
    foreach (var model in options.Models)
    {
        var configuration = BenchmarkRunner.BuildConfiguration(userSecretsId, options, model, options.ImageFirst);
        using var services = BenchmarkRunner.BuildServices(configuration, options.NoReasoningSwitch);
        var modelRows = await BenchmarkRunner.RunModelAsync(services, model, options.ImageFirst, images, datasetDir, options.Concurrency, cancellation.Token);
        rows.AddRange(modelRows);
        configs.Add(BenchmarkReports.Summarise(model, options, modelRows));
    }

    BenchmarkReports.WriteCsv(Path.Combine(outDir, "results.csv"), rows);
    var summary = new SummaryFile(
        runId,
        DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        datasetDir,
        images.Count,
        new RunSettings(options.Subset, options.FilesGlob, options.Concurrency, options.RequestsPerMinute, options.ImageFirst, options.NoReasoningSwitch),
        configs);
    BenchmarkReports.WriteSummary(outDir, summary);

    Console.WriteLine(BenchmarkReports.ConsoleTable(configs));
    Console.WriteLine($"results.csv, summary.md and summary.json written to {outDir}");
    return 0;
}

static int Compare(BenchmarkArgs options, string repoRoot)
{
    var runs = new List<(string Run, SummaryFile Summary)>();
    foreach (var dir in options.CompareDirs)
    {
        var path = Path.Combine(dir, "summary.json");
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"No summary.json in {dir}. Run the benchmark there first.");
            return 1;
        }

        var summary = JsonSerializer.Deserialize<SummaryFile>(File.ReadAllText(path), BenchmarkReports.JsonOptions)
            ?? throw new InvalidDataException($"{path} is empty.");
        var runName = Path.GetFileName(Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        runs.Add((runName, summary));
    }

    var markdown = BenchmarkReports.CompareMarkdown(runs);
    var outDir = options.OutDir ?? Path.Combine(repoRoot, ".local", "vision-benchmark");
    Directory.CreateDirectory(outDir);
    var comparisonPath = Path.Combine(outDir, "compare-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".md");
    File.WriteAllText(comparisonPath, markdown, new UTF8Encoding(false));
    Console.WriteLine(markdown);
    Console.WriteLine($"Comparison written to {comparisonPath}");
    return 0;
}

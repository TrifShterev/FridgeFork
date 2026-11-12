using System.Globalization;
using System.Text.RegularExpressions;

namespace FridgeFork.Vision.Benchmark;

/// <summary>The parsed command line. Every option is optional except <c>--model</c> (unless <c>--compare</c> is used).</summary>
internal sealed record BenchmarkArgs(
    IReadOnlyList<string> Models,
    bool ImageFirst,
    bool NoReasoningSwitch,
    int? Subset,
    string? FilesGlob,
    int Concurrency,
    int RequestsPerMinute,
    string? OutDir,
    string? DatasetDir,
    IReadOnlyList<string> CompareDirs,
    bool Compare,
    bool Help);

/// <summary>Parses the command line by hand: no third-party parser, so the tool has no extra package to keep in step.</summary>
internal static class BenchmarkCli
{
    public const int DefaultConcurrency = 4;
    public const int DefaultRequestsPerMinute = 60;

    private static readonly Regex ModelSlug = new(@"\A[a-z0-9][a-z0-9.\-]*/[a-z0-9][a-z0-9._\-:]*\z", RegexOptions.CultureInvariant);

    public const string Usage = """
        FridgeFork vision benchmark (SnapMyFridge plan, section 14). Manual use only; makes real OpenRouter calls.

        Run (one or more models, each with VisionFallbackModel empty):
          dotnet run --project tests/FridgeFork.Vision.Benchmark -c QA -- --model <slug> [--model <slug> ...]
              [--image-first] [--no-reasoning-switch] [--subset N] [--files <glob>]
              [--concurrency N] [--rpm N] [--out <dir>] [--dataset <dir>]

        Compare finished runs (one row per model and configuration):
          dotnet run --project tests/FridgeFork.Vision.Benchmark -c QA -- --compare <dir1> <dir2> ... [--out <dir>]

        Options:
          --model <slug>          OpenRouter slug, e.g. google/gemma-4-31b-it. Repeatable.
          --image-first           Image part before the text part (default: text first).
          --no-reasoning-switch   Send no reasoning switch at all (clears VisionDisableReasoningForModelPrefixes).
          --subset N              The first N images of each sceneKind, in ground-truth order.
          --files <glob>          Only images whose relative path matches (e.g. "fridge/*.jpg").
          --concurrency N         Parallel calls per model, 1-16 (default 4).
          --rpm N                 Ai:OpenRouter:RequestsPerMinute, 1-600 (default 60).
          --out <dir>             Output folder (default .local/vision-benchmark/<yyyyMMdd-HHmmss>).
          --dataset <dir>         Dataset folder with ground-truth.json (default .local/vision-dataset).
          --compare <dirs...>     Merge the summary.json of finished runs into one comparison table.

        Requires FRIDGEFORK_VISION_BENCHMARK=1 in the environment. The key comes from the user-secrets of src/FridgeFork.Api.
        """;

    public static BenchmarkArgs Parse(IReadOnlyList<string> args)
    {
        var models = new List<string>();
        var compareDirs = new List<string>();
        var imageFirst = false;
        var noReasoningSwitch = false;
        int? subset = null;
        string? filesGlob = null;
        var concurrency = DefaultConcurrency;
        var requestsPerMinute = DefaultRequestsPerMinute;
        string? outDir = null;
        string? datasetDir = null;
        var compare = false;
        var help = false;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--model":
                    models.Add(ValueAfter(args, ref i));
                    break;
                case "--image-first":
                    imageFirst = true;
                    break;
                case "--no-reasoning-switch":
                    noReasoningSwitch = true;
                    break;
                case "--subset":
                    subset = IntInRange(ValueAfter(args, ref i), "--subset", 1, 10_000);
                    break;
                case "--files":
                    filesGlob = ValueAfter(args, ref i);
                    break;
                case "--concurrency":
                    concurrency = IntInRange(ValueAfter(args, ref i), "--concurrency", 1, 16);
                    break;
                case "--rpm":
                    requestsPerMinute = IntInRange(ValueAfter(args, ref i), "--rpm", 1, 600);
                    break;
                case "--out":
                    outDir = ValueAfter(args, ref i);
                    break;
                case "--dataset":
                    datasetDir = ValueAfter(args, ref i);
                    break;
                case "--compare":
                    compare = true;
                    break;
                case "-h":
                case "--help":
                    help = true;
                    break;
                default:
                    if (compare && !arg.StartsWith("--", StringComparison.Ordinal))
                    {
                        compareDirs.Add(arg);
                        break;
                    }

                    throw new ArgumentException($"Unknown argument '{arg}'. Run with --help.");
            }
        }

        if (help)
        {
            return new BenchmarkArgs([], imageFirst, noReasoningSwitch, subset, filesGlob, concurrency, requestsPerMinute, outDir, datasetDir, [], false, true);
        }

        foreach (var model in models)
        {
            if (!ModelSlug.IsMatch(model))
            {
                throw new ArgumentException($"'{model}' is not a model slug (provider/model, lower case).");
            }
        }

        if (compare)
        {
            if (compareDirs.Count == 0)
            {
                throw new ArgumentException("--compare needs at least one run folder.");
            }

            if (models.Count > 0)
            {
                throw new ArgumentException("--compare does not take --model.");
            }
        }
        else if (models.Count == 0)
        {
            throw new ArgumentException("At least one --model <slug> is required.");
        }

        return new BenchmarkArgs(models, imageFirst, noReasoningSwitch, subset, filesGlob, concurrency, requestsPerMinute, outDir, datasetDir, compareDirs, compare, false);
    }

    private static string ValueAfter(IReadOnlyList<string> args, ref int index)
    {
        if (index + 1 >= args.Count)
        {
            throw new ArgumentException($"{args[index]} needs a value.");
        }

        index++;
        return args[index];
    }

    private static int IntInRange(string text, string option, int min, int max)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
        {
            throw new ArgumentException($"{option} needs a whole number from {min} to {max}.");
        }

        return value;
    }
}

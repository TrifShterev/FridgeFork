using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FridgeFork.Vision.Benchmark;

/// <summary>The gates, metrics and top failures of one model configuration. Written to summary.json and read back by --compare.</summary>
internal sealed record ConfigSummary(
    string Model,
    bool ImageFirst,
    bool ReasoningSwitchCleared,
    Metrics Overall,
    Dictionary<string, Metrics> PerSceneKind,
    List<GateResult> Gates,
    List<ErrorCount> TopErrors,
    bool BudgetExhausted);

/// <summary>A failure message and how often it happened.</summary>
internal sealed record ErrorCount(string Error, int Count);

/// <summary>The run settings, written to summary.json.</summary>
internal sealed record RunSettings(
    int? Subset,
    string? FilesGlob,
    int Concurrency,
    int RequestsPerMinute,
    bool ImageFirst,
    bool NoReasoningSwitch);

/// <summary>The root of summary.json.</summary>
internal sealed record SummaryFile(
    string RunId,
    string GeneratedAtUtc,
    string DatasetDir,
    int Images,
    RunSettings Settings,
    List<ConfigSummary> Configs);

/// <summary>Writes results.csv, summary.md, summary.json, the console table, and the --compare table.</summary>
internal static class BenchmarkReports
{
    public const string CsvHeader = "model,imageFirst,file,sceneKind,ok,error,imageQuality,items,inputTokens,outputTokens,costUsd,latencyMs";

    public const string CompareHeader =
        "| Run | Model | Order | Photos | OK calls | Precision (high) | Recall (clear) home_table | Recall (clear) home_fridge_open | Invented per no-food photo | p95 s | Mean cost USD | Gates |";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static ConfigSummary Summarise(string model, BenchmarkArgs args, IReadOnlyList<CallRecord> rows)
    {
        var scored = rows.Select(VisionScoring.Score).ToList();
        var overall = VisionScoring.Aggregate(scored);
        var perScene = VisionScoring.AggregateByScene(scored);
        var gates = VisionScoring.Gates(overall, perScene);
        var errors = rows
            .Where(row => !row.Ok)
            .GroupBy(row => row.Error ?? "unknown", StringComparer.Ordinal)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .Take(5)
            .Select(group => new ErrorCount(group.Key, group.Count()))
            .ToList();
        var budget = rows.Any(row => row.Error is { } error && error.Contains("budget", StringComparison.OrdinalIgnoreCase));

        return new ConfigSummary(
            model,
            args.ImageFirst,
            args.NoReasoningSwitch,
            overall,
            perScene,
            gates.ToList(),
            errors,
            budget);
    }

    public static void WriteCsv(string path, IEnumerable<CallRecord> rows)
    {
        var builder = new StringBuilder();
        builder.Append(CsvHeader).Append('\n');
        foreach (var row in rows)
        {
            var items = string.Join(';', row.Items.Select(item => $"{item.Name}|{item.Confidence}|{item.Evidence}|{item.Count}"));
            builder.Append(string.Join(',',
                Csv(row.Model),
                row.ImageFirst ? "true" : "false",
                Csv(row.File),
                Csv(row.SceneKind),
                row.Ok ? "true" : "false",
                Csv(row.Error),
                Csv(row.ImageQuality),
                Csv(items),
                row.InputTokens?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                row.OutputTokens?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                row.CostUsd?.ToString("0.000000", CultureInfo.InvariantCulture) ?? string.Empty,
                row.LatencyMs.ToString("0", CultureInfo.InvariantCulture)));
            builder.Append('\n');
        }

        File.WriteAllText(path, builder.ToString(), new UTF8Encoding(false));
    }

    public static void WriteSummary(string directory, SummaryFile summary)
    {
        File.WriteAllText(Path.Combine(directory, "summary.json"), JsonSerializer.Serialize(summary, JsonOptions) + "\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(directory, "summary.md"), SummaryMarkdown(summary), new UTF8Encoding(false));
    }

    public static string SummaryMarkdown(SummaryFile summary)
    {
        var md = new StringBuilder();
        var settings = summary.Settings;
        md.AppendLine("# Vision benchmark summary");
        md.AppendLine();
        md.AppendLine($"Run `{summary.RunId}`, generated {summary.GeneratedAtUtc} (UTC). {summary.Images} photos from the dataset folder.");
        md.AppendLine();
        md.AppendLine($"Settings: concurrency {settings.Concurrency}, requests per minute {settings.RequestsPerMinute}, " +
                      $"image part {(settings.ImageFirst ? "first" : "after the text")}, " +
                      $"reasoning switch {(settings.NoReasoningSwitch ? "cleared (none sent)" : "by model prefix")}, " +
                      $"subset {(settings.Subset is { } n ? n + " per scene kind" : "all")}, " +
                      $"files {settings.FilesGlob ?? "all"}. Every model ran with the vision fallback empty.");
        md.AppendLine();
        md.AppendLine(VisionScoring.Method);
        md.AppendLine();

        md.AppendLine("## Gates (plan section 14)");
        md.AppendLine();
        foreach (var config in summary.Configs)
        {
            md.AppendLine($"### {Label(config)}");
            md.AppendLine();
            md.AppendLine("| Gate | Threshold | Value | Verdict | Note |");
            md.AppendLine("|---|---|---|---|---|");
            foreach (var gate in config.Gates)
            {
                md.AppendLine($"| {gate.Gate} | {gate.Threshold} | {GateValue(gate)} | {gate.Verdict} | {gate.Note} |");
            }

            md.AppendLine();
        }

        md.AppendLine("## Overall");
        md.AppendLine();
        md.AppendLine("| Model | Order | Photos | OK calls | Precision | Precision (high) | Recall (clear) | Recall (all) | F1 | Invented per no-food photo | No-food zero-item share | p50 s | p95 s | Mean cost USD | Total cost USD | Input tokens | Output tokens |");
        md.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var config in summary.Configs)
        {
            var o = config.Overall;
            md.AppendLine($"| {config.Model} | {Order(config)} | {o.Images} | {Pct(o.OkRate)} | {Pct(o.Precision)} | {Pct(o.PrecisionHighConfidence)} | {Pct(o.RecallClear)} | {Pct(o.RecallAll)} | {Num(o.F1, 3)} | {Num(o.InventedPerNoFoodImage, 2)} | {Pct(o.NoFoodZeroItemShare)} | {Num(o.LatencyP50Seconds, 1)} | {Num(o.LatencyP95Seconds, 1)} | {Money(o.MeanCostUsd)} | {o.TotalCostUsd.ToString("0.0000", CultureInfo.InvariantCulture)} | {o.InputTokens} | {o.OutputTokens} |");
        }

        md.AppendLine();
        md.AppendLine("## By scene kind");
        md.AppendLine();
        foreach (var config in summary.Configs)
        {
            md.AppendLine($"### {Label(config)}");
            md.AppendLine();
            md.AppendLine("| Scene kind | Photos | OK calls | Precision | Precision (high) | Recall (clear) | Recall (all) | Invented per no-food photo | Note |");
            md.AppendLine("|---|---|---|---|---|---|---|---|---|");
            foreach (var (scene, m) in config.PerSceneKind)
            {
                var note = m.Images < VisionScoring.MinimumImagesPerGate ? $"insufficient data (n={m.Images})" : string.Empty;
                md.AppendLine($"| {scene} | {m.Images} | {Pct(m.OkRate)} | {Pct(m.Precision)} | {Pct(m.PrecisionHighConfidence)} | {Pct(m.RecallClear)} | {Pct(m.RecallAll)} | {Num(m.InventedPerNoFoodImage, 2)} | {note} |");
            }

            md.AppendLine();
        }

        md.AppendLine("## Failed calls");
        md.AppendLine();
        foreach (var config in summary.Configs)
        {
            md.AppendLine($"### {Label(config)}");
            md.AppendLine();
            if (config.BudgetExhausted)
            {
                md.AppendLine("**The OpenRouter daily request budget ran out during this run (Ai:OpenRouter:MaxRequestsPerDay, counted per process). Calls after that point were not sent, so this model's numbers are incomplete.**");
                md.AppendLine();
            }

            if (config.TopErrors.Count == 0)
            {
                md.AppendLine("None.");
            }
            else
            {
                md.AppendLine("| Count | Error |");
                md.AppendLine("|---|---|");
                foreach (var error in config.TopErrors)
                {
                    md.AppendLine($"| {error.Count} | {error.Error.Replace("|", "/", StringComparison.Ordinal)} |");
                }
            }

            md.AppendLine();
        }

        return md.ToString();
    }

    /// <summary>A short console table: one line per configuration, without the run column.</summary>
    public static string ConsoleTable(IReadOnlyList<ConfigSummary> configs)
    {
        var lines = new StringBuilder();
        lines.AppendLine(string.Join(" | ", CompareHeader.Trim('|').Split('|').Skip(1).Select(cell => cell.Trim())));
        foreach (var config in configs)
        {
            lines.AppendLine(string.Join(" | ", CompareCells(string.Empty, config).Skip(1)));
        }

        return lines.ToString();
    }

    /// <summary>The --compare table: one row per configuration of each run.</summary>
    public static string CompareMarkdown(IReadOnlyList<(string Run, SummaryFile Summary)> runs)
    {
        var md = new StringBuilder();
        md.AppendLine("# Vision benchmark comparison");
        md.AppendLine();
        md.AppendLine("Each row is one model and image order from one run. Gates use plan section 14; a gate with no data is n/a.");
        md.AppendLine();
        md.AppendLine(CompareHeader);
        md.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var (run, summary) in runs)
        {
            foreach (var config in summary.Configs)
            {
                md.AppendLine("| " + string.Join(" | ", CompareCells(run, config)) + " |");
            }
        }

        return md.ToString();
    }

    private static string[] CompareCells(string run, ConfigSummary config)
    {
        var overall = config.Overall;
        config.PerSceneKind.TryGetValue("home_table", out var homeTable);
        config.PerSceneKind.TryGetValue("home_fridge_open", out var fridgeOpen);
        var passed = config.Gates.Count(gate => gate.Verdict == "PASS");
        var failed = config.Gates.Count(gate => gate.Verdict == "FAIL");
        var notAvailable = config.Gates.Count(gate => gate.Verdict == "n/a");
        return
        [
            run,
            config.Model,
            Order(config),
            overall.Images.ToString(CultureInfo.InvariantCulture),
            Pct(overall.OkRate),
            Pct(overall.PrecisionHighConfidence),
            Pct(homeTable?.RecallClear),
            Pct(fridgeOpen?.RecallClear),
            Num(overall.InventedPerNoFoodImage, 2),
            Num(overall.LatencyP95Seconds, 1),
            Money(overall.MeanCostUsd),
            $"{passed} pass, {failed} fail, {notAvailable} n/a",
        ];
    }

    /// <summary>Formats a gate value in the unit of its threshold: a percentage, seconds, or a plain number.</summary>
    private static string GateValue(GateResult gate)
    {
        if (gate.Value is not { } value)
        {
            return "n/a";
        }

        return gate.Threshold.EndsWith('%')
            ? Pct(value)
            : gate.Threshold.EndsWith(" s", StringComparison.Ordinal)
                ? Num(value, 1) + " s"
                : Num(value, 2);
    }

    private static string Label(ConfigSummary config) =>
        $"{config.Model} ({Order(config)}{(config.ReasoningSwitchCleared ? ", no reasoning switch" : string.Empty)})";

    private static string Order(ConfigSummary config) => config.ImageFirst ? "image first" : "text first";

    private static string Pct(double? value) =>
        value is { } v ? (v * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "n/a";

    private static string Num(double? value, int digits) =>
        value is { } v ? v.ToString("F" + digits, CultureInfo.InvariantCulture) : "n/a";

    private static string Money(double? value) =>
        value is { } v ? v.ToString("0.00000", CultureInfo.InvariantCulture) : "n/a";

    private static string Csv(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return text.IndexOfAny([',', '"', '\n', '\r']) < 0 ? text : "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}

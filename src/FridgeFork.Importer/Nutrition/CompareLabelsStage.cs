using System.Globalization;
using System.Text;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Infrastructure.Persistence;

namespace FridgeFork.Importer.Nutrition;

/// <summary>
/// <c>compare-labels --model &lt;slug&gt;</c>: asks one pinned model for the labels of the same items the routed model was asked for
/// (every product and every High/Medium recipe whose label is not from a rule or an admin) and writes a side-by-side report.
/// Reads the database only; no label is written.
/// </summary>
internal sealed class CompareLabelsStage(PinnedLabelClassifiers classifiers, TextWriter log)
{
    private const int RecipeSlice = 50;
    private const int MaxFailedInARow = 3;
    private const decimal CostCeilingUsd = 5.00m;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static readonly string[] ReviewIds =
    [
        "epi:3591", "21755", "16901", "279", "12573", "117", "epi:8398", "epi:3106",
        "epi:9309", "epi:11653", "epi:3913", "epi:13254", "epi:12727",
    ];

    private enum Outcome
    {
        NotSent,
        Labelled,
        Unknown,
        Failed,
    }

    private readonly record struct Answer(Outcome Outcome, string? Value, LabelConfidence? Confidence);

    /// <summary>One compared item: the stored label (the routed model's) and the pinned model's answer.</summary>
    private sealed record Item(string Key, string? ExternalId, string Name, string? StoredValue, LabelConfidence? StoredConfidence, string?[] Before, string?[] After)
    {
        public Answer New { get; set; }
    }

    private AiUsage _usage = AiUsage.Zero;
    private int _failedSlices;
    private int _failedInARow;
    private string? _stopReason;
    private readonly List<string> _failureMessages = [];

    public async Task<int> RunAsync(FridgeForkDbContext db, string outDir, CancellationToken ct)
    {
        // Products, in the order and with the inputs of classify-yield-groups --ai.
        var productRows = (await YieldGroupStage.ReadAsync(db, ct))
            .Where(r => r.Current.Source is null or LabelSource.Ai)
            .OrderByDescending(r => r.Lines).ThenBy(r => r.ProductId)
            .ToList();

        // Recipes, in the order of classify-dish-types --ai --ai-scope high-medium.
        var allRecipes = await DishTypeStage.ReadAsync(db, ct);
        var scope = await DishTypeStage.HighOrMediumAsync(db, ct);
        var recipeRows = allRecipes
            .Where(r => scope.Contains(r.RecipeId) && r.Current.Source is null or LabelSource.Ai && r.Title.Length > 0)
            .ToList();

        await log.WriteLineAsync(string.Create(Inv, $"Model {classifiers.ModelSlug}: {productRows.Count:N0} products and {recipeRows.Count:N0} recipes to compare."));

        var products = productRows.Select(r => new Item(
            r.ProductId.ToString("D", Inv), r.ExternalId, r.Bg ?? r.En ?? "?",
            r.Current.Value?.ToString(), r.Current.Confidence,
            [r.ExternalId, r.Bg, r.En, r.Category], [])).ToList();
        var recipeSteps = new Dictionary<string, string>(StringComparer.Ordinal);
        var recipes = recipeRows.Select(r => new Item(
            r.RecipeId.ToString("D", Inv), r.ExternalId, r.Title,
            r.Current.Value?.ToString(), r.Current.Confidence,
            [r.ExternalId, r.Title, r.Course?.ToString(), r.Category], [])).ToList();

        try
        {
            var productByKey = products.ToDictionary(i => i.Key, StringComparer.Ordinal);
            if (productByKey.Count > 0)
            {
                var inputs = productRows.Select(r => YieldGroupStage.ToInput(r.ProductId.ToString("D", Inv), r)).ToList();
                await AskAsync(
                    "products", productByKey.Values,
                    async () =>
                    {
                        var result = await classifiers.YieldGroups.ClassifyAsync(inputs, ct);
                        foreach (var label in result.Items)
                        {
                            Set(productByKey, label.Key, label.YieldGroup?.ToString(), label.Confidence);
                        }

                        return (result.Failures, result.Usage);
                    },
                    productByKey);
            }

            var number = 0;
            foreach (var slice in recipeRows.Chunk(RecipeSlice))
            {
                var byKey = slice.ToDictionary(r => r.RecipeId.ToString("D", Inv), StringComparer.Ordinal);
                var inputs = await DishTypeStage.BuildInputsAsync(db, byKey, ct);
                foreach (var input in inputs)
                {
                    var text = string.Join(' ', input.Steps);
                    recipeSteps[input.Key] = text.Length <= 300 ? text : text[..300];
                }

                if (_stopReason is not null)
                {
                    continue;
                }

                var items = recipes.Skip(number * RecipeSlice).Take(RecipeSlice).ToDictionary(i => i.Key, StringComparer.Ordinal);
                number++;
                await AskAsync(
                    string.Create(Inv, $"recipe slice {number}"), items.Values,
                    async () =>
                    {
                        var result = await classifiers.DishTypes.ClassifyAsync(inputs, ct);
                        foreach (var label in result.Items)
                        {
                            Set(items, label.Key, label.DishType?.ToString(), label.Confidence);
                        }

                        return (result.Failures, result.Usage);
                    },
                    items);
            }
        }
        finally
        {
            // Paid answers are kept whatever ends the run.
            var allStored = allRecipes.ToDictionary(r => r.RecipeId.ToString("D", Inv), StringComparer.Ordinal);
            await WriteReportsAsync(outDir, products, recipes, recipeSteps, allStored.Values.ToList(), CancellationToken.None);
        }

        return _stopReason is null ? 0 : 1;
    }

    private static void Set(Dictionary<string, Item> items, string key, string? value, string confidence)
    {
        if (items.TryGetValue(key, out var item))
        {
            item.New = new Answer(value is null ? Outcome.Unknown : Outcome.Labelled, value, LabelPolicy.ConfidenceOf(confidence));
        }
    }

    private async Task AskAsync(
        string what,
        IReadOnlyCollection<Item> items,
        Func<Task<(IReadOnlyList<AiItemFailure> Failures, AiUsage Usage)>> call,
        Dictionary<string, Item> byKey)
    {
        if (_stopReason is not null)
        {
            return;
        }

        try
        {
            var (failures, usage) = await call();
            _usage += usage;
            foreach (var failure in failures)
            {
                if (byKey.TryGetValue(failure.Key, out var item))
                {
                    item.New = new Answer(Outcome.Failed, null, null);
                }

                _failureMessages.Add($"{what}: {failure.Key} {failure.Reason}");
            }

            _failedInARow = 0;
        }
        catch (AiClientException ex)
        {
            foreach (var item in items)
            {
                item.New = new Answer(Outcome.Failed, null, null);
            }

            _failedSlices++;
            _failedInARow++;
            _failureMessages.Add($"{what}: {ex.GetType().Name}: {ex.Message}");
            await log.WriteLineAsync($"  {what} failed: {ex.Message}");
            if (ex is AiBudgetExceededException or AiFeatureUnavailableException)
            {
                _stopReason = ex.GetType().Name;
            }
            else if (_failedInARow >= MaxFailedInARow)
            {
                _stopReason = string.Create(Inv, $"{MaxFailedInARow} slices in a row failed");
            }
        }

        var cost = _usage.CostUsd ?? 0m;
        await log.WriteLineAsync(string.Create(Inv, $"  {what}: {_usage.Calls:N0} calls, USD {cost:0.0000} so far."));
        if (cost > CostCeilingUsd)
        {
            _stopReason = string.Create(Inv, $"cost ceiling USD {CostCeilingUsd:0.00} passed (USD {cost:0.0000})");
        }
    }

    private static string Show(Answer a) => a.Outcome switch
    {
        Outcome.Labelled => a.Value!,
        Outcome.Unknown => "unknown",
        Outcome.Failed => "FAILED",
        _ => "NOT-SENT",
    };

    private static bool Answered(Item i) => i.New.Outcome is Outcome.Labelled or Outcome.Unknown;

    private static string Agree(Item i) => !Answered(i) ? string.Empty : i.StoredValue == i.New.Value ? "yes" : "no";

    private static string Rate(int part, int whole) =>
        whole == 0 ? "n/a" : string.Create(Inv, $"{part:N0}/{whole:N0} = {100.0 * part / whole:0.0} %");

    private void Summarize(StringBuilder s, string title, IReadOnlyList<Item> items)
    {
        var answered = items.Where(Answered).ToList();
        var both = answered.Where(i => i.StoredValue is not null && i.New.Value is not null).ToList();
        var bothHigh = both.Where(i => i.StoredConfidence == LabelConfidence.High && i.New.Confidence == LabelConfidence.High).ToList();
        s.AppendLine();
        s.AppendLine(string.Create(Inv, $"== {title}: {items.Count:N0} items =="));
        s.AppendLine(string.Create(Inv, $"new model: labelled {items.Count(i => i.New.Outcome == Outcome.Labelled):N0}, unknown {items.Count(i => i.New.Outcome == Outcome.Unknown):N0}, failed {items.Count(i => i.New.Outcome == Outcome.Failed):N0}, not sent {items.Count(i => i.New.Outcome == Outcome.NotSent):N0}"));
        s.AppendLine(string.Create(Inv, $"new model low confidence (labelled only): {items.Count(i => i.New.Outcome == Outcome.Labelled && i.New.Confidence == LabelConfidence.Low):N0}"));
        s.AppendLine(string.Create(Inv, $"stored (gemma): labelled {items.Count(i => i.StoredValue is not null):N0}, no label (unknown or failed) {items.Count(i => i.StoredValue is null):N0}, low confidence {items.Count(i => i.StoredValue is not null && i.StoredConfidence == LabelConfidence.Low):N0}"));
        s.AppendLine($"agreement, both labelled: {Rate(both.Count(i => i.StoredValue == i.New.Value), both.Count)}");
        s.AppendLine($"agreement, both labelled with high confidence: {Rate(bothHigh.Count(i => i.StoredValue == i.New.Value), bothHigh.Count)}");
        s.AppendLine($"agreement, all answered (no label = unknown): {Rate(answered.Count(i => i.StoredValue == i.New.Value), answered.Count)}");
        s.AppendLine("top disagreements (gemma -> new model: count):");
        foreach (var g in answered.Where(i => i.StoredValue != i.New.Value)
                     .GroupBy(i => (Old: i.StoredValue ?? "none", New: Show(i.New)))
                     .OrderByDescending(g => g.Count()).ThenBy(g => g.Key.Old, StringComparer.Ordinal).ThenBy(g => g.Key.New, StringComparer.Ordinal)
                     .Take(20))
        {
            s.AppendLine(string.Create(Inv, $"  {g.Key.Old} -> {g.Key.New}: {g.Count():N0}"));
        }
    }

    private async Task WriteReportsAsync(
        string outDir,
        List<Item> products,
        List<Item> recipes,
        Dictionary<string, string> steps,
        List<DishTypeStage.Row> allRecipes,
        CancellationToken ct)
    {
        Directory.CreateDirectory(outDir);
        var encoding = new UTF8Encoding(true);

        var dish = new StringBuilder("externalId,title,course,category,gemmaType,gemmaConfidence,gptType,gptConfidence,agree,steps\n");
        foreach (var i in recipes)
        {
            dish.Append(YieldGroupStage.ReportCsv.Row([.. i.Before, i.StoredValue, i.StoredConfidence?.ToString(), Show(i.New), i.New.Confidence?.ToString(), Agree(i), steps.GetValueOrDefault(i.Key)]));
        }

        var yield = new StringBuilder("externalId,nameBg,nameEn,category,gemmaGroup,gemmaConfidence,gptGroup,gptConfidence,agree\n");
        foreach (var i in products)
        {
            yield.Append(YieldGroupStage.ReportCsv.Row([.. i.Before, i.StoredValue, i.StoredConfidence?.ToString(), Show(i.New), i.New.Confidence?.ToString(), Agree(i)]));
        }

        var s = new StringBuilder();
        s.AppendLine($"compare-labels, model {classifiers.ModelSlug}");
        s.AppendLine(string.Create(Inv, $"run: {_usage.Calls:N0} calls, {_usage.InputTokens:N0} input tokens, {_usage.OutputTokens:N0} output tokens, cost USD {_usage.CostUsd ?? 0m:0.0000}, failed slices {_failedSlices}"));
        s.AppendLine($"stopped early: {_stopReason ?? "no"}");
        Summarize(s, "Recipes (dish type)", recipes);
        Summarize(s, "Products (yield group)", products);

        s.AppendLine();
        s.AppendLine("== Review lines (externalId | title | gemma | new model) ==");
        var compared = recipes.ToDictionary(i => i.Key, StringComparer.Ordinal);
        foreach (var id in ReviewIds)
        {
            var found = allRecipes.Where(r => r.ExternalId == id).ToList();
            if (found.Count == 0)
            {
                s.AppendLine($"  {id} | not found");
                continue;
            }

            foreach (var r in found)
            {
                var gemma = $"{r.Current.Value?.ToString() ?? "none"} ({r.Current.Source?.ToString() ?? "-"}, {r.Current.Confidence?.ToString() ?? "-"})";
                var other = compared.TryGetValue(r.RecipeId.ToString("D", Inv), out var i)
                    ? $"{Show(i.New)} ({i.New.Confidence?.ToString() ?? "-"})"
                    : "not in the compared set";
                s.AppendLine($"  {id} | {r.Title} | {gemma} | {other}");
            }
        }

        if (_failureMessages.Count > 0)
        {
            s.AppendLine();
            s.AppendLine("== Failures ==");
            foreach (var message in _failureMessages)
            {
                s.AppendLine("  " + message);
            }
        }

        await File.WriteAllTextAsync(Path.Combine(outDir, "labels-dish-types.csv"), dish.ToString(), encoding, ct);
        await File.WriteAllTextAsync(Path.Combine(outDir, "labels-yield-groups.csv"), yield.ToString(), encoding, ct);
        await File.WriteAllTextAsync(Path.Combine(outDir, "summary.txt"), s.ToString(), encoding, ct);
        await log.WriteLineAsync(s.ToString());
        await log.WriteLineAsync($"Reports: {outDir}");
    }
}

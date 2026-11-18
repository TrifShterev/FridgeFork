using System.Text.RegularExpressions;

namespace FridgeFork.Vision.Benchmark;

/// <summary>One predicted item as the service returned it (validated, lower case).</summary>
internal sealed record PredictedItem(string Name, string Confidence, string Evidence, int Count);

/// <summary>One image sent to one model. A failed call has <c>Ok</c> false, an <c>Error</c> and no items.</summary>
internal sealed record CallRecord(
    string Model,
    bool ImageFirst,
    string File,
    string SceneKind,
    bool HasFood,
    IReadOnlyList<TruthItem> Truth,
    bool Ok,
    string? Error,
    string? ImageQuality,
    IReadOnlyList<PredictedItem> Items,
    long? InputTokens,
    long? OutputTokens,
    decimal? CostUsd,
    double LatencyMs);

/// <summary>A call with the one-to-one matching applied: which predictions and which labelled items were matched.</summary>
internal sealed record ScoredCall(CallRecord Call, bool[] PredictionMatched, bool[] TruthMatched);

/// <summary>The numbers of one group of calls (overall, or one scene kind). Null means "no data for this ratio".</summary>
internal sealed record Metrics(
    int Images,
    int OkCalls,
    double? OkRate,
    int Predictions,
    int TruePositives,
    int FalsePositives,
    double? Precision,
    int HighConfidencePredictions,
    int HighConfidenceTruePositives,
    double? PrecisionHighConfidence,
    int ClearItems,
    int ClearItemsMatched,
    double? RecallClear,
    int AllItems,
    int AllItemsMatched,
    double? RecallAll,
    double? F1,
    int NoFoodImages,
    int NoFoodFalsePositives,
    double? InventedPerNoFoodImage,
    int NoFoodZeroItemAnswers,
    double? NoFoodZeroItemShare,
    double? LatencyP50Seconds,
    double? LatencyP95Seconds,
    int CostKnownCalls,
    decimal TotalCostUsd,
    double? MeanCostUsd,
    long InputTokens,
    long OutputTokens);

/// <summary>One gate of plan section 14 for one configuration.</summary>
internal sealed record GateResult(string Gate, string Threshold, double? Value, string Verdict, string Note);

/// <summary>
/// The deterministic scoring of plan section 14. The rules are written out in <see cref="Method"/>, which goes at the top of
/// every summary, so a reader can check any number by hand.
/// </summary>
internal static partial class VisionScoring
{
    /// <summary>Scene kinds with fewer images than this are flagged "insufficient data".</summary>
    public const int MinimumImagesPerGate = 10;

    /// <summary>The scoring method, printed verbatim at the top of summary.md.</summary>
    public const string Method = """
        Scoring (deterministic; computed by tests/FridgeFork.Vision.Benchmark/Scoring.cs)

        Names. A name is lower-cased, trimmed and has its spaces collapsed. A trailing plural is then removed:
        "ies" becomes "y" (words longer than 4 letters), "oes" becomes "o", "es" after s, x, ch or sh is removed,
        otherwise a trailing "s" is removed unless the word ends in "ss" (words longer than 2 letters).
        Both the prediction and the label go through the same rule.

        Matching. A prediction matches a labelled item when, after normalising:
          1. it equals the item's name or one of its aliases; or
          2. its last word equals a single-word name or alias of the item (e.g. "red apple" matches "apple"); or
          3. it is a single word and equals the last word of a multi-word name or alias of the item (e.g. "tomato"
             matches "cherry tomato").
        Matching is one-to-one and greedy: labelled items are visited clear first (then partial, in label order), and each
        takes the first still-unmatched prediction (in the order the model returned them) that matches it.

        Counts. TP = predictions matched to any labelled item. FP = predictions matched to none. Only OK calls contribute
        predictions. Failed calls contribute no predictions, but their labelled items count as unmatched in every recall.
        Precision = TP / (TP + FP). Recall (clear) = matched clear items / clear items; recall (all) likewise over all items.
        F1 = 2 x precision x recall (clear) / (precision + recall (clear)).
        Precision (high confidence) uses only predictions the model marked high.
        Invented items per no-food photo = mean FP count over photos labelled hasFood=false (a failed call counts as 0).
        Zero-item share = no-food photos answered OK with no items / no-food photos.
        OK-call rate = OK calls / all calls (a call is OK when the service returns a schema-valid answer).
        Latency p50 and p95 are nearest-rank over every call, in seconds (wall clock around the service call).
        Cost is the provider's usage.cost, summed over calls that reported one. A failed call reports no cost.
        Mean cost = total cost / calls that reported a cost.
        """;

    private static readonly Regex Whitespace = MatchWhitespace();

    /// <summary>The normalised form used by the matching rules.</summary>
    public static string Normalise(string text)
    {
        var s = Whitespace.Replace(text.Trim().ToLowerInvariant(), " ");
        if (s.Length > 4 && s.EndsWith("ies", StringComparison.Ordinal))
        {
            return s[..^3] + "y";
        }

        if (s.Length > 3 && s.EndsWith("oes", StringComparison.Ordinal))
        {
            return s[..^2];
        }

        if (s.Length > 3 && s.EndsWith("es", StringComparison.Ordinal) && EndsSibilantBeforeEs(s))
        {
            return s[..^2];
        }

        if (s.Length > 2 && s.EndsWith('s') && !s.EndsWith("ss", StringComparison.Ordinal))
        {
            return s[..^1];
        }

        return s;
    }

    /// <summary>Matching rules 1 to 3 for one prediction against one labelled item.</summary>
    public static bool Matches(string predictionName, TruthItem truth)
    {
        var prediction = Normalise(predictionName);
        var names = new[] { truth.Name }.Concat(truth.Aliases).Select(Normalise).Where(name => name.Length > 0).Distinct().ToArray();

        // Rule 1: equal to the name or an alias.
        if (names.Contains(prediction, StringComparer.Ordinal))
        {
            return true;
        }

        var predictionIsSingleWord = !prediction.Contains(' ', StringComparison.Ordinal);
        foreach (var name in names)
        {
            var nameIsSingleWord = !name.Contains(' ', StringComparison.Ordinal);

            // Rule 2: the prediction's last word is a single-word name or alias.
            if (nameIsSingleWord && LastWord(prediction) == name)
            {
                return true;
            }

            // Rule 3: a one-word prediction is the last word of a multi-word name or alias.
            if (predictionIsSingleWord && !nameIsSingleWord && LastWord(name) == prediction)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Greedy one-to-one matching of one call: clear labelled items first, then partial, each in label order.</summary>
    public static ScoredCall Score(CallRecord call)
    {
        var predictionMatched = new bool[call.Items.Count];
        var truthMatched = new bool[call.Truth.Count];
        if (!call.Ok)
        {
            return new ScoredCall(call, predictionMatched, truthMatched);
        }

        var visitOrder = call.Truth
            .Select((truth, index) => (truth, index))
            .OrderBy(pair => pair.truth.Certainty == "clear" ? 0 : 1)
            .ThenBy(pair => pair.index);

        foreach (var (truth, truthIndex) in visitOrder)
        {
            for (var p = 0; p < call.Items.Count; p++)
            {
                if (!predictionMatched[p] && Matches(call.Items[p].Name, truth))
                {
                    predictionMatched[p] = true;
                    truthMatched[truthIndex] = true;
                    break;
                }
            }
        }

        return new ScoredCall(call, predictionMatched, truthMatched);
    }

    /// <summary>The metrics of a group of scored calls.</summary>
    public static Metrics Aggregate(IReadOnlyList<ScoredCall> rows)
    {
        var images = rows.Count;
        var okCalls = 0;
        var predictions = 0;
        var truePositives = 0;
        var highPredictions = 0;
        var highTruePositives = 0;
        var clearItems = 0;
        var clearMatched = 0;
        var allItems = 0;
        var allMatched = 0;
        var noFoodImages = 0;
        var noFoodFalsePositives = 0;
        var noFoodZeroAnswers = 0;
        var costKnown = 0;
        decimal totalCost = 0;
        long inputTokens = 0;
        long outputTokens = 0;
        var latencies = new List<double>(rows.Count);

        foreach (var row in rows)
        {
            var call = row.Call;
            latencies.Add(call.LatencyMs);

            for (var t = 0; t < call.Truth.Count; t++)
            {
                allItems++;
                if (row.TruthMatched[t])
                {
                    allMatched++;
                }

                if (call.Truth[t].Certainty == "clear")
                {
                    clearItems++;
                    if (row.TruthMatched[t])
                    {
                        clearMatched++;
                    }
                }
            }

            if (call.Ok)
            {
                okCalls++;
                inputTokens += call.InputTokens ?? 0;
                outputTokens += call.OutputTokens ?? 0;
                for (var p = 0; p < call.Items.Count; p++)
                {
                    predictions++;
                    if (row.PredictionMatched[p])
                    {
                        truePositives++;
                    }

                    if (call.Items[p].Confidence == "high")
                    {
                        highPredictions++;
                        if (row.PredictionMatched[p])
                        {
                            highTruePositives++;
                        }
                    }
                }
            }

            if (!call.HasFood)
            {
                noFoodImages++;
                if (call.Ok)
                {
                    // A no-food photo has no labelled items, so every prediction on it is invented.
                    noFoodFalsePositives += call.Items.Count;
                    if (call.Items.Count == 0)
                    {
                        noFoodZeroAnswers++;
                    }
                }
            }

            if (call.CostUsd is { } cost)
            {
                costKnown++;
                totalCost += cost;
            }
        }

        var precision = Ratio(truePositives, predictions);
        var recallClear = Ratio(clearMatched, clearItems);
        return new Metrics(
            Images: images,
            OkCalls: okCalls,
            OkRate: Ratio(okCalls, images),
            Predictions: predictions,
            TruePositives: truePositives,
            FalsePositives: predictions - truePositives,
            Precision: precision,
            HighConfidencePredictions: highPredictions,
            HighConfidenceTruePositives: highTruePositives,
            PrecisionHighConfidence: Ratio(highTruePositives, highPredictions),
            ClearItems: clearItems,
            ClearItemsMatched: clearMatched,
            RecallClear: recallClear,
            AllItems: allItems,
            AllItemsMatched: allMatched,
            RecallAll: Ratio(allMatched, allItems),
            F1: precision is { } precisionValue && recallClear is { } recallValue && precisionValue + recallValue > 0 ? 2 * precisionValue * recallValue / (precisionValue + recallValue) : null,
            NoFoodImages: noFoodImages,
            NoFoodFalsePositives: noFoodFalsePositives,
            InventedPerNoFoodImage: noFoodImages == 0 ? null : (double)noFoodFalsePositives / noFoodImages,
            NoFoodZeroItemAnswers: noFoodZeroAnswers,
            NoFoodZeroItemShare: Ratio(noFoodZeroAnswers, noFoodImages),
            LatencyP50Seconds: Percentile(latencies, 0.50),
            LatencyP95Seconds: Percentile(latencies, 0.95),
            CostKnownCalls: costKnown,
            TotalCostUsd: totalCost,
            MeanCostUsd: costKnown == 0 ? null : (double)(totalCost / costKnown),
            InputTokens: inputTokens,
            OutputTokens: outputTokens);
    }

    /// <summary>The metrics per scene kind, in report order. Scene kinds with no image are left out.</summary>
    public static Dictionary<string, Metrics> AggregateByScene(IReadOnlyList<ScoredCall> rows)
    {
        var result = new Dictionary<string, Metrics>(StringComparer.Ordinal);
        var groups = rows.GroupBy(row => row.Call.SceneKind, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        foreach (var sceneKind in GroundTruthLoader.SceneKindOrder.Concat(groups.Keys.Except(GroundTruthLoader.SceneKindOrder, StringComparer.Ordinal)))
        {
            if (groups.TryGetValue(sceneKind, out var group))
            {
                result[sceneKind] = Aggregate(group);
            }
        }

        return result;
    }

    /// <summary>The six gates of plan section 14. A gate with no data is "n/a", never a pass.</summary>
    public static IReadOnlyList<GateResult> Gates(Metrics overall, IReadOnlyDictionary<string, Metrics> perScene)
    {
        perScene.TryGetValue("home_table", out var homeTable);
        perScene.TryGetValue("home_fridge_open", out var fridgeOpen);

        return
        [
            Gate("OK-call rate (schema-valid answers)", ">= 99%", overall.OkRate, value => value >= 0.99, overall.Images, string.Empty),
            Gate("Precision, high-confidence predictions", ">= 95%", overall.PrecisionHighConfidence, value => value >= 0.95, overall.HighConfidencePredictions, "proxy for the Ready tier until the catalogue resolver exists"),
            Gate("Recall (clear items), home_table", ">= 75%", homeTable?.RecallClear, value => value >= 0.75, homeTable?.Images ?? 0, string.Empty),
            Gate("Recall (clear items), home_fridge_open", ">= 55%", fridgeOpen?.RecallClear, value => value >= 0.55, fridgeOpen?.Images ?? 0, string.Empty),
            Gate("Invented items per no-food photo", "<= 0.3", overall.InventedPerNoFoodImage, value => value <= 0.3, overall.NoFoodImages, string.Empty),
            Gate("Latency p95", "<= 20 s", overall.LatencyP95Seconds, value => value <= 20, overall.Images, string.Empty),
        ];
    }

    private static GateResult Gate(string name, string threshold, double? value, Func<double, bool> passes, int n, string note)
    {
        var flag = n < MinimumImagesPerGate ? $"insufficient data (n={n})" : string.Empty;
        var fullNote = string.Join("; ", new[] { note, flag }.Where(text => text.Length > 0));
        var verdict = value is not { } measured ? "n/a" : passes(measured) ? "PASS" : "FAIL";
        return new GateResult(name, threshold, value, verdict, fullNote);
    }

    private static double? Ratio(int numerator, int denominator) =>
        denominator == 0 ? null : (double)numerator / denominator;

    /// <summary>Nearest-rank percentile, in seconds. Null with no values.</summary>
    private static double? Percentile(List<double> millisecondValues, double quantile)
    {
        if (millisecondValues.Count == 0)
        {
            return null;
        }

        var sorted = millisecondValues.Order().ToArray();
        var rank = (int)Math.Ceiling(quantile * sorted.Length);
        var index = Math.Clamp(rank - 1, 0, sorted.Length - 1);
        return sorted[index] / 1000d;
    }

    private static bool EndsSibilantBeforeEs(string s)
    {
        if (s[^3] is 's' or 'x')
        {
            return true;
        }

        return s.Length >= 4 && (s[^4..^2] == "ch" || s[^4..^2] == "sh");
    }

    private static string LastWord(string s) => s[(s.LastIndexOf(' ') + 1)..];

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex MatchWhitespace();
}

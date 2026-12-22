using System.Text;
using System.Text.Json;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Importer.Pipeline;

namespace FridgeFork.Importer.Servings;

// Servings verification staging (nutrition plan section 5.6), under <staging>/servings/:
//   inputs.jsonl   what was sent (or is about to be sent) to the model, plus the value the recipe had then; the poll of an open batch needs the identical request
//   answers.jsonl  the answers (explicit yield from the text, or the model's verdict); written only after a successful call, never applied here
//   batches.json   open provider batches
// The recipe's current servings value is staged only for the report and the 50 % guard; it is never part of RecipeServingsInput.

/// <summary>A request staged for the model. <c>Current</c> is for the report only and is never sent.</summary>
internal sealed record ServingsStagedInput(RecipeServingsInput Input, int Current, string Scope, string Title);

/// <summary>
/// One answer. <c>Origin</c> is <c>text</c> (explicit yield found by <see cref="ExplicitYieldParser"/>, no AI) or <c>ai</c>.
/// <c>Current</c> is the recipe's servings when it was verified (the "old value").
/// </summary>
internal sealed record ServingsAnswer(
    string Key,
    int Servings,
    string Evidence,
    string Confidence,
    string Reason,
    string Origin,
    string Scope,
    int Current,
    string Title)
{
    public const string OriginText = "text";
    public const string OriginAi = "ai";

    [System.Text.Json.Serialization.JsonIgnore]
    public bool FromText => Origin == OriginText;
}

internal sealed record ServingsBatchState(string BatchId, List<string> Keys, DateTimeOffset SubmittedAt);

internal sealed record ServingsBatchFile(List<ServingsBatchState> Open);

internal sealed class ServingsStaging(Staging staging)
{
    public string Root { get; } = Path.Combine(staging.Root, "servings");

    public JsonlStore<ServingsStagedInput> Inputs => new(Path.Combine(Root, "inputs.jsonl"), i => i.Input.Key);

    public JsonlStore<ServingsAnswer> Answers => new(Path.Combine(Root, "answers.jsonl"), a => a.Key);

    public string ReportPath => Path.Combine(staging.Root, "servings-report.csv");

    private string BatchesPath => Path.Combine(Root, "batches.json");

    public ServingsBatchFile LoadBatches()
    {
        if (!File.Exists(BatchesPath))
        {
            return new ServingsBatchFile([]);
        }

        try
        {
            return JsonSerializer.Deserialize<ServingsBatchFile>(File.ReadAllText(BatchesPath, Encoding.UTF8), StagingJson.Options) ?? new ServingsBatchFile([]);
        }
        catch (JsonException)
        {
            return new ServingsBatchFile([]);
        }
    }

    public void SaveBatches(ServingsBatchFile file)
    {
        Directory.CreateDirectory(Root);
        if (file.Open.Count == 0)
        {
            if (File.Exists(BatchesPath))
            {
                File.Delete(BatchesPath);
            }

            return;
        }

        var temp = BatchesPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(file, StagingJson.Options), new UTF8Encoding(false));
        File.Move(temp, BatchesPath, overwrite: true);
    }
}

internal static class ServingsScope
{
    public const string Kaggle = "kaggle";
    public const string GotvachDefault = "gotvach-default";
    public const string All = "all";

    public static bool IsValid(string? scope) => scope is Kaggle or GotvachDefault or All;
}

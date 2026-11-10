using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FridgeFork.Importer.Pipeline;

// Pipeline state between stages. Everything lives under the git-ignored .local/importer/ folder as JSON lines:
// resumable, appended after every AI batch, and never in FridgeFork tables. It holds only AI results (classification,
// translations) and failure bookkeeping. Old rewritten-recipes.jsonl files are no longer read (safe to delete).

internal sealed record ClassifiedRecipe(string Key, string Course, string Cuisine, string Difficulty);

internal sealed record ClassifiedProduct(string Key, string Name, string Category, bool IsPantryStaple);

// SourceHash: the MappedRecipe.SourceHash the draft was made from. Null (drafts made from rewritten text) counts as stale.
internal sealed record TranslatedRecipeRecord(string Key, string Lang, string Title, string? Description, List<string> Notes, List<string> Steps, string? SourceHash = null);

// Diet classification staging. Keys are "p"/"r" + the FridgeFork row id (32 hex digits); Traits are ProductDietTraits enum names.
internal sealed record ClassifiedProductDiet(string Key, List<string> Traits);

internal sealed record ClassifiedRecipeDiet(string Key, bool IsMediterranean);

internal sealed record TranslatedProductRecord(string Key, string Lang, string Name, List<string> Synonyms);

internal sealed record SelectionFile(int Count, List<string> Keys);

// English CSV import (csv/ staging folder): the structurer's answer for one recipe. InputHash = CsvRecipeRow.InputHash it was made from.
internal sealed record StructuredRowRecord(string Product, decimal? Amount, decimal? AmountMax, string Unit, bool Optional, string? Note, bool Skip);

internal sealed record StructuredRecipeRecord(string Key, string Course, string Cuisine, string Difficulty, int TotalMinutes, int BaseServings, List<StructuredRowRecord> Rows, string InputHash);

internal sealed record FailureRecord(string Stage, string Unit, string Reason, string Detail, int Attempts, bool Permanent);

internal static class StagingJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };
}

/// <summary>An append-only JSON-lines file keyed by <c>keyOf</c>; the last line for a key wins.</summary>
internal sealed class JsonlStore<T>(string path, Func<T, string> keyOf)
{
    public string FilePath { get; } = path;

    public Dictionary<string, T> LoadAll()
    {
        var all = new Dictionary<string, T>(StringComparer.Ordinal);
        if (!File.Exists(FilePath))
        {
            return all;
        }

        foreach (var line in File.ReadLines(FilePath, Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var item = JsonSerializer.Deserialize<T>(line, StagingJson.Options);
                if (item is not null)
                {
                    all[keyOf(item)] = item;
                }
            }
            catch (JsonException)
            {
                // A line cut off by a crash: ignore it, the key is simply redone.
            }
        }

        return all;
    }

    // One lock for all stores: stages run batches concurrently and every store is a fresh instance, so it cannot live on the instance.
    private static readonly object AppendLock = new();

    public void Append(IEnumerable<T> items)
    {
        lock (AppendLock)
        {
            AppendCore(items);
        }
    }

    private void AppendCore(IEnumerable<T> items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);

        // A crash can leave a half-written last line without a newline: end it first so the next record stays on its own line.
        var needsNewline = false;
        if (File.Exists(FilePath))
        {
            using var probe = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (probe.Length > 0)
            {
                probe.Seek(-1, SeekOrigin.End);
                needsNewline = probe.ReadByte() != '\n';
            }
        }

        using var stream = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        if (needsNewline)
        {
            writer.Write('\n');
        }

        foreach (var item in items)
        {
            writer.Write(JsonSerializer.Serialize(item, StagingJson.Options));
            writer.Write('\n');
        }

        writer.Flush();
        stream.Flush(flushToDisk: true);
    }
}

/// <summary>Failure bookkeeping per (stage, unit), persisted after every batch. Attempts survive restarts.</summary>
internal sealed class FailureStore
{
    private readonly string _path;
    private readonly Dictionary<string, FailureRecord> _records = new(StringComparer.Ordinal);

    public FailureStore(string path)
    {
        _path = path;
        if (!File.Exists(path))
        {
            return;
        }

        foreach (var line in File.ReadLines(path, Encoding.UTF8))
        {
            // Failures of the dropped "rewrite" stage (old staging data) are ignored and disappear on the next save.
            if (!string.IsNullOrWhiteSpace(line) && JsonSerializer.Deserialize<FailureRecord>(line, StagingJson.Options) is { } record && record.Stage != "rewrite")
            {
                _records[Id(record.Stage, record.Unit)] = record;
            }
        }
    }

    public IEnumerable<FailureRecord> All => _records.Values;

    public FailureRecord? Get(string stage, string unit) => _records.GetValueOrDefault(Id(stage, unit));

    public int Attempts(string stage, string unit) => Get(stage, unit)?.Attempts ?? 0;

    public bool IsPermanent(string stage, string unit) => Get(stage, unit)?.Permanent ?? false;

    public bool IsExhausted(string stage, string unit) => Get(stage, unit) is { } r && (r.Permanent || r.Attempts >= AiStageRunner.MaxAttempts);

    public void RecordFailure(string stage, string unit, string reason, string detail, bool permanent)
    {
        var attempts = Attempts(stage, unit) + 1;
        _records[Id(stage, unit)] = new FailureRecord(stage, unit, reason, Shorten(detail), attempts, permanent);
    }

    public void Clear(string stage, string unit) => _records.Remove(Id(stage, unit));

    /// <summary>Forgets the retryable (non-permanent) failures of a stage so they get fresh attempts.</summary>
    public int ResetRetryable(string stage)
    {
        var ids = _records.Where(p => p.Value.Stage == stage && !p.Value.Permanent).Select(p => p.Key).ToList();
        foreach (var id in ids)
        {
            _records.Remove(id);
        }

        return ids.Count;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        File.WriteAllLines(
            temp,
            _records.Values.OrderBy(r => r.Stage, StringComparer.Ordinal).ThenBy(r => r.Unit, StringComparer.Ordinal)
                .Select(r => JsonSerializer.Serialize(r, StagingJson.Options)),
            new UTF8Encoding(false));
        File.Move(temp, _path, overwrite: true);
    }

    private static string Id(string stage, string unit) => stage + "\u001f" + unit;

    private static string Shorten(string detail) => detail.Length <= 300 ? detail : detail[..300];
}

/// <summary>
/// One open provider batch of the resumable translate flow. Kind is "recipes" or "products". The covered work is
/// Keys x Languages (ISO codes), with Keys in the exact order they were submitted (the poll needs the same order).
/// </summary>
internal sealed record BatchRecord(string BatchId, string Kind, DateTimeOffset SubmittedAt, string Status, List<string> Keys, List<string> Languages)
{
    public const string Recipes = "recipes";
    public const string Products = "products";

    /// <summary>The per-key rows: (key, target language).</summary>
    public IEnumerable<(string Key, string Lang)> Rows => Keys.SelectMany(k => Languages.Select(l => (k, l)));
}

/// <summary>The open batches, persisted as one small JSON file (rewritten atomically) so a later run can resume them.</summary>
internal sealed class BatchStore(string path)
{
    private List<BatchRecord>? _records;

    public IReadOnlyList<BatchRecord> All => Load();

    public void Upsert(BatchRecord record)
    {
        var list = Load();
        list.RemoveAll(r => r.BatchId == record.BatchId);
        list.Add(record);
        Save();
    }

    public void Remove(string batchId)
    {
        Load().RemoveAll(r => r.BatchId == batchId);
        Save();
    }

    private List<BatchRecord> Load()
    {
        if (_records is not null)
        {
            return _records;
        }

        _records = [];
        if (File.Exists(path))
        {
            try
            {
                _records = JsonSerializer.Deserialize<List<BatchRecord>>(File.ReadAllText(path, Encoding.UTF8), StagingJson.Options) ?? [];
            }
            catch (JsonException)
            {
                _records = [];
            }
        }

        return _records;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(Load(), StagingJson.Options), new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>All pipeline files under one folder.</summary>
internal sealed class Staging(string directory)
{
    public string Root { get; } = directory;

    public JsonlStore<ClassifiedRecipe> ClassifiedRecipes => new(Path.Combine(Root, "classified-recipes.jsonl"), r => r.Key);

    public JsonlStore<StructuredRecipeRecord> StructuredRecipes => new(Path.Combine(Root, "structured-recipes.jsonl"), r => r.Key);

    public JsonlStore<ClassifiedProduct> ClassifiedProducts => new(Path.Combine(Root, "classified-products.jsonl"), p => p.Key);

    public JsonlStore<ClassifiedProductDiet> ProductDiets => new(Path.Combine(Root, "classified-product-diets.jsonl"), p => p.Key);

    public JsonlStore<ClassifiedRecipeDiet> RecipeDiets => new(Path.Combine(Root, "classified-recipe-diets.jsonl"), r => r.Key);

    public JsonlStore<TranslatedRecipeRecord> RecipeTranslations => new(Path.Combine(Root, "translated-recipes.jsonl"), r => r.Key + "|" + r.Lang);

    public JsonlStore<TranslatedProductRecord> ProductTranslations => new(Path.Combine(Root, "translated-products.jsonl"), r => r.Key + "|" + r.Lang);

    public FailureStore Failures() => new(Path.Combine(Root, "failures.jsonl"));

    public BatchStore Batches() => new(Path.Combine(Root, "translate-batches.json"));

    private string SelectionPath => Path.Combine(Root, "selection.json");

    public SelectionFile? LoadSelection() =>
        File.Exists(SelectionPath) ? JsonSerializer.Deserialize<SelectionFile>(File.ReadAllText(SelectionPath, Encoding.UTF8), StagingJson.Options) : null;

    public void SaveSelection(SelectionFile selection)
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(SelectionPath, JsonSerializer.Serialize(selection, StagingJson.Options), new UTF8Encoding(false));
    }
}

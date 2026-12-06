using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing.Testing;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

// Manual translation-quality benchmark (docs/ai-model-management-plan.md). Not part of FridgeFork.sln, dotnet test or CI.
// REAL, PAID OpenRouter calls. Refuses to run unless FRIDGEFORK_TRANSLATION_BENCHMARK=1 is set. See README.md.
const string EnableVariable = "FRIDGEFORK_TRANSLATION_BENCHMARK";

if (Environment.GetEnvironmentVariable(EnableVariable) != "1")
{
    Console.Error.WriteLine($"The translation benchmark is manual and makes real, paid OpenRouter calls. Set {EnableVariable}=1 to run it.");
    return 2;
}

Options options;
try
{
    options = Options.Parse(args);
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}

if (options.Help)
{
    Console.WriteLine(Options.Usage);
    return 0;
}

try
{
    return await Runner.RunAsync(options);
}
catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException or OperationCanceledException or DbUpdateException or Microsoft.Data.SqlClient.SqlException)
{
    // The message only: no stack trace, so nothing from the configuration is echoed.
    Console.Error.WriteLine(ex.Message);
    return 1;
}

internal sealed record Options(string Model, string? Judge, int Count, string? Database, string? Out, bool Help)
{
    public const string Usage = """
        FridgeFork translation benchmark. Manual use only; makes REAL, PAID OpenRouter calls (N recipes x 2 languages, plus N judge calls with --judge).

          $env:FRIDGEFORK_TRANSLATION_BENCHMARK = "1"
          dotnet run --project tests/FridgeFork.Translation.Benchmark -c QA -- --model <slug> [--count N] [--db <connection string>] [--judge <slug>] [--out <dir>]

          --model   the model slug to benchmark (sent as the instant translation model, no fallback).
          --count   how many Reviewed BG->EN/FI recipes to translate (default 10, at most 50).
          --db      connection string of the database to read Reviewed recipes from (or env FRIDGEFORK_TRANSLATION_BENCHMARK_DB).
          --judge   OPTIONAL: a model slug that rates the naturalness of each Finnish text from 1 to 5 (extra paid calls; off by default).
          --out     where to write summary.json (default .local/translation-benchmark/<timestamp>).
        """;

    public static Options Parse(string[] args)
    {
        string? model = null, judge = null, db = null, output = null;
        var count = 10;
        var help = false;
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            switch (args[i])
            {
                case "--model": model = Next(); break;
                case "--judge": judge = Next(); break;
                case "--db": db = Next(); break;
                case "--out": output = Next(); break;
                case "--count":
                    count = int.TryParse(Next(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 50
                        ? n
                        : throw new ArgumentException("--count must be 1..50.");
                    break;
                case "--help" or "-h": help = true; break;
                default: throw new ArgumentException($"Unknown option {args[i]}. Use --help.");
            }
        }

        if (!help && string.IsNullOrWhiteSpace(model))
        {
            throw new ArgumentException("--model is required. Use --help.");
        }

        db ??= Environment.GetEnvironmentVariable("FRIDGEFORK_TRANSLATION_BENCHMARK_DB");
        return new Options(model ?? string.Empty, judge, count, db, output, help);
    }
}

internal sealed record Sample(string Key, RecipeText Bg, RecipeText En, RecipeText Fi);

internal sealed record Row(string Key, string Language, bool Accepted, double? IngredientAccuracy, double? NumberPreservation, double? LengthRatio, int? Judge, string? Failure);

internal static partial class Runner
{
    [GeneratedRegex(@"\d+(?:[.,]\d+)?")]
    private static partial Regex Number();

    public static async Task<int> RunAsync(Options options)
    {
        if (string.IsNullOrWhiteSpace(options.Database))
        {
            throw new InvalidOperationException("Give the database to read Reviewed recipes from: --db or FRIDGEFORK_TRANSLATION_BENCHMARK_DB.");
        }

        var repoRoot = FindRepoRoot();
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        var samples = await LoadSamplesAsync(options.Database, options.Count, cancellation.Token);
        if (samples.Count == 0)
        {
            throw new InvalidOperationException("No recipe has Reviewed EN and FI translations in that database.");
        }

        Console.Error.WriteLine($"{samples.Count} reviewed recipes; model {options.Model}; judge {(options.Judge ?? "off")}. Real, paid calls follow.");
        var configuration = new ConfigurationBuilder()
            .AddUserSecrets(UserSecretsId(repoRoot))
            .AddEnvironmentVariables()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ai:Provider"] = "OpenRouter",
                ["Ai:OpenRouter:InstantModel"] = options.Model,
                // One model at a time, no fallback: a failure stays a failure.
                ["Ai:OpenRouter:FallbackModel"] = string.Empty,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddAi(configuration);
        using var provider = services.BuildServiceProvider(validateScopes: true);
        var translation = provider.GetRequiredService<ITranslationService>();

        var request = new RecipeTranslationBatchRequest(
            [.. samples.Select(s => new RecipeTranslationSource(s.Key, s.Bg))],
            [TranslationLanguage.En, TranslationLanguage.Fi]);
        var result = await translation.TranslateRecipesAsync(request, cancellation.Token);

        var rows = new List<Row>();
        foreach (var sample in samples)
        {
            foreach (var (language, reference) in new[] { (TranslationLanguage.En, sample.En), (TranslationLanguage.Fi, sample.Fi) })
            {
                var done = result.Items.FirstOrDefault(i => i.Key == sample.Key && i.Language == language);
                if (done is null)
                {
                    var failure = result.Failures.FirstOrDefault(f => f.Key == sample.Key && f.Language == language);
                    rows.Add(new Row(sample.Key, language.ToString(), false, null, null, null, null, failure is null ? "missing" : $"{failure.Reason}: {failure.Detail}"));
                    continue;
                }

                int? judged = null;
                if (options.Judge is not null && language == TranslationLanguage.Fi)
                {
                    judged = await JudgeAsync(provider.GetRequiredService<IStructuredAiClient>(), options.Judge, done.Text, cancellation.Token);
                }

                rows.Add(new Row(
                    sample.Key,
                    language.ToString(),
                    true,
                    AiIngredientAccuracy.Score(reference.IngredientNames, done.Text.IngredientNames),
                    NumberPreservation(sample.Bg, done.Text),
                    LengthRatio(sample.Bg, done.Text),
                    judged,
                    null));
            }
        }

        Report(options, rows, result.Usage);
        var outDir = options.Out ?? Path.Combine(repoRoot, ".local", "translation-benchmark", DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(outDir);
        await File.WriteAllTextAsync(
            Path.Combine(outDir, "summary.json"),
            JsonSerializer.Serialize(new { options.Model, options.Judge, Rows = rows, Usage = result.Usage }, new JsonSerializerOptions { WriteIndented = true }),
            cancellation.Token);
        Console.Error.WriteLine($"Wrote {Path.Combine(outDir, "summary.json")}");
        return 0;
    }

    private static async Task<List<Sample>> LoadSamplesAsync(string connectionString, int count, CancellationToken ct)
    {
        var builder = new DbContextOptionsBuilder<FridgeForkDbContext>();
        builder.UseFridgeForkSqlServer(connectionString, enableRetryOnFailure: false);
        await using var db = new FridgeForkDbContext(builder.Options);

        var recipes = await db.Recipes.AsNoTracking()
            .Where(r => r.DeletedAt == null
                && r.Translations.Count(t => t.Lang == Language.En && t.Status == TranslationStatus.Reviewed) == 1
                && r.Translations.Count(t => t.Lang == Language.Fi && t.Status == TranslationStatus.Reviewed) == 1
                && r.Translations.Any(t => t.Lang == Language.Bg))
            .OrderBy(r => r.Id)
            .Take(count)
            .Select(r => new
            {
                r.Id,
                r.ExternalId,
                Translations = r.Translations.Select(t => new { t.Lang, t.Title, t.Description }).ToList(),
                Ingredients = r.Ingredients.OrderBy(i => i.Position).Select(i => i.Translations.Select(t => new { t.Lang, t.Note }).ToList()).ToList(),
                Steps = r.Steps.OrderBy(s => s.Order).Select(s => s.Translations.Select(t => new { t.Lang, t.Text }).ToList()).ToList(),
            })
            .ToListAsync(ct);


        var samples = new List<Sample>();
        foreach (var r in recipes)
        {
            RecipeText? Build(Language language)
            {
                var head = r.Translations.FirstOrDefault(t => t.Lang == language);
                if (head is null)
                {
                    return null;
                }

                var ingredients = r.Ingredients.Select(i => i.FirstOrDefault(t => t.Lang == language)?.Note).ToList();
                var steps = r.Steps.Select(s => s.FirstOrDefault(t => t.Lang == language)?.Text).ToList();
                if (ingredients.Any(string.IsNullOrWhiteSpace) || steps.Any(string.IsNullOrWhiteSpace) || ingredients.Count == 0 || steps.Count == 0)
                {
                    return null;
                }

                return new RecipeText(head.Title, head.Description, [.. ingredients.Select(x => x!)], [.. steps.Select(x => x!)]);
            }

            var bg = Build(Language.Bg);
            var en = Build(Language.En);
            var fi = Build(Language.Fi);
            if (bg is not null && en is not null && fi is not null)
            {
                samples.Add(new Sample(r.ExternalId is { Length: > 0 } ext && ext.Length <= 64 ? ext : r.Id.ToString("N"), bg, en, fi));
            }
        }

        return samples;
    }

    private static double NumberPreservation(RecipeText source, RecipeText translated)
    {
        var expected = Numbers(source);
        if (expected.Count == 0)
        {
            return 1d;
        }

        var actual = Numbers(translated);
        var kept = 0;
        foreach (var n in expected)
        {
            if (actual.Remove(n))
            {
                kept++;
            }
        }

        return (double)kept / expected.Count;
    }

    private static List<string> Numbers(RecipeText text) =>
        [.. text.Steps.Concat(text.IngredientNames).Append(text.Title).SelectMany(t => Number().Matches(t).Select(m => m.Value.Replace(',', '.')))];

    private static double LengthRatio(RecipeText source, RecipeText translated) =>
        source.CharacterCount == 0 ? 0 : (double)translated.CharacterCount / source.CharacterCount;

    private static async Task<int?> JudgeAsync(IStructuredAiClient client, string judgeSlug, RecipeText finnish, CancellationToken ct)
    {
        var schema = AiSchema.ObjectOf(new AiSchemaProperty("score", AiSchema.OneOf(["1", "2", "3", "4", "5"])));
        var text = string.Join("\n", [finnish.Title, finnish.Description ?? string.Empty, .. finnish.IngredientNames, .. finnish.Steps]);
        var request = new AiJsonRequest(
            AiTask.TranslateRecipes,
            "You rate how natural a Finnish recipe text sounds to a native Finnish cook, from 1 (machine-like, wrong words) to 5 (fully natural). Answer only the JSON.",
            text,
            schema,
            200,
            AiModelTier.Test,
            ModelOverride: new AiModelOverride(judgeSlug, FeatureKey: "translate-recipes"));
        try
        {
            var response = await client.GenerateJsonAsync(request, ct);
            using var document = JsonDocument.Parse(response.Json);
            return int.Parse(document.RootElement.GetProperty("score").GetString()!, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is AiClientException or JsonException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }

    private static void Report(Options options, List<Row> rows, AiUsage usage)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Model {options.Model}: {rows.Count} translations, {rows.Count(r => r.Accepted)} accepted, usage {usage.Calls} calls, {usage.InputTokens} in / {usage.OutputTokens} out tokens, cost {usage.CostUsd?.ToString("F4", CultureInfo.InvariantCulture) ?? "n/a"} USD.");
        foreach (var language in new[] { "En", "Fi" })
        {
            var ok = rows.Where(r => r.Language == language && r.Accepted).ToList();
            if (ok.Count == 0)
            {
                sb.AppendLine($"  {language}: nothing accepted.");
                continue;
            }

            string Avg(Func<Row, double?> f) => ok.Select(f).Where(v => v.HasValue).Select(v => v!.Value).DefaultIfEmpty(double.NaN).Average().ToString("0.000", CultureInfo.InvariantCulture);
            sb.AppendLine($"  {language}: AiIngredientAccuracy {Avg(r => r.IngredientAccuracy)}, number preservation {Avg(r => r.NumberPreservation)}, length ratio {Avg(r => r.LengthRatio)}" + (language == "Fi" && options.Judge is not null ? $", naturalness {Avg(r => r.Judge)}" : string.Empty));
        }

        Console.WriteLine(sb.ToString());
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "FridgeFork.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("FridgeFork.sln not found above the benchmark.");
    }

    private static string UserSecretsId(string repoRoot)
    {
        var csproj = File.ReadAllText(Path.Combine(repoRoot, "src", "FridgeFork.Api", "FridgeFork.Api.csproj"));
        var match = Regex.Match(csproj, @"<UserSecretsId>\s*([^<\s]+)\s*</UserSecretsId>", RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value : throw new InvalidOperationException("src/FridgeFork.Api has no UserSecretsId.");
    }
}

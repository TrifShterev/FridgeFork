using System.Globalization;
using System.Text;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Nutrition;

/// <summary>
/// <c>classify-dish-types [--ai] [--ai-scope all|high-medium] [--dry-run]</c> (final-weight plan section 2.4): the rules over every recipe
/// that is not soft-deleted, then with --ai the model for the unsure ones (with high-medium: only those whose nutrition is High or Medium). Admin labels are never touched. Idempotent; AI answers are saved slice by slice.
/// </summary>
internal sealed class DishTypeStage(Staging staging, IDishTypeClassifier? classifier, TextWriter log)
{
    private const int ReadSize = 1000;
    private const int Slice = 250;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    internal sealed class Row
    {
        public required Guid RecipeId { get; init; }

        public string? ExternalId { get; init; }

        public required string Title { get; init; }

        public Course? Course { get; init; }

        public string? Category { get; init; }

        public required DishRuleResult Rule { get; init; }

        public Label<DishType> Current { get; init; }

        public Label<DishType> Next { get; set; }
    }

    public async Task<int> RunAsync(FridgeForkDbContext db, bool ai, bool highMediumOnly, bool dryRun, CancellationToken ct)
    {
        var rows = await ReadAsync(db, ct);
        foreach (var row in rows)
        {
            row.Next = LabelPolicy.AfterRules(row.Current, row.Rule.DishType);
        }

        if (dryRun)
        {
            var path = Path.Combine(staging.Root, "classify-dish-types.csv");
            await WriteCsvAsync(path, rows, ct);
            await log.WriteLineAsync($"Dry run: nothing is written to the database. Report: {path}");
        }
        else
        {
            var changed = await SaveAsync(db, rows.Where(r => r.Next != r.Current).ToList(), ct);
            await log.WriteLineAsync(string.Create(Inv, $"Rules: {changed:N0} recipes changed (no nutrition rows marked stale; run calc-nutrition --all to apply)."));
        }

        var unsure = rows.Where(r => LabelPolicy.NeedsAi(r.Next)).ToList();
        if (ai && highMediumOnly)
        {
            var scope = await HighOrMediumAsync(db, ct);
            var all = unsure.Count;
            unsure = unsure.Where(r => scope.Contains(r.RecipeId)).ToList();
            await log.WriteLineAsync(string.Create(Inv, $"AI scope high-medium: {unsure.Count:N0} of {all:N0} unsure recipes have High or Medium nutrition; the rest are not sent."));
        }

        var stopped = false;
        if (ai && dryRun)
        {
            await log.WriteLineAsync(string.Create(Inv, $"Dry run: would send {unsure.Count:N0} recipes to the AI in {Math.Ceiling(unsure.Count / (double)DishTypeLimits.ChunkSize):N0} calls."));
        }
        else if (ai && unsure.Count > 0)
        {
            stopped = await AskAsync(db, unsure, ct);
        }

        await PrintAsync(db, rows, ct);
        return stopped ? 1 : 0;
    }

    internal static async Task<HashSet<Guid>> HighOrMediumAsync(FridgeForkDbContext db, CancellationToken ct) =>
        (await db.RecipeNutrition.AsNoTracking()
            .Where(n => n.Status == NutritionStatus.High || n.Status == NutritionStatus.Medium)
            .Select(n => n.RecipeId)
            .ToListAsync(ct)).ToHashSet();

    internal static async Task<List<Row>> ReadAsync(FridgeForkDbContext db, CancellationToken ct)
    {
        var recipes = await db.Recipes.AsNoTracking()
            .Where(r => r.DeletedAt == null)
            .OrderBy(r => r.Id)
            .Select(r => new { r.Id, r.ExternalId, r.Course, r.SourceCategory, r.DishType, r.DishTypeSource, r.DishTypeConfidence })
            .ToListAsync(ct);

        var groups = await YieldGroupStage.EffectiveGroupsAsync(db, ct);
        var names = (await db.Products.AsNoTracking()
            .SelectMany(p => p.Translations.Where(t => t.Lang == Language.Bg || t.Lang == Language.En).Select(t => new { p.Id, t.Name }))
            .ToListAsync(ct))
            .ToLookup(t => t.Id, t => t.Name);

        var rows = new List<Row>(recipes.Count);
        foreach (var chunk in recipes.Chunk(ReadSize))
        {
            var ids = chunk.Select(r => r.Id).ToList();
            var titles = (await db.Recipes.AsNoTracking()
                .Where(r => ids.Contains(r.Id))
                .SelectMany(r => r.Translations.Select(t => new { r.Id, t.Lang, t.Title }))
                .ToListAsync(ct))
                .ToLookup(t => t.Id);
            var steps = await ReadStepsAsync(db, ids, ct);
            var lines = (await db.RecipeIngredients.AsNoTracking()
                .Where(i => ids.Contains(i.RecipeId))
                .Select(i => new { i.RecipeId, i.ProductId })
                .ToListAsync(ct))
                .ToLookup(i => i.RecipeId, i => i.ProductId);

            foreach (var r in chunk)
            {
                string? Title(Language lang) => titles[r.Id].FirstOrDefault(t => t.Lang == lang)?.Title;
                var bg = Title(Language.Bg);
                var en = Title(Language.En);
                var products = lines[r.Id].Distinct().ToList();
                rows.Add(new Row
                {
                    RecipeId = r.Id,
                    ExternalId = r.ExternalId,
                    Title = bg ?? en ?? titles[r.Id].FirstOrDefault()?.Title ?? string.Empty,
                    Course = r.Course,
                    Category = r.SourceCategory,
                    Rule = DishTypeRules.Classify(new DishTypeRuleInput(
                        r.Course, r.SourceCategory, bg, en, Texts(steps, r.Id, Language.Bg), Texts(steps, r.Id, Language.En),
                        products.SelectMany(p => names[p]).ToList(),
                        products.Where(groups.ContainsKey).Select(p => groups[p]).ToHashSet())),
                    Current = new Label<DishType>(r.DishType, r.DishTypeSource, r.DishTypeConfidence),
                });
            }
        }

        return rows;
    }

    private static async Task<ILookup<(Guid RecipeId, Language Lang), (int Order, string Text)>> ReadStepsAsync(FridgeForkDbContext db, List<Guid> ids, CancellationToken ct)
    {
        var steps = await db.Set<RecipeStep>().AsNoTracking()
            .Where(s => ids.Contains(s.RecipeId))
            .SelectMany(s => s.Translations.Where(t => t.Lang == Language.Bg || t.Lang == Language.En).Select(t => new { s.RecipeId, s.Order, t.Lang, t.Text }))
            .ToListAsync(ct);
        return steps.ToLookup(s => (s.RecipeId, s.Lang), s => (s.Order, s.Text));
    }

    private static List<string> Texts(ILookup<(Guid RecipeId, Language Lang), (int Order, string Text)> steps, Guid id, Language lang) =>
        steps[(id, lang)].OrderBy(s => s.Order).Select(s => s.Text).ToList();

    /// <summary>
    /// Writes <see cref="Row.Next"/> (never over an Admin label). Labels only: no recipe timestamp and no nutrition row is touched.
    /// The input hash covers the effective dish type, and <c>calc-nutrition --all</c> applies it.
    /// </summary>
    private static async Task<int> SaveAsync(FridgeForkDbContext db, IReadOnlyList<Row> rows, CancellationToken ct)
    {
        var changed = 0;
        foreach (var group in rows.GroupBy(r => r.Next))
        {
            var (value, source, confidence) = (group.Key.Value, group.Key.Source, group.Key.Confidence);
            foreach (var slice in group.Select(r => r.RecipeId).Chunk(ReadSize))
            {
                var ids = slice.ToList();
                changed += await db.Recipes
                    .Where(r => ids.Contains(r.Id) && (r.DishTypeSource == null || r.DishTypeSource != LabelSource.Admin))
                    .ExecuteUpdateAsync(
                        s => s.SetProperty(r => r.DishType, value).SetProperty(r => r.DishTypeSource, source).SetProperty(r => r.DishTypeConfidence, confidence), ct);
            }
        }

        return changed;
    }

    /// <summary>What the model sees of each recipe, keyed by the dictionary's keys and in its order.</summary>
    internal static async Task<List<DishTypeInput>> BuildInputsAsync(FridgeForkDbContext db, Dictionary<string, Row> byKey, CancellationToken ct)
    {
        var ids = byKey.Values.Select(r => r.RecipeId).ToList();
        var steps = await ReadStepsAsync(db, ids, ct);
        var ingredients = (await (from i in db.RecipeIngredients.AsNoTracking()
                                  join p in db.Products.AsNoTracking() on i.ProductId equals p.Id
                                  where ids.Contains(i.RecipeId)
                                  from t in p.Translations
                                  where t.Lang == Language.Bg || t.Lang == Language.En
                                  select new { i.RecipeId, i.Position, t.Lang, t.Name }).ToListAsync(ct))
            .ToLookup(i => i.RecipeId);

        return byKey.Select(p =>
        {
            var r = p.Value;
            var names = ingredients[r.RecipeId]
                .GroupBy(i => i.Position)
                .OrderBy(g => g.Key)
                .Select(g => g.OrderBy(i => i.Lang).First().Name)
                .ToList();
            var texts = Texts(steps, r.RecipeId, Language.Bg);
            return new DishTypeInput(p.Key, r.Title, r.Course?.ToString(), r.Category, names, texts.Count > 0 ? texts : Texts(steps, r.RecipeId, Language.En));
        }).ToList();
    }

    private async Task<bool> AskAsync(FridgeForkDbContext db, List<Row> rows, CancellationToken ct)
    {
        if (classifier is null)
        {
            throw new InvalidOperationException("--ai needs the classifier service.");
        }

        var sent = 0;
        var labelled = 0;
        var unknown = 0;
        var failed = 0;
        var reasons = new SortedDictionary<string, int>(StringComparer.Ordinal);
        try
        {
            foreach (var slice in rows.Chunk(Slice))
            {
                var byKey = slice.Where(r => r.Title.Length > 0).ToDictionary(r => r.RecipeId.ToString("D", Inv), StringComparer.Ordinal);
                if (byKey.Count == 0)
                {
                    continue;
                }

                var inputs = await BuildInputsAsync(db, byKey, ct);

                sent += inputs.Count;
                var result = await classifier.ClassifyAsync(inputs, ct);
                var toSave = new List<Row>();
                foreach (var label in result.Items)
                {
                    if (!byKey.TryGetValue(label.Key, out var row))
                    {
                        continue;
                    }

                    if (label.DishType is not { } type)
                    {
                        unknown++;
                        continue;
                    }

                    row.Next = Label<DishType>.Of(type, LabelSource.Ai, LabelPolicy.ConfidenceOf(label.Confidence));
                    toSave.Add(row);
                }

                failed += result.Failures.Count;
                foreach (var failure in result.Failures)
                {
                    reasons[failure.Reason.ToString()] = reasons.GetValueOrDefault(failure.Reason.ToString()) + 1;
                }

                labelled += await SaveAsync(db, toSave, ct);
                await log.WriteLineAsync(string.Create(Inv, $"  AI: {labelled:N0} labelled, {unknown:N0} unknown, {failed:N0} failed so far ({sent:N0} sent)."));
            }
        }
        catch (AiBudgetExceededException ex)
        {
            await log.WriteLineAsync($"AI budget exceeded; stopping. Run again to resume: {ex.Message}");
            return true;
        }
        finally
        {
            if (reasons.Count > 0)
            {
                await log.WriteLineAsync("  AI failures by reason: " + string.Join(", ", reasons.Select(r => string.Create(Inv, $"{r.Key} {r.Value:N0}"))));
            }
        }

        return false;
    }

    private async Task PrintAsync(FridgeForkDbContext db, List<Row> rows, CancellationToken ct)
    {
        await log.WriteLineAsync(string.Create(Inv, $"classify-dish-types: {rows.Count:N0} recipes, {rows.Count(r => r.Next.Value is not null):N0} typed, {rows.Count(r => r.Next.Value is null):N0} unsure."));
        foreach (var g in rows.Where(r => r.Next.Value is not null).GroupBy(r => (r.Next.Value, r.Next.Source)).OrderBy(g => g.Key.Value).ThenBy(g => g.Key.Source))
        {
            await log.WriteLineAsync(string.Create(Inv, $"  {g.Key.Value,-18} {g.Key.Source,-5} {g.Count(),7:N0}"));
        }

        await log.WriteLineAsync("  rules that fired: " + string.Join(", ", rows.GroupBy(r => r.Rule.Rule).OrderByDescending(g => g.Count()).Select(g => string.Create(Inv, $"{g.Key} {g.Count():N0}"))));

        var candidates = await HighOrMediumAsync(db, ct);
        var relevant = rows.Where(r => candidates.Contains(r.RecipeId)).ToList();
        if (relevant.Count > 0)
        {
            var typed = relevant.Count(r => r.Next.Value is not null);
            var liquid = relevant.Count(r => r.Next.Value is DishType.Soup or DishType.Stew or DishType.Sauce);
            await log.WriteLineAsync(string.Create(Inv,
                $"  coverage (High/Medium recipes): typed {typed:N0}/{relevant.Count:N0} = {100.0 * typed / relevant.Count:0.0} %; of those {liquid:N0} are soups, stews or sauces (no estimate), {typed - liquid:N0} can get one."));
        }

        var unsure = rows.Where(r => r.Next.Value is null).ToList();
        await log.WriteLineAsync("  unsure by source category: " + string.Join("; ", unsure.GroupBy(r => r.Category ?? "-").OrderByDescending(g => g.Count()).Take(10).Select(g => string.Create(Inv, $"{g.Key} {g.Count():N0}"))));
        await log.WriteLineAsync("  unsure by course: " + string.Join("; ", unsure.GroupBy(r => r.Course?.ToString() ?? "-").OrderByDescending(g => g.Count()).Select(g => string.Create(Inv, $"{g.Key} {g.Count():N0}"))));
    }

    private static async Task WriteCsvAsync(string path, List<Row> rows, CancellationToken ct)
    {
        var csv = new StringBuilder("recipeId,externalId,title,course,category,ruleType,rule,currentType,currentSource\n");
        foreach (var r in rows)
        {
            csv.Append(YieldGroupStage.ReportCsv.Row(r.RecipeId.ToString("D", Inv), r.ExternalId, r.Title, r.Course?.ToString(), r.Category, r.Rule.DishType?.ToString(), r.Rule.Rule,
                r.Current.Value?.ToString(), r.Current.Source?.ToString()));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, csv.ToString(), new UTF8Encoding(true), ct);
    }
}

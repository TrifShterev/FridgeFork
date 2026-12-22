using System.Globalization;
using System.Text;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Servings;

/// <summary>What <c>apply-servings</c> would do or did.</summary>
internal sealed class ServingsApplySummary
{
    public int Answers;
    public int SourceText;
    public int Verified;
    public int Corrected;
    public int SkippedProtected;
    public int SkippedMissing;
    public int ChangedByAnswer;
    public int SkippedLowConfidence;
    public int SkippedLowConfidenceDiffer;
    public bool HighOnly;
    public bool Refused;
    public bool Written;

    /// <summary>The answers that would actually be applied (all, or without the low-confidence model answers).</summary>
    public int Eligible => Answers - SkippedLowConfidence;

    public double ChangedShare => Eligible == 0 ? 0 : (double)ChangedByAnswer / Eligible;
}

/// <summary>
/// <c>apply-servings</c> (nutrition plan section 5.6): explicit yield gives SourceText; model = current gives AiVerified; model differs sets
/// BaseServings and AiCorrected; a failed recipe has no answer and is untouched. Stops without writing when more than half of the answers differ
/// from the value the recipes had when they were verified (that points to a prompt or parsing bug). Never touches an Admin-edited recipe or an Admin
/// value; a recipe already SourceText, AiVerified or AiCorrected counts as applied. Batches of 500; the affected <c>RecipeNutrition</c> rows are marked stale.
/// </summary>
internal static class ServingsApplyStage
{
    public const int BatchSize = 500;
    public const double MaxChangedShare = 0.5;

    private sealed record Plan(string Key, Guid RecipeId, int Servings, ServingsSource Source, bool ChangesServings);

    public static async Task<ServingsApplySummary> RunAsync(FridgeForkDbContext db, ServingsStaging staging, bool dryRun, TextWriter log, CancellationToken ct, bool highConfidenceOnly = false)
    {
        var summary = new ServingsApplySummary { HighOnly = highConfidenceOnly };
        var answers = staging.Answers.LoadAll();
        summary.Answers = answers.Count;
        var skippedLow = highConfidenceOnly ? answers.Values.Where(IsLowConfidenceModel).ToList() : [];
        summary.SkippedLowConfidence = skippedLow.Count;
        summary.SkippedLowConfidenceDiffer = skippedLow.Count(a => a.Servings != a.Current);
        summary.ChangedByAnswer = answers.Values.Count(a => a.Servings != a.Current) - summary.SkippedLowConfidenceDiffer;
        await WriteReportAsync(staging, answers.Values, ct, highConfidenceOnly);

        if (answers.Count == 0)
        {
            await log.WriteLineAsync("No staged answers. Run 'verify-servings' first.");
            return summary;
        }

        if (summary.Eligible == 0)
        {
            await log.WriteLineAsync("No answers to apply at this confidence.");
            return summary;
        }

        if (summary.ChangedShare > MaxChangedShare)
        {
            summary.Refused = true;
            await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                $"REFUSED: {summary.ChangedByAnswer:N0} of {summary.Eligible:N0} answers ({summary.ChangedShare:P1}) differ from the stored servings; the limit is {MaxChangedShare:P0}. That rate points to a prompt or parsing bug, not bad data. Nothing was written. Read {staging.ReportPath}."));
            return summary;
        }

        var plans = new List<Plan>(answers.Count);
        foreach (var chunk in answers.Keys.Chunk(BatchSize))
        {
            var recipes = await db.Recipes.AsNoTracking()
                .Where(r => r.ExternalId != null && chunk.Contains(r.ExternalId) && (r.ContentSource == ContentSource.Kaggle || r.ContentSource == ContentSource.Gotvach))
                .Select(r => new { r.Id, ExternalId = r.ExternalId!, r.BaseServings, r.ServingsSource, r.AdminEditedAt, r.DeletedAt })
                .ToListAsync(ct);
            var found = recipes.ToDictionary(r => r.ExternalId, StringComparer.Ordinal);
            foreach (var key in chunk)
            {
                if (!found.TryGetValue(key, out var recipe) || recipe.DeletedAt is not null)
                {
                    summary.SkippedMissing++;
                    continue;
                }

                if (recipe.AdminEditedAt is not null || recipe.ServingsSource is ServingsSource.Admin or ServingsSource.SourceText or ServingsSource.AiVerified or ServingsSource.AiCorrected)
                {
                    summary.SkippedProtected++;
                    continue;
                }

                var answer = answers[key];
                if (highConfidenceOnly && IsLowConfidenceModel(answer))
                {
                    continue; // skipped entirely: counted above, stays staged, recipe untouched
                }

                if (answer.FromText)
                {
                    plans.Add(new Plan(key, recipe.Id, answer.Servings, ServingsSource.SourceText, answer.Servings != recipe.BaseServings));
                    summary.SourceText++;
                }
                else if (answer.Servings == recipe.BaseServings)
                {
                    plans.Add(new Plan(key, recipe.Id, answer.Servings, ServingsSource.AiVerified, false));
                    summary.Verified++;
                }
                else
                {
                    plans.Add(new Plan(key, recipe.Id, answer.Servings, ServingsSource.AiCorrected, true));
                    summary.Corrected++;
                }
            }
        }

        if (dryRun)
        {
            return summary;
        }

        var now = DateTime.UtcNow;
        foreach (var batch in plans.Chunk(BatchSize))
        {
            var ids = batch.Select(p => p.RecipeId).ToList();
            var tracked = await db.Recipes.Where(r => ids.Contains(r.Id)).ToDictionaryAsync(r => r.Id, ct);
            foreach (var plan in batch)
            {
                if (!tracked.TryGetValue(plan.RecipeId, out var recipe) || recipe.AdminEditedAt is not null)
                {
                    continue;
                }

                recipe.BaseServings = plan.Servings;
                recipe.ServingsSource = plan.Source;
                recipe.UpdatedAt = now;
            }

            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();

            var changed = batch.Where(p => p.ChangesServings).Select(p => p.RecipeId).ToList();
            if (changed.Count > 0)
            {
                await db.RecipeNutrition
                    .Where(n => changed.Contains(n.RecipeId))
                    .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsStale, true).SetProperty(n => n.StaleSince, now), ct);
            }
        }

        summary.Written = true;
        return summary;
    }

    private static bool IsLowConfidenceModel(ServingsAnswer a) =>
        !a.FromText && !string.Equals(a.Confidence, "high", StringComparison.OrdinalIgnoreCase);

    public static void Print(ServingsApplySummary s, bool dryRun, string reportPath, TextWriter w)
    {
        w.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"apply-servings{(dryRun ? " (dry run: nothing written)" : string.Empty)}: {s.Answers:N0} answers; SourceText {s.SourceText:N0}, AiVerified {s.Verified:N0}, AiCorrected {s.Corrected:N0}; skipped {s.SkippedProtected:N0} already applied or admin-protected, {s.SkippedMissing:N0} missing or deleted{(s.HighOnly ? $"; skipped low confidence {s.SkippedLowConfidence:N0}, of which {s.SkippedLowConfidenceDiffer:N0} differ" : string.Empty)}. Differ from the stored value (of {s.Eligible:N0} to apply): {s.ChangedByAnswer:N0} ({s.ChangedShare:P1})."));
        if (s.Written)
        {
            w.WriteLine("Done. Run 'calc-nutrition --stale' next (the affected nutrition rows are marked stale).");
        }

        w.WriteLine($"Report: {reportPath}");
    }

    // ------------------------------------------------------------------ report

    public static async Task WriteReportAsync(ServingsStaging staging, IEnumerable<ServingsAnswer> answers, CancellationToken ct, bool highConfidenceOnly = false)
    {
        var all = answers.OrderBy(a => a.Key, StringComparer.Ordinal).ToList();
        var inv = CultureInfo.InvariantCulture;
        var ai = all.Where(a => !a.FromText).ToList();
        var agreed = ai.Count(a => a.Servings == a.Current);
        var csv = new StringBuilder();
        csv.AppendLine("section,key,title,detail,old,new,change");

        string Row(string section, string key, string title, string detail, int? old, int? @new) =>
            string.Join(',', Escape(section), Escape(key), Escape(title), Escape(detail),
                old?.ToString(inv) ?? string.Empty, @new?.ToString(inv) ?? string.Empty,
                old is { } o && @new is { } n ? (n - o).ToString(inv) : string.Empty);

        csv.AppendLine(Row("summary", "answers", string.Empty, all.Count.ToString(inv), null, null));
        csv.AppendLine(Row("summary", "explicit_yield", string.Empty, all.Count(a => a.FromText).ToString(inv), null, null));
        csv.AppendLine(Row("summary", "model_answers", string.Empty, ai.Count.ToString(inv), null, null));
        csv.AppendLine(Row("summary", "model_agreed", string.Empty, agreed.ToString(inv), null, null));
        csv.AppendLine(Row("summary", "agreement_rate", string.Empty, ai.Count == 0 ? "n/a" : ((double)agreed / ai.Count).ToString("P1", inv), null, null));
        csv.AppendLine(Row("summary", "changed_total", string.Empty, all.Count(a => a.Servings != a.Current).ToString(inv), null, null));
        foreach (var group in ai.GroupBy(a => a.Confidence).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            csv.AppendLine(Row("summary", "confidence_" + group.Key, string.Empty, $"{group.Count()} answers, {group.Count(a => a.Servings != a.Current)} differ", null, null));
        }

        if (highConfidenceOnly)
        {
            var low = ai.Where(IsLowConfidenceModel).ToList();
            csv.AppendLine(Row("summary", "skipped_low_confidence", string.Empty, $"{low.Count} answers, {low.Count(a => a.Servings != a.Current)} differ (not applied, kept in staging)", null, null));
        }

        foreach (var group in ai.GroupBy(a => a.Evidence).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            csv.AppendLine(Row("summary", "evidence_" + group.Key, string.Empty, $"{group.Count()} answers, {group.Count(a => a.Servings != a.Current)} differ", null, null));
        }

        foreach (var group in all.Where(a => a.Servings != a.Current).GroupBy(a => (a.Current, a.Servings)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key.Current).ThenBy(g => g.Key.Servings))
        {
            csv.AppendLine(Row("change_distribution", $"{group.Key.Current}->{group.Key.Servings}", string.Empty, group.Count().ToString(inv), group.Key.Current, group.Key.Servings));
        }

        foreach (var a in all.Where(a => a.Servings != a.Current)
                     .OrderByDescending(a => Math.Max(a.Servings, a.Current) / (double)Math.Min(a.Servings, a.Current))
                     .ThenByDescending(a => Math.Abs(a.Servings - a.Current)).ThenBy(a => a.Key, StringComparer.Ordinal).Take(50))
        {
            csv.AppendLine(Row("largest_change", a.Key, a.Title, $"{a.Origin} {a.Evidence}/{a.Confidence}: {a.Reason}", a.Current, a.Servings));
        }

        foreach (var a in all.Where(a => a.FromText))
        {
            csv.AppendLine(Row("explicit_yield", a.Key, a.Title, a.Reason, a.Current, a.Servings));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(staging.ReportPath)!);
        await File.WriteAllTextAsync(staging.ReportPath, csv.ToString(), new UTF8Encoding(false), ct);
    }

    private static string Escape(string value) =>
        value.Length > 0 && value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
}

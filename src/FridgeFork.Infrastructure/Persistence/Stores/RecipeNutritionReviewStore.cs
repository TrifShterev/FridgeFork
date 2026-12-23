using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// <see cref="IRecipeNutritionReviewStore"/>: the list of flagged recipes, accept/undo, and the export and import of the
/// decisions. Every write locks the row first (<see cref="RecipeNutritionRows.Locked"/>).
/// </summary>
public sealed class RecipeNutritionReviewStore(FridgeForkDbContext db) : IRecipeNutritionReviewStore
{
    private const int ChunkSize = 500;
    private const string LikeEscape = "\\";

    public async Task<RecipeNutritionReviewPage> ListAsync(RecipeNutritionReviewFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var lang = filter.Lang;

        var query =
            from n in db.RecipeNutrition.AsNoTracking()
            join r in db.Recipes.AsNoTracking() on n.RecipeId equals r.Id
            where n.ReviewRules != RecipeReviewRules.None && r.DeletedAt == null && r.Visibility == Visibility.Public
            select new
            {
                Nutrition = n,
                r.Slug,
                Title = r.Translations.Where(t => t.Lang == lang).Select(t => t.Title).FirstOrDefault()
                    ?? r.Translations.Where(t => t.Status == TranslationStatus.Source).Select(t => t.Title).FirstOrDefault()
                    ?? r.Slug,
            };

        if (filter.Statuses.Count > 0)
        {
            var statuses = filter.Statuses.ToList();
            query = query.Where(x => statuses.Contains(x.Nutrition.Status));
        }

        if (filter.Rule != RecipeReviewRules.None)
        {
            var rule = filter.Rule;
            query = query.Where(x => (x.Nutrition.ReviewRules & rule) != RecipeReviewRules.None);
        }

        query = filter.State switch
        {
            RecipeReviewStateFilter.NeedsReview => query.Where(x => x.Nutrition.NeedsReview),
            RecipeReviewStateFilter.Accepted => query.Where(x => !x.Nutrition.NeedsReview),
            _ => query,
        };

        if (filter.Search?.Trim() is { Length: > 0 } search)
        {
            var pattern = "%" + NutritionFoodRows.EscapeLike(search) + "%";
            query = query.Where(x => EF.Functions.Like(x.Title, pattern, LikeEscape) || EF.Functions.Like(x.Slug, pattern, LikeEscape));
        }

        var total = await query.CountAsync(cancellationToken);
        var skip = (int)Math.Min((Math.Max(filter.Page, 1) - 1L) * filter.PageSize, int.MaxValue);
        var items = await query
            // The status is stored by name, so its rank is spelled out.
            .OrderByDescending(x => x.Nutrition.Status == NutritionStatus.High ? 3
                : x.Nutrition.Status == NutritionStatus.Medium ? 2
                : x.Nutrition.Status == NutritionStatus.Low ? 1
                : 0)
            .ThenBy(x => x.Slug)
            .ThenBy(x => x.Nutrition.RecipeId)
            .Skip(skip)
            .Take(filter.PageSize)
            .Select(x => new RecipeNutritionReviewItem(
                x.Nutrition.RecipeId,
                x.Slug,
                x.Title,
                x.Nutrition.CalcVersion,
                x.Nutrition.Status,
                x.Nutrition.EnergyKcal,
                x.Nutrition.BaseServings,
                x.Nutrition.ReviewRules,
                x.Nutrition.NeedsReview,
                x.Nutrition.HiddenByAdmin,
                x.Nutrition.IsStale,
                x.Nutrition.CalculatedAt,
                x.Nutrition.ReviewAcceptedAt))
            .ToListAsync(cancellationToken);

        return new RecipeNutritionReviewPage(items, total);
    }

    public async Task<RecipeNutritionReviewOutcome> SetReviewAsync(RecipeNutritionReviewChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        if (!await db.Recipes.AsNoTracking().AnyAsync(r => r.Id == change.RecipeId, cancellationToken))
        {
            return RecipeNutritionReviewOutcome.RecipeNotFound;
        }

        return await RecipeNutritionRows.InTransactionAsync(db, (_, token) => SetReviewLockedAsync(change, token), cancellationToken);
    }

    private async Task<RecipeNutritionReviewOutcome> SetReviewLockedAsync(RecipeNutritionReviewChange change, CancellationToken cancellationToken)
    {
        var row = (await RecipeNutritionRows.Locked(db, [change.RecipeId]).AsNoTracking().ToListAsync(cancellationToken)).SingleOrDefault();
        if (row is null)
        {
            return RecipeNutritionReviewOutcome.NotCalculated;
        }

        var kcal = RecipeReviewPolicy.KcalPerServing(row.EnergyKcal, row.BaseServings);
        var changed = false;
        var target = db.RecipeNutrition.Where(n => n.RecipeId == change.RecipeId);
        if (change.Acceptance is { } acceptance)
        {
            if (row.CalculatedAt != change.ExpectedCalculatedAt || row.IsStale)
            {
                return RecipeNutritionReviewOutcome.ValuesChanged;
            }

            if (!RecipeReviewPolicy.IsAccepted(row.ReviewRules, kcal, RecipeNutritionRows.Acceptance(row)))
            {
                var needsReview = RecipeReviewPolicy.NeedsReview(row.ReviewRules, kcal, acceptance);
                await target.ExecuteUpdateAsync(
                    s => s.SetProperty(n => n.ReviewAcceptedRules, acceptance.Rules)
                        .SetProperty(n => n.ReviewAcceptedKcalPerServing, acceptance.KcalPerServing)
                        .SetProperty(n => n.ReviewAcceptedAt, change.At)
                        .SetProperty(n => n.ReviewAcceptedBy, change.ActorId)
                        .SetProperty(n => n.NeedsReview, needsReview),
                    cancellationToken);
                changed = true;
            }
        }
        else if (row.ReviewAcceptedRules is not null || row.ReviewAcceptedKcalPerServing is not null
            || row.ReviewAcceptedAt is not null || row.ReviewAcceptedBy is not null)
        {
            var needsReview = RecipeReviewPolicy.NeedsReview(row.ReviewRules, kcal, null);
            await target.ExecuteUpdateAsync(
                s => s.SetProperty(n => n.ReviewAcceptedRules, (RecipeReviewRules?)null)
                    .SetProperty(n => n.ReviewAcceptedKcalPerServing, (decimal?)null)
                    .SetProperty(n => n.ReviewAcceptedAt, (DateTime?)null)
                    .SetProperty(n => n.ReviewAcceptedBy, (Guid?)null)
                    .SetProperty(n => n.NeedsReview, needsReview),
                cancellationToken);
            changed = true;
        }

        // The audit row joins the same transaction.
        var audit = new AuditLog
        {
            ActorId = change.Audit.ActorId,
            Action = change.Audit.Action,
            TargetType = change.Audit.TargetType,
            TargetId = change.Audit.TargetId,
            Ip = change.Audit.Ip,
            At = change.At,
            DetailsJson = change.Audit.DetailsJson,
        };
        db.AuditLogs.Add(audit);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            // A retry adds its own row.
            db.Entry(audit).State = EntityState.Detached;
        }

        return changed ? RecipeNutritionReviewOutcome.Changed : RecipeNutritionReviewOutcome.Unchanged;
    }

    public async Task<IReadOnlyList<RecipeReviewTransfer>> ReadAcceptedAsync(CancellationToken cancellationToken)
    {
        var rows = await (
                from n in db.RecipeNutrition.AsNoTracking()
                join r in db.Recipes.AsNoTracking() on n.RecipeId equals r.Id
                where n.ReviewRules != RecipeReviewRules.None && !n.NeedsReview && r.DeletedAt == null && r.ExternalId != null
                    && n.ReviewAcceptedRules != null && n.ReviewAcceptedKcalPerServing != null && n.ReviewAcceptedAt != null
                select new
                {
                    r.ExternalId,
                    Rules = n.ReviewAcceptedRules!.Value,
                    Kcal = n.ReviewAcceptedKcalPerServing!.Value,
                    At = n.ReviewAcceptedAt!.Value,
                })
            .ToListAsync(cancellationToken);

        return rows
            .OrderBy(r => r.ExternalId, StringComparer.Ordinal)
            .Select(r => new RecipeReviewTransfer(r.ExternalId!, r.Rules, r.Kcal, r.At))
            .ToList();
    }

    public async Task<RecipeReviewImportResult> ImportAcceptedAsync(
        IReadOnlyList<RecipeReviewTransfer> items,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);

        // The same id twice: the last one wins.
        var byId = new Dictionary<string, RecipeReviewTransfer>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            byId[item.ExternalId] = item;
        }

        var total = new ImportTally();
        foreach (var chunk in byId.Values.OrderBy(i => i.ExternalId, StringComparer.Ordinal).Chunk(ChunkSize))
        {
            var externalIds = chunk.Select(i => i.ExternalId).ToList();
            var recipes = (await db.Recipes.AsNoTracking()
                    .Where(r => r.ExternalId != null && externalIds.Contains(r.ExternalId) && r.DeletedAt == null)
                    .Select(r => new { r.Id, r.ExternalId, r.Origin })
                    .ToListAsync(cancellationToken))
                // ExternalId is unique per origin only: the catalogue recipe is the one meant.
                .GroupBy(r => r.ExternalId!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.OrderBy(r => r.Origin == Origin.Catalogue ? 0 : 1).ThenBy(r => r.Id).First().Id, StringComparer.Ordinal);

            total.Add(dryRun
                ? await ImportChunkAsync(chunk, recipes, dryRun: true, cancellationToken)
                : await RecipeNutritionRows.InTransactionAsync(
                    db, (_, token) => ImportChunkAsync(chunk, recipes, dryRun: false, token), cancellationToken));
        }

        return new RecipeReviewImportResult(
            total.Changed, total.Unchanged, total.NotFound, total.NotCalculated, total.Invalid, total.StillNeedsReview);
    }

    /// <summary>One chunk. Counts into a fresh tally, so a retried attempt does not count twice.</summary>
    private async Task<ImportTally> ImportChunkAsync(
        RecipeReviewTransfer[] chunk,
        Dictionary<string, Guid> recipes,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        var idSet = recipes.Values.ToHashSet();
        RecipeNutritionRows.Detach(db, idSet);
        var source = dryRun
            ? db.RecipeNutrition.AsNoTracking().Where(n => idSet.Contains(n.RecipeId))
            : RecipeNutritionRows.Locked(db, idSet);

        // The locked statement must not be composed over, so it is listed first and keyed in memory.
        var rows = (await source.ToListAsync(cancellationToken)).ToDictionary(n => n.RecipeId);

        var tally = new ImportTally();
        foreach (var item in chunk)
        {
            if (!recipes.TryGetValue(item.ExternalId, out var recipeId))
            {
                tally.NotFound.Add(item.ExternalId);
                continue;
            }

            // Flagged without stored rules = calculated before the rules were stored: not usable until calc-nutrition has run.
            if (!rows.TryGetValue(recipeId, out var row) || (row.NeedsReview && row.ReviewRules == RecipeReviewRules.None))
            {
                tally.NotCalculated.Add(item.ExternalId);
                continue;
            }

            if (item.Rules == RecipeReviewRules.None || (item.Rules & RecipeReviewRules.OutOfRange) != 0 || item.KcalPerServing < 0)
            {
                tally.Invalid.Add(item.ExternalId);
                continue;
            }

            var kcal = RecipeReviewPolicy.KcalPerServing(row.EnergyKcal, row.BaseServings);
            var incoming = new RecipeReviewAcceptance(item.Rules, item.KcalPerServing);
            var current = RecipeNutritionRows.Acceptance(row);
            if (current == incoming || RecipeReviewPolicy.IsAccepted(row.ReviewRules, kcal, current))
            {
                tally.Unchanged++;
                if (RecipeReviewPolicy.NeedsReview(row.ReviewRules, kcal, current))
                {
                    tally.StillNeedsReview.Add(item.ExternalId);
                }

                continue;
            }

            var needsReview = RecipeReviewPolicy.NeedsReview(row.ReviewRules, kcal, incoming);
            tally.Changed++;
            if (needsReview)
            {
                tally.StillNeedsReview.Add(item.ExternalId);
            }

            if (!dryRun)
            {
                row.ReviewAcceptedRules = item.Rules;
                row.ReviewAcceptedKcalPerServing = item.KcalPerServing;
                row.ReviewAcceptedAt = item.AcceptedAt;
                row.ReviewAcceptedBy = null;
                row.NeedsReview = needsReview;
            }
        }

        if (!dryRun)
        {
            // In the caller's transaction or ours; the rows are forgotten right after, so a retry reads them again.
            await db.SaveChangesAsync(cancellationToken);
            RecipeNutritionRows.Detach(db, idSet);
        }

        return tally;
    }

    private sealed class ImportTally
    {
        public int Changed { get; set; }

        public int Unchanged { get; set; }

        public List<string> NotFound { get; } = [];

        public List<string> NotCalculated { get; } = [];

        public List<string> Invalid { get; } = [];

        public List<string> StillNeedsReview { get; } = [];

        public void Add(ImportTally other)
        {
            Changed += other.Changed;
            Unchanged += other.Unchanged;
            NotFound.AddRange(other.NotFound);
            NotCalculated.AddRange(other.NotCalculated);
            Invalid.AddRange(other.Invalid);
            StillNeedsReview.AddRange(other.StillNeedsReview);
        }
    }
}

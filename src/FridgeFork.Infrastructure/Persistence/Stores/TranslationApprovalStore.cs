using System.Text.Json;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Bulk approve, unapprove and batch undo of catalogue translations. Every command is one serializable
/// transaction on a private context, audit row included.
/// </summary>
public sealed class TranslationApprovalStore(
    FridgeForkDbContext db,
    DbContextOptions<FridgeForkDbContext> options,
    TimeProvider time) : ITranslationApprovalStore
{
    /// <summary>
    /// Recipe ids listed in an audit row. 90 ids of 36 characters stay well inside the 4,000-character details column.
    /// </summary>
    private const int MaxAuditedRecipeIds = 90;

    public Task<int> CountAsync(ApprovalTarget target, TranslationStatus fromStatus, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        return SelectTranslations(db, target, fromStatus).AsNoTracking().CountAsync(cancellationToken);
    }

    public Task<ApprovalOutcome> ApproveAsync(ApprovalCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = time.GetUtcNow().UtcDateTime;
        var langs = Languages(command.Target);
        var actor = command.Actor;

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var selected = SelectTranslations(tx, command.Target, TranslationStatus.Draft);
                var count = await selected.CountAsync(ct);
                if (count != command.ExpectedCount)
                {
                    throw new CountMismatchException(command.ExpectedCount, count);
                }

                if (count == 0)
                {
                    return new ApprovalOutcome(null, 0, []);
                }

                var recipeIds = await selected.Select(t => t.RecipeId).Distinct().ToListAsync(ct);
                var recipeIdsByLang = new Dictionary<Language, List<Guid>>();
                foreach (var lang in langs)
                {
                    recipeIdsByLang[lang] = await selected.Where(t => t.Lang == lang).Select(t => t.RecipeId).Distinct().ToListAsync(ct);
                }

                var batch = new ApprovalBatch
                {
                    Id = Guid.CreateVersion7(),
                    AdminId = actor.ActorId,
                    CreatedAt = now,
                    Langs = [.. langs],
                    Scope = command.Target.Scope,
                    FilterJson = command.Target.Scope == ApprovalScope.Filter
                        ? JsonSerializer.Serialize(command.Target.Filter ?? new ReviewQueueFilter(), UnitOfWork.Json)
                        : null,
                    Count = count,
                };
                tx.ApprovalBatches.Add(batch);
                tx.AuditLogs.Add(Audit(
                    actor,
                    AuditActions.TranslationsApprove,
                    "ApprovalBatch",
                    batch.Id.ToString(),
                    now,
                    JsonSerializer.Serialize(
                        new { scope = command.Target.Scope, langs = langs.Select(UnitOfWork.LangCode), count },
                        UnitOfWork.Json)));
                await tx.SaveChangesAsync(ct);

                // Draft product names (same language) of the products the approved recipes use.
                foreach (var (lang, ids) in recipeIdsByLang)
                {
                    await tx.ProductTranslations
                        .Where(p => p.Lang == lang
                            && p.Status == TranslationStatus.Draft
                            && tx.RecipeIngredients.Where(i => ids.Contains(i.RecipeId)).Select(i => i.ProductId).Contains(p.ProductId))
                        .ExecuteUpdateAsync(
                            s => s.SetProperty(p => p.Status, TranslationStatus.Reviewed).SetProperty(p => p.UpdatedAt, now),
                            ct);
                }

                await ConfirmClassificationAsync(tx, recipeIds, now, ct);

                var changed = await selected.ExecuteUpdateAsync(
                    s => s
                        .SetProperty(t => t.Status, TranslationStatus.Reviewed)
                        .SetProperty(t => t.ReviewedBy, (Guid?)actor.ActorId)
                        .SetProperty(t => t.ReviewedAt, (DateTime?)now)
                        .SetProperty(t => t.ApprovalBatchId, (Guid?)batch.Id)
                        .SetProperty(t => t.UpdatedAt, now),
                    ct);

                return new ApprovalOutcome(batch.Id, changed, recipeIds);
            },
            cancellationToken);
    }

    public Task<ApprovalOutcome> UnapproveAsync(ApprovalCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = time.GetUtcNow().UtcDateTime;
        var langs = Languages(command.Target);
        var actor = command.Actor;

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var selected = SelectTranslations(tx, command.Target, TranslationStatus.Reviewed);
                var count = await selected.CountAsync(ct);
                if (count != command.ExpectedCount)
                {
                    throw new CountMismatchException(command.ExpectedCount, count);
                }

                if (count == 0)
                {
                    return new ApprovalOutcome(null, 0, []);
                }

                var recipeIds = await selected.Select(t => t.RecipeId).Distinct().ToListAsync(ct);

                var changed = await selected.ExecuteUpdateAsync(
                    s => s
                        .SetProperty(t => t.Status, TranslationStatus.Draft)
                        .SetProperty(t => t.ReviewedBy, (Guid?)null)
                        .SetProperty(t => t.ReviewedAt, (DateTime?)null)
                        .SetProperty(t => t.ApprovalBatchId, (Guid?)null)
                        .SetProperty(t => t.UpdatedAt, now),
                    ct);

                var single = command.Target.Scope == ApprovalScope.Selection
                    && command.Target.RecipeIds is { Count: 1 } ids
                    ? ids[0].ToString()
                    : null;
                tx.AuditLogs.Add(Audit(
                    actor,
                    AuditActions.TranslationsUnapprove,
                    "Recipe",
                    single,
                    now,
                    JsonSerializer.Serialize(
                        new
                        {
                            scope = command.Target.Scope,
                            langs = langs.Select(UnitOfWork.LangCode),
                            count = changed,
                            recipeIds = recipeIds.Take(MaxAuditedRecipeIds),
                        },
                        UnitOfWork.Json)));
                await tx.SaveChangesAsync(ct);

                return new ApprovalOutcome(null, changed, recipeIds);
            },
            cancellationToken);
    }

    public Task<ApprovalOutcome> UndoBatchAsync(UndoBatchCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = time.GetUtcNow().UtcDateTime;
        var actor = command.Actor;

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var batch = await tx.ApprovalBatches
                    .AsNoTracking()
                    .Where(b => b.Id == command.BatchId)
                    .Select(b => new { b.Id, b.UndoneAt })
                    .FirstOrDefaultAsync(ct)
                    ?? throw new EntityNotFoundException("ApprovalBatch", command.BatchId.ToString());

                if (batch.UndoneAt is not null)
                {
                    throw new StateConflictException("batch-already-undone", "The approval batch was already undone.");
                }

                var pointing = tx.RecipeTranslations.Where(t => t.ApprovalBatchId == batch.Id && t.Status == TranslationStatus.Reviewed);
                var recipeIds = await pointing.Select(t => t.RecipeId).Distinct().ToListAsync(ct);

                var reverted = await pointing.ExecuteUpdateAsync(
                    s => s
                        .SetProperty(t => t.Status, TranslationStatus.Draft)
                        .SetProperty(t => t.ReviewedBy, (Guid?)null)
                        .SetProperty(t => t.ReviewedAt, (DateTime?)null)
                        .SetProperty(t => t.ApprovalBatchId, (Guid?)null)
                        .SetProperty(t => t.UpdatedAt, now),
                    ct);

                var marked = await tx.ApprovalBatches
                    .Where(b => b.Id == batch.Id && b.UndoneAt == null)
                    .ExecuteUpdateAsync(
                        s => s.SetProperty(b => b.UndoneAt, (DateTime?)now).SetProperty(b => b.UndoneBy, (Guid?)actor.ActorId),
                        ct);
                if (marked == 0)
                {
                    throw new StateConflictException("batch-already-undone", "The approval batch was already undone.");
                }

                tx.AuditLogs.Add(Audit(
                    actor,
                    AuditActions.ApprovalBatchUndo,
                    "ApprovalBatch",
                    batch.Id.ToString(),
                    now,
                    JsonSerializer.Serialize(new { count = reverted }, UnitOfWork.Json)));
                await tx.SaveChangesAsync(ct);

                return new ApprovalOutcome(batch.Id, reverted, recipeIds);
            },
            cancellationToken);
    }

    /// <summary>Sets classification Confirmed on recipes whose course and cuisine are both set.</summary>
    internal static Task<int> ConfirmClassificationAsync(
        FridgeForkDbContext tx,
        IReadOnlyCollection<Guid> recipeIds,
        DateTime now,
        CancellationToken cancellationToken) =>
        tx.Recipes
            .Where(r => recipeIds.Contains(r.Id)
                && r.Course != null
                && r.Cuisine != null
                && r.ClassificationStatus != ClassificationStatus.Confirmed)
            .ExecuteUpdateAsync(
                s => s.SetProperty(r => r.ClassificationStatus, ClassificationStatus.Confirmed).SetProperty(r => r.UpdatedAt, now),
                cancellationToken);

    internal static AuditLog Audit(ActorContext actor, string action, string targetType, string? targetId, DateTime now, string details) =>
        new()
        {
            ActorId = actor.ActorId,
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
            Ip = actor.Ip,
            At = now,
            DetailsJson = details,
        };

    private static Language[] Languages(ApprovalTarget target) =>
        [.. target.Langs.Where(l => l != Language.Bg).Distinct()];

    private static IQueryable<RecipeTranslation> SelectTranslations(
        FridgeForkDbContext context,
        ApprovalTarget target,
        TranslationStatus fromStatus)
    {
        var langs = Languages(target);
        var catalogue = context.CatalogueRecipes();
        IQueryable<Recipe> recipes;
        switch (target.Scope)
        {
            case ApprovalScope.Selection:
                var ids = (target.RecipeIds ?? []).Distinct().ToList();
                recipes = catalogue.Where(r => ids.Contains(r.Id));
                break;
            case ApprovalScope.Filter:
                recipes = catalogue.ApplyFilter(target.Filter ?? new ReviewQueueFilter());
                break;
            case ApprovalScope.All:
                recipes = catalogue;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(target), target.Scope, "Unknown approval scope.");
        }

        return context.RecipeTranslations.Where(t =>
            langs.Contains(t.Lang)
            && t.Status == fromStatus
            && recipes.Select(r => r.Id).Contains(t.RecipeId));
    }
}

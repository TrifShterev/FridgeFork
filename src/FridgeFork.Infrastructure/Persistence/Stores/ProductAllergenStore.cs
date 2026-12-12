using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>Admin allergen review queue and confirmation (reviewer only: it sees AI drafts).</summary>
public sealed class ProductAllergenStore(FridgeForkDbContext db) : IProductAllergenStore
{
    public async Task<AllergenReviewPage> ListAsync(AllergenReviewQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var products = db.Products.AsNoTracking();

        products = query.Status switch
        {
            AllergenReviewStatusFilter.Unclassified => products.Where(p => p.AllergenStatus == ClassificationStatus.Unclassified),
            AllergenReviewStatusFilter.Suggested => products.Where(p => p.AllergenStatus == ClassificationStatus.Suggested || p.AllergenStatus == ClassificationStatus.Source),
            AllergenReviewStatusFilter.Confirmed => products.Where(p => p.AllergenStatus == ClassificationStatus.Confirmed),
            AllergenReviewStatusFilter.Pending => products.Where(p => p.AllergenStatus != ClassificationStatus.Confirmed),
            _ => products,
        };

        products = query.Confidence switch
        {
            AllergenConfidenceFilter.Low => products.Where(p => p.AllergenDraftConfidence == "low"),
            AllergenConfidenceFilter.High => products.Where(p => p.AllergenDraftConfidence == "high"),
            _ => products,
        };

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim().ToLowerInvariant();
            products = products.Where(p =>
                (p.ExternalId != null && p.ExternalId.ToLower().Contains(term))
                || p.Translations.Any(t => t.Name.ToLower().Contains(term)));
        }

        var total = await products.CountAsync(cancellationToken);

        var projected = products.Select(p => new
        {
            p.Id,
            p.ExternalId,
            NameBg = p.Translations.Where(t => t.Lang == Language.Bg).Select(t => t.Name).FirstOrDefault(),
            NameEn = p.Translations.Where(t => t.Lang == Language.En).Select(t => t.Name).FirstOrDefault(),
            NameFi = p.Translations.Where(t => t.Lang == Language.Fi).Select(t => t.Name).FirstOrDefault(),
            Usage = db.RecipeIngredients.Count(i => i.ProductId == p.Id && db.Recipes.Any(r => r.Id == i.RecipeId && r.DeletedAt == null)),
            p.Allergens,
            p.AllergenStatus,
            p.AllergenDraftConfidence,
            p.AllergenDraftReason,
            p.AllergensReviewedAt,
        });

        var ordered = query.Sort == AllergenReviewSort.LowFirst
            ? projected.OrderBy(x => x.AllergenDraftConfidence == "low" ? 0 : 1).ThenByDescending(x => x.Usage).ThenBy(x => x.Id)
            : projected.OrderByDescending(x => x.Usage).ThenBy(x => x.Id);

        var rows = await ordered
            .Skip((Math.Max(query.Page, 1) - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        return new AllergenReviewPage(
            [.. rows.Select(x => new AllergenReviewRecord(
                x.Id, x.ExternalId, x.NameBg, x.NameEn, x.NameFi, x.Usage, x.Allergens, x.AllergenStatus,
                x.AllergenDraftConfidence, x.AllergenDraftReason, x.AllergensReviewedAt))],
            total);
    }

    public async Task<AllergenConfirmResult> ConfirmAsync(AllergenConfirmation confirmation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(confirmation);
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == confirmation.ProductId, cancellationToken);
        if (product is null)
        {
            return new AllergenConfirmResult(AllergenConfirmOutcome.NotFound, Allergen.None, ClassificationStatus.Unclassified, null);
        }

        var before = product.Allergens;
        var statusBefore = product.AllergenStatus;
        if (confirmation.RequireDraft && statusBefore == ClassificationStatus.Unclassified)
        {
            return new AllergenConfirmResult(AllergenConfirmOutcome.NotDrafted, before, statusBefore, null);
        }

        product.ConfirmAllergens(confirmation.Allergens, confirmation.ReviewedBy, confirmation.NowUtc);
        product.UpdatedAt = confirmation.NowUtc;

        var e = confirmation.Audit(new AllergenAuditFacts(before, statusBefore, product.Allergens, product.AllergenDraftConfidence));
        db.AuditLogs.Add(new AuditLog
        {
            ActorId = e.ActorId,
            Action = e.Action,
            TargetType = e.TargetType,
            TargetId = e.TargetId,
            Ip = e.Ip,
            DetailsJson = e.DetailsJson,
            At = confirmation.NowUtc,
        });
        await db.SaveChangesAsync(cancellationToken);

        var after = await RecordAsync(product.Id, cancellationToken);
        return new AllergenConfirmResult(AllergenConfirmOutcome.Confirmed, before, statusBefore, after);
    }

    private async Task<AllergenReviewRecord?> RecordAsync(Guid id, CancellationToken ct)
    {
        var x = await db.Products.AsNoTracking().Where(p => p.Id == id).Select(p => new
        {
            p.Id,
            p.ExternalId,
            NameBg = p.Translations.Where(t => t.Lang == Language.Bg).Select(t => t.Name).FirstOrDefault(),
            NameEn = p.Translations.Where(t => t.Lang == Language.En).Select(t => t.Name).FirstOrDefault(),
            NameFi = p.Translations.Where(t => t.Lang == Language.Fi).Select(t => t.Name).FirstOrDefault(),
            Usage = db.RecipeIngredients.Count(i => i.ProductId == p.Id && db.Recipes.Any(r => r.Id == i.RecipeId && r.DeletedAt == null)),
            p.Allergens,
            p.AllergenStatus,
            p.AllergenDraftConfidence,
            p.AllergenDraftReason,
            p.AllergensReviewedAt,
        }).FirstOrDefaultAsync(ct);
        return x is null
            ? null
            : new AllergenReviewRecord(x.Id, x.ExternalId, x.NameBg, x.NameEn, x.NameFi, x.Usage, x.Allergens, x.AllergenStatus,
                x.AllergenDraftConfidence, x.AllergenDraftReason, x.AllergensReviewedAt);
    }
}

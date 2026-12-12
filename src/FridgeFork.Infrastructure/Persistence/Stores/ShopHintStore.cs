using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Abstractions.Retailers;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>Shop hints of catalogue products (see <see cref="IShopHintStore"/>). Users only ever get Reviewed values.</summary>
public sealed class ShopHintStore(DbContextOptions<FridgeForkDbContext> options) : IShopHintStore
{
    public async Task<IReadOnlyDictionary<Guid, ReviewedShopHints>> GetReviewedAsync(
        IReadOnlyCollection<Guid> productIds,
        Language language,
        CancellationToken cancellationToken)
    {
        if (productIds.Count == 0)
        {
            return new Dictionary<Guid, ReviewedShopHints>();
        }

        await using var db = new FridgeForkDbContext(options);
        var ids = productIds.Distinct().ToList();
        var terms = await db.ProductTranslations.AsNoTracking()
            .Where(t => ids.Contains(t.ProductId) && t.Lang == language
                && t.ShopSearchTerm != null && t.ShopSearchTermStatus == ShopHintStatus.Reviewed)
            .Select(t => new { t.ProductId, t.ShopSearchTerm })
            .ToListAsync(cancellationToken);
        var packs = await db.Products.AsNoTracking()
            .Where(p => ids.Contains(p.Id) && p.TypicalPack != null && p.TypicalPackStatus == ShopHintStatus.Reviewed)
            .Select(p => new { p.Id, p.TypicalPack })
            .ToListAsync(cancellationToken);

        var termById = terms.ToDictionary(t => t.ProductId, t => t.ShopSearchTerm);
        var packById = packs.ToDictionary(p => p.Id, p => p.TypicalPack);
        var result = new Dictionary<Guid, ReviewedShopHints>();
        foreach (var id in termById.Keys.Concat(packById.Keys).Distinct())
        {
            result[id] = new ReviewedShopHints(termById.GetValueOrDefault(id), packById.GetValueOrDefault(id));
        }

        return result;
    }

    public async Task<ShopHintPage> ListAsync(ShopHintQuery query, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var status = query.Status;
        var lang = query.Language;
        IQueryable<Product> matching;
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim().ToLowerInvariant();
            matching = db.Products.AsNoTracking().Where(p =>
                (p.ExternalId != null && p.ExternalId.ToLower().Contains(term))
                || p.Translations.Any(t => t.Name.ToLower().Contains(term)));
        }
        else
        {
            matching = db.Products.AsNoTracking().Where(p =>
                (p.TypicalPack != null && p.TypicalPackStatus == status)
                || db.ProductTranslations.Any(t => t.ProductId == p.Id && t.Lang == lang
                    && t.ShopSearchTerm != null && t.ShopSearchTermStatus == status));
        }

        var total = await matching.CountAsync(cancellationToken);
        var rows = await matching
            .Select(p => new
            {
                ProductId = p.Id,
                Term = db.ProductTranslations
                    .Where(t => t.ProductId == p.Id && t.Lang == lang)
                    .Select(t => new { t.ShopSearchTerm, t.ShopSearchTermStatus })
                    .FirstOrDefault(),
                p.TypicalPack,
                p.TypicalPackStatus,
                ListCount = db.ShoppingListItems.Count(i => i.ProductId == p.Id),
                Terms = db.ProductTranslations
                    .Where(t => t.ProductId == p.Id && t.ShopSearchTerm != null && t.ShopSearchTermStatus != null)
                    .OrderBy(t => t.Lang)
                    .Select(t => new { t.Lang, t.ShopSearchTerm, t.ShopSearchTermStatus })
                    .ToList(),
            })
            .OrderByDescending(x => x.ListCount).ThenBy(x => x.ProductId)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        return new ShopHintPage(
            [.. rows.Select(x => new ShopHintRecord(
                x.ProductId,
                x.Term?.ShopSearchTerm,
                x.Term?.ShopSearchTerm is null ? null : x.Term.ShopSearchTermStatus,
                x.TypicalPack,
                x.TypicalPack is null ? null : x.TypicalPackStatus,
                x.ListCount)
            {
                Terms = [.. x.Terms.Select(t => new ShopTermRecord(t.Lang, t.ShopSearchTerm!, t.ShopSearchTermStatus!.Value))],
            })],
            total);
    }

    public async Task<ShopHintReviewResult> ReviewAsync(ShopHintReview review, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == review.ProductId, cancellationToken);
        if (product is null)
        {
            return new ShopHintReviewResult(ShopHintReviewOutcome.ProductNotFound, null);
        }

        var allTranslations = await db.ProductTranslations
            .Where(t => t.ProductId == review.ProductId).ToListAsync(cancellationToken);
        var translation = allTranslations.FirstOrDefault(t => t.Lang == review.Language);
        var touchesTerm = review.RemoveShopSearchTerm || review.ShopSearchTerm is not null
            || (review.Approve && translation?.ShopSearchTerm is not null);
        if ((review.RemoveShopSearchTerm || review.ShopSearchTerm is not null) && translation is null)
        {
            return new ShopHintReviewResult(ShopHintReviewOutcome.TranslationMissing, null);
        }

        var changed = false;
        if (translation is not null && touchesTerm)
        {
            if (review.RemoveShopSearchTerm)
            {
                translation.ShopSearchTerm = null;
                translation.ShopSearchTermStatus = null;
                changed = true;
            }
            else if (review.ShopSearchTerm is not null)
            {
                translation.ShopSearchTerm = review.ShopSearchTerm;
                translation.ShopSearchTermStatus = review.Approve ? ShopHintStatus.Reviewed : ShopHintStatus.Draft;
                changed = true;
            }
            else if (translation.ShopSearchTermStatus != ShopHintStatus.Reviewed)
            {
                translation.ShopSearchTermStatus = ShopHintStatus.Reviewed;
                changed = true;
            }

            if (changed)
            {
                translation.UpdatedAt = review.NowUtc;
            }
        }

        var packChanged = false;
        if (review.RemoveTypicalPack)
        {
            product.TypicalPack = null;
            product.TypicalPackStatus = null;
            packChanged = true;
        }
        else if (review.TypicalPack is not null)
        {
            product.TypicalPack = review.TypicalPack;
            product.TypicalPackStatus = review.Approve ? ShopHintStatus.Reviewed : ShopHintStatus.Draft;
            packChanged = true;
        }
        else if (review.Approve && product.TypicalPack is not null && product.TypicalPackStatus != ShopHintStatus.Reviewed)
        {
            product.TypicalPackStatus = ShopHintStatus.Reviewed;
            packChanged = true;
        }

        if (packChanged)
        {
            product.UpdatedAt = review.NowUtc;
        }

        if (changed || packChanged)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        var term = translation?.ShopSearchTerm;
        var record = new ShopHintRecord(
            product.Id,
            term,
            term is null ? null : translation!.ShopSearchTermStatus,
            product.TypicalPack,
            product.TypicalPack is null ? null : product.TypicalPackStatus,
            await db.ShoppingListItems.AsNoTracking().CountAsync(i => i.ProductId == product.Id, cancellationToken))
        {
            Terms = TermsOf(allTranslations),
        };
        return new ShopHintReviewResult(ShopHintReviewOutcome.Done, record);
    }

    private static IReadOnlyList<ShopTermRecord> TermsOf(IEnumerable<ProductTranslation> rows) =>
        [.. rows.Where(t => t.ShopSearchTerm is not null && t.ShopSearchTermStatus is not null)
            .OrderBy(t => t.Lang)
            .Select(t => new ShopTermRecord(t.Lang, t.ShopSearchTerm!, t.ShopSearchTermStatus!.Value))];

    public async Task<CatalogueHintsUpdateResult> UpdateCatalogueHintsAsync(
        CatalogueHintsUpdate update,
        CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == update.ProductId, cancellationToken);
        if (product is null)
        {
            return new CatalogueHintsUpdateResult(CatalogueHintsUpdateOutcome.ProductNotFound, null, [], [], null);
        }

        var rows = await db.ProductTranslations.Where(t => t.ProductId == update.ProductId).ToListAsync(cancellationToken);
        var ordered = update.Languages.OrderBy(l => l.Lang).ToList();

        // Validate first so nothing is written on TranslationMissing.
        foreach (var l in ordered)
        {
            if (l.ShopSearchTerm is not null && l.Name is null && rows.All(r => r.Lang != l.Lang))
            {
                return new CatalogueHintsUpdateResult(CatalogueHintsUpdateOutcome.TranslationMissing, l.Lang, [], [], null);
            }
        }

        var hasSource = rows.Any(r => r.Status == TranslationStatus.Source);
        var nameChanges = new List<ProductNameChange>();
        foreach (var l in ordered)
        {
            if (l.Name is null)
            {
                continue;
            }

            var row = rows.FirstOrDefault(r => r.Lang == l.Lang);
            if (row is null)
            {
                var status = hasSource ? TranslationStatus.Reviewed : TranslationStatus.Source;
                hasSource = true;
                row = new ProductTranslation
                {
                    ProductId = update.ProductId,
                    Lang = l.Lang,
                    Name = l.Name,
                    Synonyms = [],
                    Status = status,
                    UpdatedAt = update.NowUtc,
                };
                db.ProductTranslations.Add(row);
                rows.Add(row);
                nameChanges.Add(new ProductNameChange(l.Lang, null, l.Name, null, status));
            }
            else
            {
                var oldName = row.Name;
                var oldStatus = row.Status;
                var newStatus = oldStatus == TranslationStatus.Source ? TranslationStatus.Source : TranslationStatus.Reviewed;
                if (oldName != l.Name || oldStatus != newStatus)
                {
                    row.Name = l.Name;
                    row.Status = newStatus;
                    row.UpdatedAt = update.NowUtc;
                }

                nameChanges.Add(new ProductNameChange(l.Lang, oldName, l.Name, oldStatus, newStatus));
            }
        }

        foreach (var l in ordered)
        {
            var row = rows.FirstOrDefault(r => r.Lang == l.Lang);
            if (row is null)
            {
                continue;
            }

            var changed = false;
            if (l.RemoveShopSearchTerm)
            {
                if (row.ShopSearchTerm is not null || row.ShopSearchTermStatus is not null)
                {
                    row.ShopSearchTerm = null;
                    row.ShopSearchTermStatus = null;
                    changed = true;
                }
            }
            else if (l.ShopSearchTerm is not null)
            {
                row.ShopSearchTerm = l.ShopSearchTerm;
                row.ShopSearchTermStatus = update.Approve ? ShopHintStatus.Reviewed : ShopHintStatus.Draft;
                changed = true;
            }
            else if (update.Approve && row.ShopSearchTerm is not null && row.ShopSearchTermStatus != ShopHintStatus.Reviewed)
            {
                row.ShopSearchTermStatus = ShopHintStatus.Reviewed;
                changed = true;
            }

            if (changed)
            {
                row.UpdatedAt = update.NowUtc;
            }
        }

        var packChanged = false;
        if (update.RemoveTypicalPack)
        {
            product.TypicalPack = null;
            product.TypicalPackStatus = null;
            packChanged = true;
        }
        else if (update.TypicalPack is not null)
        {
            product.TypicalPack = update.TypicalPack;
            product.TypicalPackStatus = update.Approve ? ShopHintStatus.Reviewed : ShopHintStatus.Draft;
            packChanged = true;
        }
        else if (update.Approve && product.TypicalPack is not null && product.TypicalPackStatus != ShopHintStatus.Reviewed)
        {
            product.TypicalPackStatus = ShopHintStatus.Reviewed;
            packChanged = true;
        }

        if (packChanged)
        {
            product.UpdatedAt = update.NowUtc;
        }

        await db.SaveChangesAsync(cancellationToken);

        var main = rows.FirstOrDefault(r => r.Lang == update.Language);
        var term = main?.ShopSearchTerm;
        var hints = new ShopHintRecord(
            product.Id,
            term,
            term is null ? null : main!.ShopSearchTermStatus,
            product.TypicalPack,
            product.TypicalPack is null ? null : product.TypicalPackStatus,
            await db.ShoppingListItems.AsNoTracking().CountAsync(i => i.ProductId == product.Id, cancellationToken))
        {
            Terms = TermsOf(rows),
        };
        var namesAfter = rows.OrderBy(r => r.Lang)
            .Select(r => new CatalogueProductNameRow(r.Lang, r.Name, [.. r.Synonyms], r.Status))
            .ToList();
        return new CatalogueHintsUpdateResult(CatalogueHintsUpdateOutcome.Done, null, nameChanges, namesAfter, hints);
    }
}

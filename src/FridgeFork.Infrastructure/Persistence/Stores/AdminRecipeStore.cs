using System.Text.Json;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>The admin recipe-review page: read a catalogue recipe in every language, edit one translation, classify.</summary>
public sealed class AdminRecipeStore(
    FridgeForkDbContext db,
    DbContextOptions<FridgeForkDbContext> options,
    TimeProvider time) : IAdminRecipeStore
{
    public async Task<AdminRecipeRecord?> GetAsync(Guid recipeId, CancellationToken cancellationToken)
    {
        var recipe = await db.Recipes
            .AsNoTracking()
            .Where(r => r.Id == recipeId)
            .Select(r => new
            {
                r.Id,
                r.Slug,
                r.Course,
                r.Cuisine,
                r.ClassificationStatus,
                r.SourceCategory,
                r.SourceUrl,
                r.Minutes,
                r.BaseServings,
                r.Origin,
                r.Visibility,
                r.RequestedVisibility,
                r.AuthorId,
                r.ExternalId,
                r.PrepMinutes,
                r.CookMinutes,
                r.Difficulty,
                r.ImageKey,
                r.ImageAttribution,
                r.ImageSourceUrl,
                r.ImageSearchStatus,
                r.ModerationNote,
                r.CreatedAt,
                r.UpdatedAt,
                r.AdminEditedAt,
                r.DeletedAt,
                r.DeletedBy,
                r.RowVersion,
                r.FinalWeightGrams,
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (recipe is null)
        {
            return null;
        }

        var translations = await db.RecipeTranslations
            .AsNoTracking()
            .Where(t => t.RecipeId == recipeId)
            .OrderBy(t => t.Lang)
            .ToListAsync(cancellationToken);

        var lines = await db.RecipeIngredients
            .AsNoTracking()
            .Include(i => i.Translations)
            .Where(i => i.RecipeId == recipeId)
            .OrderBy(i => i.Position)
            .ToListAsync(cancellationToken);

        var productIds = lines.Select(l => l.ProductId).Distinct().ToList();
        var products = await db.Products
            .AsNoTracking()
            .Include(p => p.Translations)
            .Where(p => productIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        var steps = await db.RecipeSteps
            .AsNoTracking()
            .Include(s => s.Translations)
            .Where(s => s.RecipeId == recipeId)
            .OrderBy(s => s.Order)
            .ToListAsync(cancellationToken);

        return new AdminRecipeRecord(
            recipe.Id,
            recipe.Slug,
            recipe.Course,
            recipe.Cuisine,
            recipe.ClassificationStatus,
            recipe.SourceCategory,
            recipe.SourceUrl,
            recipe.Minutes,
            recipe.BaseServings,
            [.. translations.Select(t => new AdminRecipeTranslation(
                t.Lang, t.Title, t.Description, t.Status, t.ReviewedBy, t.ReviewedAt, t.ApprovalBatchId, t.RowVersion))],
            [.. lines.Select(l =>
            {
                var product = products[l.ProductId];
                return new AdminRecipeIngredient(
                    l.Id,
                    l.Position,
                    l.ProductId,
                    product.Category,
                    product.IsPantryStaple,
                    l.Quantity,
                    l.IsOptional,
                    [.. product.Translations.OrderBy(n => n.Lang).Select(n => new AdminProductName(n.Lang, n.Name, n.Status))],
                    l.Translations.ToDictionary(n => n.Lang, n => n.Note));
            })],
            [.. steps.Select(s => new AdminRecipeStep(s.Order, s.Translations.ToDictionary(t => t.Lang, t => t.Text)))])
        {
            Origin = recipe.Origin,
            Visibility = recipe.Visibility,
            RequestedVisibility = recipe.RequestedVisibility,
            AuthorId = recipe.AuthorId,
            ExternalId = recipe.ExternalId,
            PrepMinutes = recipe.PrepMinutes,
            CookMinutes = recipe.CookMinutes,
            Difficulty = recipe.Difficulty,
            ImageKey = recipe.ImageKey,
            ImageAttribution = recipe.ImageAttribution,
            ImageSourceUrl = recipe.ImageSourceUrl,
            ImageSearchStatus = recipe.ImageSearchStatus,
            ModerationNote = recipe.ModerationNote,
            CreatedAt = recipe.CreatedAt,
            UpdatedAt = recipe.UpdatedAt,
            AdminEditedAt = recipe.AdminEditedAt,
            DeletedAt = recipe.DeletedAt,
            DeletedBy = recipe.DeletedBy,
            RowVersion = recipe.RowVersion,
            FinalWeightGrams = recipe.FinalWeightGrams,
        };
    }

    public Task<byte[]> SaveTranslationAsync(TranslationEdit edit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var now = time.GetUtcNow().UtcDateTime;

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var recipe = await tx.Recipes.FirstOrDefaultAsync(r => r.Id == edit.RecipeId, ct);
                var translation = recipe is not null
                    ? await tx.RecipeTranslations.FirstOrDefaultAsync(t => t.RecipeId == edit.RecipeId && t.Lang == edit.Lang, ct)
                    : null;
                if (recipe is null || translation is null)
                {
                    throw new EntityNotFoundException("RecipeTranslation", $"{edit.RecipeId}/{UnitOfWork.LangCode(edit.Lang)}");
                }

                if (recipe.DeletedAt is not null)
                {
                    throw new StateConflictException("recipe-deleted", "The recipe is deleted.");
                }

                // A source text is edited through the whole-recipe update, never through this path (the handler answers
                // 400 first; this guards a race where the stored row became the source).
                if (translation.Status == TranslationStatus.Source)
                {
                    throw new StateConflictException("translation-is-source", "The source-language text is edited with the recipe update.");
                }

                var statusBefore = translation.Status;
                recipe.AdminEditedAt = now;
                recipe.UpdatedAt = now;

                if (!translation.RowVersion.AsSpan().SequenceEqual(edit.ExpectedRowVersion))
                {
                    throw new ConcurrencyConflictException();
                }

                // The expected version is also the original value of the concurrency token, so a change between
                // the check above and the update still fails the UPDATE ... WHERE RowVersion = @expected.
                tx.Entry(translation).Property(t => t.RowVersion).OriginalValue = edit.ExpectedRowVersion;
                translation.Title = edit.Title;
                translation.Description = edit.Description;
                translation.UpdatedAt = now;

                var lines = await tx.RecipeIngredients
                    .Include(i => i.Translations.Where(n => n.Lang == edit.Lang))
                    .Where(i => i.RecipeId == edit.RecipeId)
                    .ToListAsync(ct);
                var productIds = lines.Select(l => l.ProductId).ToHashSet();

                await ApplyStepTextsAsync(tx, edit, ct);
                ApplyIngredientNotes(tx, edit, lines);
                await ApplyProductNamesAsync(tx, edit, productIds, now, ct);

                if (edit.Approve)
                {
                    translation.Status = TranslationStatus.Reviewed;
                    translation.ReviewedBy = edit.Actor.ActorId;
                    translation.ReviewedAt = now;
                    translation.ApprovalBatchId = null;
                }

                tx.AuditLogs.Add(TranslationApprovalStore.Audit(
                    edit.Actor,
                    edit.Approve && statusBefore != TranslationStatus.Reviewed
                        ? AuditActions.TranslationsApprove
                        : AuditActions.TranslationEdit,
                    "Recipe",
                    edit.RecipeId.ToString(),
                    now,
                    JsonSerializer.Serialize(
                        new
                        {
                            lang = UnitOfWork.LangCode(edit.Lang),
                            approved = edit.Approve,
                            statusBefore,
                            statusAfter = translation.Status,
                        },
                        UnitOfWork.Json)));

                await tx.SaveChangesAsync(ct);

                if (edit.Approve)
                {
                    await tx.ProductTranslations
                        .Where(p => p.Lang == edit.Lang
                            && p.Status == TranslationStatus.Draft
                            && productIds.Contains(p.ProductId))
                        .ExecuteUpdateAsync(
                            s => s.SetProperty(p => p.Status, TranslationStatus.Reviewed).SetProperty(p => p.UpdatedAt, now),
                            ct);
                    await TranslationApprovalStore.ConfirmClassificationAsync(tx, [edit.RecipeId], now, ct);
                }

                // SQL Server generated the new rowversion during SaveChanges; EF read it back.
                return (byte[])translation.RowVersion.Clone();
            },
            cancellationToken);
    }

    public Task UpdateClassificationAsync(ClassificationEdit edit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var now = time.GetUtcNow().UtcDateTime;

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var recipe = await tx.Recipes.FirstOrDefaultAsync(r => r.Id == edit.RecipeId, ct)
                    ?? throw new EntityNotFoundException("Recipe", edit.RecipeId.ToString());
                if (recipe.DeletedAt is not null)
                {
                    throw new StateConflictException("recipe-deleted", "The recipe is deleted.");
                }

                recipe.Course = edit.Course;
                recipe.Cuisine = edit.Cuisine.Trim().ToLowerInvariant();
                recipe.ClassificationStatus = ClassificationStatus.Confirmed;
                recipe.UpdatedAt = now;

                tx.AuditLogs.Add(TranslationApprovalStore.Audit(
                    edit.Actor,
                    AuditActions.RecipeClassify,
                    "Recipe",
                    edit.RecipeId.ToString(),
                    now,
                    JsonSerializer.Serialize(new { course = edit.Course, cuisine = recipe.Cuisine }, UnitOfWork.Json)));
                await tx.SaveChangesAsync(ct);
                return true;
            },
            cancellationToken);
    }

    private static async Task ApplyStepTextsAsync(FridgeForkDbContext tx, TranslationEdit edit, CancellationToken cancellationToken)
    {
        if (edit.StepTexts.Count == 0)
        {
            return;
        }

        var steps = await tx.RecipeSteps
            .Include(s => s.Translations.Where(t => t.Lang == edit.Lang))
            .Where(s => s.RecipeId == edit.RecipeId)
            .ToListAsync(cancellationToken);

        foreach (var (order, text) in edit.StepTexts)
        {
            var step = steps.FirstOrDefault(s => s.Order == order)
                ?? throw new EntityNotFoundException("RecipeStep", $"{edit.RecipeId}/{order}");
            var existing = step.Translations.FirstOrDefault(t => t.Lang == edit.Lang);
            if (existing is null)
            {
                step.Translations.Add(new RecipeStepTranslation { RecipeStepId = step.Id, Lang = edit.Lang, Text = text });
            }
            else
            {
                existing.Text = text;
            }
        }
    }

    private static void ApplyIngredientNotes(FridgeForkDbContext tx, TranslationEdit edit, List<RecipeIngredient> lines)
    {
        foreach (var (ingredientId, note) in edit.IngredientNotes)
        {
            var line = lines.FirstOrDefault(l => l.Id == ingredientId)
                ?? throw new EntityNotFoundException("RecipeIngredient", ingredientId.ToString());
            var existing = line.Translations.FirstOrDefault(n => n.Lang == edit.Lang);

            if (string.IsNullOrWhiteSpace(note))
            {
                if (existing is not null)
                {
                    tx.RecipeIngredientTranslations.Remove(existing);
                }
            }
            else if (existing is null)
            {
                line.Translations.Add(new RecipeIngredientTranslation { RecipeIngredientId = line.Id, Lang = edit.Lang, Note = note });
            }
            else
            {
                existing.Note = note;
            }
        }
    }

    private static async Task ApplyProductNamesAsync(
        FridgeForkDbContext tx,
        TranslationEdit edit,
        HashSet<Guid> recipeProductIds,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (edit.ProductNames.Count == 0)
        {
            return;
        }

        var ids = edit.ProductNames.Keys.ToList();
        var names = await tx.ProductTranslations
            .Where(p => ids.Contains(p.ProductId) && p.Lang == edit.Lang)
            .ToListAsync(cancellationToken);

        foreach (var (productId, name) in edit.ProductNames)
        {
            if (!recipeProductIds.Contains(productId))
            {
                throw new EntityNotFoundException("Product", productId.ToString());
            }

            var existing = names.FirstOrDefault(n => n.ProductId == productId);
            if (existing is null)
            {
                tx.ProductTranslations.Add(new ProductTranslation
                {
                    ProductId = productId,
                    Lang = edit.Lang,
                    Name = name,
                    Status = TranslationStatus.Draft,
                    UpdatedAt = now,
                });
            }
            else
            {
                existing.Name = name;
                existing.UpdatedAt = now;
            }
        }
    }
}

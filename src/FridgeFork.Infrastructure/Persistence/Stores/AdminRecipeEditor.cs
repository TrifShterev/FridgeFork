using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Admin recipe management: create, replace, soft-delete and restore. Every command is one serializable transaction
/// on a private context, audit row included. Expected versions become the original values of the concurrency
/// tokens, and every translation row is modified, so a concurrent write to any language fails the UPDATE.
/// </summary>
public sealed class AdminRecipeEditor(
    FridgeForkDbContext db,
    DbContextOptions<FridgeForkDbContext> options,
    TimeProvider time) : IAdminRecipeEditor
{
    internal const int MaxSlugAttempts = 5;
    private const int UniqueIndexViolation = 2601;
    private const int UniqueConstraintViolation = 2627;

    public async Task<IReadOnlySet<Guid>> FindExistingProductsAsync(
        IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        if (productIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var ids = productIds.Distinct().ToList();
        var found = await db.Products.AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => p.Id).ToListAsync(cancellationToken);
        return found.ToHashSet();
    }

    public async Task<Guid> CreateAsync(AdminRecipeCreate command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // A unique-key race on the slug is retried with the next free suffix, never surfaced as a 500.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await CreateOnceAsync(command, cancellationToken);
            }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex) && attempt < MaxSlugAttempts)
            {
                // Try again: the slug lookup now sees the row that won the race.
            }
        }
    }

    private Task<Guid> CreateOnceAsync(AdminRecipeCreate command, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var content = command.Content;

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var slug = await FreeSlugAsync(tx, command.BaseSlug, ct);
                var recipe = new Recipe
                {
                    Slug = slug,
                    Origin = Origin.Catalogue,
                    ContentSource = ContentSource.Admin,
                    ExternalId = null,
                    SourceHash = null,
                    CreatedAt = now,
                    UpdatedAt = now,
                    AdminEditedAt = now,
                };

                ApplyNeutralFields(recipe, content);
                foreach (var text in content.Translations)
                {
                    recipe.Translations.Add(NewTranslation(text, command.Actor, now));
                }

                AddChildren(recipe, content);
                tx.Recipes.Add(recipe);
                tx.AuditLogs.Add(TranslationApprovalStore.Audit(
                    command.Actor, AuditActions.RecipeCreate, "Recipe", recipe.Id.ToString(), now, command.AuditDetailsJson));
                await tx.SaveChangesAsync(ct);
                return recipe.Id;
            },
            cancellationToken);
    }

    public Task UpdateAsync(AdminRecipeUpdate command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = time.GetUtcNow().UtcDateTime;
        var content = command.Content;

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var recipe = await LoadForChangeAsync(tx, command.RecipeId, command.ExpectedVersion, deletedCode: "recipe-deleted", ct: ct);

                ApplyNeutralFields(recipe, content);
                recipe.UpdatedAt = now;
                recipe.AdminEditedAt = now;

                // Every existing translation row is modified, so a concurrent edit of any language fails the UPDATE.
                foreach (var row in recipe.Translations)
                {
                    row.UpdatedAt = now;
                }

                foreach (var text in content.Translations)
                {
                    var row = recipe.Translations.FirstOrDefault(t => t.Lang == text.Lang);
                    if (row is null)
                    {
                        recipe.Translations.Add(NewTranslation(text, command.Actor, now));
                        continue;
                    }

                    row.Title = text.Title;
                    row.Description = text.Description;
                    row.Status = text.Status;
                    if (text.StampReview)
                    {
                        row.ReviewedBy = command.Actor.ActorId;
                        row.ReviewedAt = now;
                        row.ApprovalBatchId = null;
                    }
                    else if (text.Status != TranslationStatus.Reviewed)
                    {
                        row.ReviewedBy = null;
                        row.ReviewedAt = null;
                        row.ApprovalBatchId = null;
                    }
                }

                // Delete before insert: the (RecipeId, Position) and (RecipeId, Order) indexes are unique.
                // Cascades remove the notes and step texts. A failed concurrency check below rolls this back.
                await tx.RecipeIngredients.Where(i => i.RecipeId == recipe.Id).ExecuteDeleteAsync(ct);
                await tx.RecipeSteps.Where(s => s.RecipeId == recipe.Id).ExecuteDeleteAsync(ct);
                recipe.Ingredients.Clear();
                recipe.Steps.Clear();
                AddChildren(recipe, content);

                tx.AuditLogs.Add(TranslationApprovalStore.Audit(
                    command.Actor, AuditActions.RecipeUpdate, "Recipe", recipe.Id.ToString(), now, command.AuditDetailsJson));
                await tx.SaveChangesAsync(ct);
                return true;
            },
            cancellationToken);
    }

    public Task DeleteAsync(AdminRecipeStateChange command, CancellationToken cancellationToken) =>
        ChangeStateAsync(command, AuditActions.RecipeDelete, deleting: true, cancellationToken);

    public Task RestoreAsync(AdminRecipeStateChange command, CancellationToken cancellationToken) =>
        ChangeStateAsync(command, AuditActions.RecipeRestore, deleting: false, cancellationToken);

    public Task<string?> SetPhotoAsync(AdminRecipePhotoSet command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = time.GetUtcNow().UtcDateTime;

        return UnitOfWork.RunAsync<string?>(
            options,
            async (tx, ct) =>
            {
                var recipe = await LoadForChangeAsync(tx, command.RecipeId, command.ExpectedVersion, deletedCode: "recipe-deleted", ct: ct);
                var previous = recipe.ImageKey;
                recipe.ImageKey = command.ImageKey;
                recipe.ImageAttribution = command.Attribution;
                recipe.ImageSourceUrl = command.SourceUrl;
                recipe.ImageSearchStatus = RecipeImageSearchStatus.Uploaded;
                recipe.ImageSearchedAt = now;
                recipe.UpdatedAt = now;

                tx.AuditLogs.Add(TranslationApprovalStore.Audit(
                    command.Actor, AuditActions.RecipePhotoSet, "Recipe", recipe.Id.ToString(), now, command.AuditDetailsJson));
                await tx.SaveChangesAsync(ct);
                return previous;
            },
            cancellationToken);
    }

    public Task<string> ClearPhotoAsync(AdminRecipeStateChange command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = time.GetUtcNow().UtcDateTime;

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var recipe = await LoadForChangeAsync(tx, command.RecipeId, command.ExpectedVersion, deletedCode: "recipe-deleted", ct: ct);
                var removed = recipe.ImageKey
                    ?? throw new StateConflictException("recipe-has-no-photo", "The recipe has no photo.");
                recipe.ImageKey = null;
                recipe.ImageAttribution = null;
                recipe.ImageSourceUrl = null;
                recipe.ImageSearchStatus = RecipeImageSearchStatus.NotSearched;
                recipe.ImageSearchedAt = null;
                recipe.UpdatedAt = now;

                tx.AuditLogs.Add(TranslationApprovalStore.Audit(
                    command.Actor, AuditActions.RecipePhotoRemove, "Recipe", recipe.Id.ToString(), now, command.AuditDetailsJson));
                await tx.SaveChangesAsync(ct);
                return removed;
            },
            cancellationToken);
    }

    private Task ChangeStateAsync(AdminRecipeStateChange command, string action, bool deleting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var now = time.GetUtcNow().UtcDateTime;

        return UnitOfWork.RunAsync(
            options,
            async (tx, ct) =>
            {
                var recipe = await LoadForChangeAsync(tx, command.RecipeId, command.ExpectedVersion, deletedCode: deleting ? "recipe-already-deleted" : null, ct: ct);
                recipe.DeletedAt = deleting ? now : null;
                recipe.DeletedBy = deleting ? command.Actor.ActorId : null;
                recipe.UpdatedAt = now;

                tx.AuditLogs.Add(TranslationApprovalStore.Audit(
                    command.Actor, action, "Recipe", recipe.Id.ToString(), now, command.AuditDetailsJson));
                await tx.SaveChangesAsync(ct);
                return true;
            },
            cancellationToken);
    }

    /// <summary>
    /// Loads the recipe with its translations (tracked), checks existence, deleted state and the expected version,
    /// and registers the expected values as the concurrency tokens' original values.
    /// </summary>
    private static async Task<Recipe> LoadForChangeAsync(
        FridgeForkDbContext tx,
        Guid recipeId,
        RecipeVersion expected,
        string? deletedCode,
        CancellationToken ct)
    {
        var recipe = await tx.Recipes
            .Include(r => r.Translations)
            .AsSplitQuery()
            .FirstOrDefaultAsync(r => r.Id == recipeId, ct)
            ?? throw new EntityNotFoundException("Recipe", recipeId.ToString());

        // deletedCode: the conflict code when the recipe is deleted; null means the command needs a deleted recipe (restore).
        if (deletedCode is null)
        {
            if (recipe.DeletedAt is null)
            {
                throw new StateConflictException("recipe-not-deleted", "The recipe is not deleted.");
            }
        }
        else if (recipe.DeletedAt is not null)
        {
            throw new StateConflictException(deletedCode, "The recipe is deleted.");
        }

        var current = new RecipeVersion(recipe.RowVersion, recipe.Translations.ToDictionary(t => t.Lang, t => t.RowVersion));
        if (!expected.SameAs(current))
        {
            throw new ConcurrencyConflictException();
        }

        tx.Entry(recipe).Property(r => r.RowVersion).OriginalValue = expected.Recipe;
        foreach (var row in recipe.Translations)
        {
            tx.Entry(row).Property(t => t.RowVersion).OriginalValue = expected.Translations[row.Lang];
        }

        return recipe;
    }

    internal static void ApplyNeutralFields(Recipe recipe, AdminRecipeContent content)
    {
        recipe.BaseServings = content.BaseServings;
        recipe.Minutes = content.Minutes;
        recipe.PrepMinutes = content.PrepMinutes;
        recipe.CookMinutes = content.CookMinutes;
        recipe.Difficulty = content.Difficulty;
        recipe.Course = content.Course;
        recipe.Cuisine = content.Cuisine;
        recipe.ClassificationStatus = content.Classification;
        if (recipe.Visibility != content.Visibility)
        {
            recipe.RequestedVisibility = null;
        }

        recipe.Visibility = content.Visibility;
        recipe.SourceUrl = content.SourceUrl;
        recipe.FinalWeightGrams = content.FinalWeightGrams;
        if (content.ServingsSource is { } servingsSource)
        {
            recipe.ServingsSource = servingsSource;
        }
    }

    private static RecipeTranslation NewTranslation(AdminRecipeTextWrite text, ActorContext actor, DateTime now) =>
        new()
        {
            Lang = text.Lang,
            Title = text.Title,
            Description = text.Description,
            Status = text.Status,
            ReviewedBy = text.StampReview ? actor.ActorId : null,
            ReviewedAt = text.StampReview ? now : null,
            UpdatedAt = now,
        };

    internal static void AddChildren(Recipe recipe, AdminRecipeContent content)
    {
        var position = 1;
        foreach (var ingredient in content.Ingredients)
        {
            var line = new RecipeIngredient
            {
                Position = position++,
                ProductId = ingredient.ProductId,
                Quantity = ingredient.Quantity,
                IsOptional = ingredient.IsOptional,
            };
            foreach (var (lang, note) in ingredient.Notes)
            {
                if (!string.IsNullOrWhiteSpace(note))
                {
                    line.Translations.Add(new RecipeIngredientTranslation { Lang = lang, Note = note });
                }
            }

            recipe.Ingredients.Add(line);
        }

        var order = 1;
        foreach (var step in content.Steps)
        {
            var row = new RecipeStep { Order = order++ };
            foreach (var (lang, text) in step.Texts)
            {
                row.Translations.Add(new RecipeStepTranslation { Lang = lang, Text = text });
            }

            recipe.Steps.Add(row);
        }
    }

    internal static async Task<string> FreeSlugAsync(FridgeForkDbContext tx, string baseSlug, CancellationToken cancellationToken)
    {
        var candidate = baseSlug;
        for (var suffix = 2; await tx.Recipes.AnyAsync(r => r.Slug == candidate, cancellationToken); suffix++)
        {
            candidate = Slug.WithSuffix(baseSlug, suffix.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return candidate;
    }

    internal static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is SqlException { Number: UniqueIndexViolation or UniqueConstraintViolation };
}

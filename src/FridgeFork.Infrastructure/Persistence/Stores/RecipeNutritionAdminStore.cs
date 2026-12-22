using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Moderation;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary><see cref="IRecipeNutritionAdminStore"/>: the admin view of a recipe's nutrition row and the hide switch.</summary>
public sealed class RecipeNutritionAdminStore(FridgeForkDbContext db) : IRecipeNutritionAdminStore
{
    public async Task<RecipeNutritionLookup?> GetAsync(Guid recipeId, CancellationToken cancellationToken)
    {
        var recipe = await db.Recipes.AsNoTracking()
            .Where(r => r.Id == recipeId)
            .Select(r => new
            {
                r.Slug,
                r.BaseServings,
                r.FinalWeightGrams,
                IsDeleted = r.DeletedAt != null,
                r.DishType,
                r.DishTypeSource,
                r.DishTypeConfidence,
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (recipe is null)
        {
            return null;
        }

        RecipeNutritionRecord? record = null;
        if (await RecipeNutritionProjection.RowAsync(db, recipeId, cancellationToken) is { } row)
        {
            var codes = await RecipeNutritionProjection.SourceCodesAsync(db, recipeId, cancellationToken);
            record = RecipeNutritionProjection.ToRecord(row, recipe.FinalWeightGrams, codes);
        }

        return new RecipeNutritionLookup(
            recipeId, recipe.Slug, recipe.BaseServings, recipe.IsDeleted, record,
            recipe.DishType, recipe.DishTypeSource, recipe.DishTypeConfidence);
    }

    public async Task<RecipeNutritionHiddenOutcome> SetHiddenAsync(RecipeNutritionHiddenChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        if (!await db.Recipes.AsNoTracking().AnyAsync(r => r.Id == change.RecipeId, cancellationToken))
        {
            return RecipeNutritionHiddenOutcome.RecipeNotFound;
        }

        var row = await db.RecipeNutrition.FirstOrDefaultAsync(n => n.RecipeId == change.RecipeId, cancellationToken);
        if (row is null)
        {
            return RecipeNutritionHiddenOutcome.NotCalculated;
        }

        var changed = row.HiddenByAdmin != change.Hidden;
        if (changed)
        {
            row.HiddenByAdmin = change.Hidden;
            row.HiddenAt = change.Hidden ? change.At : null;
            row.HiddenBy = change.Hidden ? change.ActorId : null;
        }

        // The audit row joins the same SaveChanges: one commit, one transaction.
        AddAudit(change.Audit, change.At);
        await db.SaveChangesAsync(cancellationToken);
        return changed ? RecipeNutritionHiddenOutcome.Changed : RecipeNutritionHiddenOutcome.Unchanged;
    }

    public async Task<RecipeDishTypeOutcome> SetDishTypeAsync(RecipeDishTypeChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        var recipe = await db.Recipes.FirstOrDefaultAsync(r => r.Id == change.RecipeId, cancellationToken);
        if (recipe is null)
        {
            return RecipeDishTypeOutcome.RecipeNotFound;
        }

        var changed = recipe.DishType != change.DishType
            || recipe.DishTypeSource != change.Source
            || recipe.DishTypeConfidence != change.Confidence;
        if (changed)
        {
            recipe.DishType = change.DishType;
            recipe.DishTypeSource = change.Source;
            recipe.DishTypeConfidence = change.Confidence;
            if (await db.RecipeNutrition.FirstOrDefaultAsync(n => n.RecipeId == change.RecipeId, cancellationToken) is { } row)
            {
                row.IsStale = true;
                row.StaleSince = change.At;
            }
        }

        AddAudit(change.Audit, change.At);
        try
        {
            await db.SaveChangesLastWriterWinsAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException("The recipe was changed by someone else.", ex);
        }

        return changed ? RecipeDishTypeOutcome.Changed : RecipeDishTypeOutcome.Unchanged;
    }

    private void AddAudit(AuditEntry audit, DateTime at) => db.AuditLogs.Add(new AuditLog
    {
        ActorId = audit.ActorId,
        Action = audit.Action,
        TargetType = audit.TargetType,
        TargetId = audit.TargetId,
        Ip = audit.Ip,
        At = at,
        DetailsJson = audit.DetailsJson,
    });
}

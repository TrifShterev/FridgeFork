using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Domain.Nutrition;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// <see cref="IRecipeNutritionStore"/>: writes <c>RecipeNutrition</c> and its capped history, marks rows stale through
/// the ingredient index and serves the recalculation queue.
/// </summary>
public sealed class RecipeNutritionStore(FridgeForkDbContext db) : IRecipeNutritionStore
{
    private const int HistoryKeep = 10;
    private const int ChunkSize = 1000;

    public async Task UpsertAsync(IReadOnlyList<RecipeNutritionWrite> writes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writes);
        if (writes.Count == 0)
        {
            return;
        }

        // At most one write per recipe: the last one wins.
        var byRecipe = new Dictionary<Guid, RecipeNutritionWrite>(writes.Count);
        foreach (var write in writes)
        {
            byRecipe[write.RecipeId] = write;
        }

        var idSet = byRecipe.Keys.ToHashSet();
        var ownTransaction = await RecipeNutritionRows.InTransactionAsync(
            db,
            async (own, token) =>
            {
                await WriteAsync(byRecipe, idSet, own, token);
                return own;
            },
            cancellationToken);

        // Only now is the save final (a failed commit of our own transaction retries with the changes still pending).
        if (ownTransaction)
        {
            db.ChangeTracker.AcceptAllChanges();
        }

        RecipeNutritionRows.Detach(db, idSet);
    }

    private async Task WriteAsync(
        Dictionary<Guid, RecipeNutritionWrite> byRecipe,
        HashSet<Guid> idSet,
        bool ownTransaction,
        CancellationToken cancellationToken)
    {
        RecipeNutritionRows.Detach(db, idSet);

        var ids = byRecipe.Keys.ToArray();
        var existingRecipes = new HashSet<Guid>();
        var rows = new Dictionary<Guid, RecipeNutrition>();
        var histories = new Dictionary<Guid, List<RecipeNutritionHistory>>();
        foreach (var chunk in ids.Chunk(ChunkSize))
        {
            existingRecipes.UnionWith(await db.Recipes.AsNoTracking().Where(r => chunk.Contains(r.Id)).Select(r => r.Id).ToListAsync(cancellationToken));
            foreach (var history in await db.RecipeNutritionHistory.Where(h => chunk.Contains(h.RecipeId)).ToListAsync(cancellationToken))
            {
                if (!histories.TryGetValue(history.RecipeId, out var list))
                {
                    histories[history.RecipeId] = list = [];
                }

                list.Add(history);
            }
        }

        // Locked before the acceptance on a row is evaluated, so an accept or undo of the same recipe waits for this commit.
        foreach (var row in await RecipeNutritionRows.Locked(db, ids).ToListAsync(cancellationToken))
        {
            rows[row.RecipeId] = row;
        }

        foreach (var (recipeId, write) in byRecipe)
        {
            if (!existingRecipes.Contains(recipeId))
            {
                continue;
            }

            var addHistory = false;
            if (!rows.TryGetValue(recipeId, out var row))
            {
                row = new RecipeNutrition { RecipeId = recipeId };
                db.RecipeNutrition.Add(row);
                Apply(row, write);
                addHistory = true;
            }
            else if (row.CalcVersion == write.CalcVersion && row.InputHash.AsSpan().SequenceEqual(write.InputHash))
            {
                row.IsStale = IsStillStale(row, write);

                // Determined by the hashed inputs; fills rows calculated before the column existed.
                row.EstimatedFinalWeightGrams = write.EstimatedFinalWeightGrams;
                ApplyReview(row, write);
            }
            else
            {
                var changed = row.Status != write.Status || row.EnergyKcal != write.Total?.EnergyKcal;
                Apply(row, write);
                addHistory = changed;
            }

            if (!addHistory)
            {
                continue;
            }

            histories.TryGetValue(recipeId, out var existing);
            existing ??= [];
            var added = new RecipeNutritionHistory
            {
                Id = Guid.CreateVersion7(),
                RecipeId = recipeId,
                CalcVersion = write.CalcVersion,
                Status = write.Status,
                EnergyKcal = write.Total?.EnergyKcal,
                Trigger = write.Trigger,
                CalculatedAt = write.CalculatedAt,
            };
            db.RecipeNutritionHistory.Add(added);

            // Keep the 10 newest (CalculatedAt, then id) of this recipe, the new row included.
            var surplus = existing.Append(added)
                .OrderByDescending(h => h.CalculatedAt).ThenByDescending(h => h.Id)
                .Skip(HistoryKeep)
                .ToList();
            foreach (var old in surplus)
            {
                if (ReferenceEquals(old, added))
                {
                    db.Entry(added).State = EntityState.Detached;
                }
                else
                {
                    db.RecipeNutritionHistory.Remove(old);
                }
            }
        }

        await db.SaveChangesAsync(acceptAllChangesOnSuccess: !ownTransaction, cancellationToken);
    }

    public Task<int> MarkStaleByProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
        MarkStaleAsync(db.RecipeNutrition, productIds, cancellationToken);

    public Task<int> MarkStaleByProductsWithDishTypeAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
        // The same rule as NutritionLabel.Effective: a low-confidence AI label counts as none.
        MarkStaleAsync(
            db.RecipeNutrition.Where(n => db.Recipes.Any(r => r.Id == n.RecipeId
                && r.DishType != null
                && !(r.DishTypeSource == LabelSource.Ai && r.DishTypeConfidence == LabelConfidence.Low))),
            productIds,
            cancellationToken);

    private async Task<int> MarkStaleAsync(IQueryable<RecipeNutrition> scope, IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        if (productIds.Count == 0)
        {
            return 0;
        }

        // Rows that are already stale are not counted again, so the result is the number newly marked.
        // A row already stale is not counted again, but its StaleSince moves forward, so a calculation running right now
        // (which started before this mark) cannot clear the flag.
        var now = DateTime.UtcNow;
        var marked = 0;
        foreach (var chunk in productIds.Distinct().Chunk(ChunkSize))
        {
            marked += await scope
                .Where(n => !n.IsStale && db.RecipeIngredients.Any(i => i.RecipeId == n.RecipeId && chunk.Contains(i.ProductId)))
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsStale, true).SetProperty(n => n.StaleSince, now), cancellationToken);
            await scope
                .Where(n => n.IsStale && n.StaleSince != now && db.RecipeIngredients.Any(i => i.RecipeId == n.RecipeId && chunk.Contains(i.ProductId)))
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.StaleSince, now), cancellationToken);
        }

        return marked;
    }

    public async Task<IReadOnlyList<Guid>> ReadRecalculationQueueAsync(int currentVersion, int take, CancellationToken cancellationToken)
    {
        if (take <= 0)
        {
            return [];
        }

        take = Math.Min(take, 500);
        var result = new List<Guid>(take);

        result.AddRange(await db.RecipeNutrition.AsNoTracking()
            .Where(n => n.IsStale)
            .OrderBy(n => n.RecipeId)
            .Select(n => n.RecipeId)
            .Take(take)
            .ToListAsync(cancellationToken));

        if (result.Count < take)
        {
            result.AddRange(await db.RecipeNutrition.AsNoTracking()
                .Where(n => !n.IsStale && n.CalcVersion < currentVersion)
                .OrderBy(n => n.RecipeId)
                .Select(n => n.RecipeId)
                .Take(take - result.Count)
                .ToListAsync(cancellationToken));
        }

        if (result.Count < take)
        {
            result.AddRange(await db.Recipes.AsNoTracking()
                .Where(r => r.DeletedAt == null && !db.RecipeNutrition.Any(n => n.RecipeId == r.Id))
                .OrderBy(r => r.Id)
                .Select(r => r.Id)
                .Take(take - result.Count)
                .ToListAsync(cancellationToken));
        }

        return result;
    }

    private static void Apply(RecipeNutrition row, RecipeNutritionWrite write)
    {
        row.CalcVersion = write.CalcVersion;
        row.InputHash = write.InputHash;
        row.Status = write.Status;
        row.EnergyKcal = write.Total?.EnergyKcal;
        row.ProteinG = write.Total?.ProteinG;
        row.CarbohydrateG = write.Total?.CarbohydrateG;
        row.FatG = write.Total?.FatG;
        row.FibreG = write.Total?.FibreG;
        row.SugarsG = write.Total?.SugarsG;
        row.SaltG = write.Total?.SaltG;
        row.EstimatedFinalWeightGrams = write.EstimatedFinalWeightGrams;
        row.BaseServings = write.BaseServings;
        row.ExcludedJson = write.ExcludedJson;
        row.LinesTotal = write.LinesTotal;
        row.LinesCalculated = write.LinesCalculated;
        ApplyReview(row, write);
        row.IsStale = IsStillStale(row, write);
        row.CalculatedAt = write.CalculatedAt;
    }

    /// <summary>The fired rules, and the flag they give with the acceptance on the row (which is never written here).</summary>
    private static void ApplyReview(RecipeNutrition row, RecipeNutritionWrite write)
    {
        row.ReviewRules = write.ReviewRules;
        row.NeedsReview = write.NeedsReviewWith(RecipeNutritionRows.Acceptance(row));
    }

    /// <summary>
    /// A mark that landed after the calculation started (<c>StaleSince &gt; CalculatedAt</c>) is newer than the inputs the
    /// calculation read, so it survives; <c>StaleSince</c> is kept as it was.
    /// </summary>
    private static bool IsStillStale(RecipeNutrition row, RecipeNutritionWrite write) =>
        row.IsStale && row.StaleSince is { } since && since > write.CalculatedAt;
}

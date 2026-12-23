using System.Data.SqlTypes;
using System.Text.Json;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Nutrition;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// The row lock every writer of <c>RecipeNutrition.NeedsReview</c> takes before it evaluates the Admin acceptance
/// (recalculation, accept/undo, import), so those writers serialise per row.
/// </summary>
internal static class RecipeNutritionRows
{
    /// <summary>
    /// The rows of <paramref name="recipeIds"/> under an update lock held until the transaction ends. The loop join seeks
    /// one key after the other in the order of the ids (SQL Server's GUID order), so two batches cannot lock in opposite
    /// orders. Do not compose over the result: the statement is sent as written.
    /// </summary>
    public static IQueryable<RecipeNutrition> Locked(FridgeForkDbContext db, IEnumerable<Guid> recipeIds)
    {
        var ids = JsonSerializer.Serialize(recipeIds.OrderBy(id => new SqlGuid(id)));
        return db.RecipeNutrition.FromSql(
            $"""
             SELECT n.*
             FROM OPENJSON({ids}) WITH (RecipeId uniqueidentifier '$') AS ids
             INNER LOOP JOIN [RecipeNutrition] AS n WITH (UPDLOCK, ROWLOCK, FORCESEEK) ON n.[RecipeId] = ids.[RecipeId]
             """);
    }

    /// <summary>The acceptance stored on the row, valid or not.</summary>
    public static RecipeReviewAcceptance? Acceptance(RecipeNutrition row) =>
        RecipeReviewAcceptance.From(row.ReviewAcceptedRules, row.ReviewAcceptedKcalPerServing);

    /// <summary>
    /// Runs <paramref name="work"/> in the caller's transaction when there is one, else in its own, inside the execution
    /// strategy (a transient error retries the whole unit). The argument of <paramref name="work"/> is true in the second case.
    /// </summary>
    public static async Task<T> InTransactionAsync<T>(
        FridgeForkDbContext db,
        Func<bool, CancellationToken, Task<T>> work,
        CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is not null)
        {
            return await work(false, cancellationToken);
        }

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(
            async token =>
            {
                await using var transaction = await db.Database.BeginTransactionAsync(token);
                var result = await work(true, token);
                await transaction.CommitAsync(token);
                return result;
            },
            cancellationToken);
    }

    /// <summary>
    /// Forgets tracked rows of these recipes: a tracked instance would hide what the locked read returns (and a failed
    /// attempt leaves its changes behind).
    /// </summary>
    public static void Detach(FridgeForkDbContext db, IReadOnlySet<Guid> recipeIds)
    {
        foreach (var entry in db.ChangeTracker.Entries<RecipeNutrition>().Where(e => recipeIds.Contains(e.Entity.RecipeId)).ToList())
        {
            entry.State = EntityState.Detached;
        }

        foreach (var entry in db.ChangeTracker.Entries<RecipeNutritionHistory>().Where(e => recipeIds.Contains(e.Entity.RecipeId)).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }
}

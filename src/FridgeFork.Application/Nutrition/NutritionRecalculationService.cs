using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Nutrition;

/// <summary>The outcome of one <see cref="NutritionRecalculationService.RunAsync"/>.</summary>
/// <param name="Requested">Ids asked for.</param>
/// <param name="Calculated">Recipes the calculator produced a result for (existing recipes only).</param>
/// <param name="Failed">Recipes whose calculation threw (reported through <see cref="NutritionRecalculationHooks.OnFailed"/> and skipped).</param>
/// <param name="Missing">Ids that no longer exist.</param>
/// <param name="FailedIds">The ids behind <paramref name="Failed"/>.</param>
public sealed record NutritionRecalculationRun(int Requested, int Calculated, int Failed, int Missing, IReadOnlyList<Guid> FailedIds)
{
    /// <summary>Nothing asked, nothing done.</summary>
    public static NutritionRecalculationRun Empty { get; } = new(0, 0, 0, 0, []);
}

/// <summary>
/// Receives every calculator result of a run (the importer's <c>calc-nutrition</c> report collector implements it).
/// Called on the runner's thread, once per calculated recipe, before the batch is stored.
/// </summary>
public interface INutritionResultSink
{
    /// <summary>One result with the inputs it came from.</summary>
    void Add(NutritionRecipeInput recipe, NutritionResult result, IReadOnlyDictionary<Guid, NutritionProductInput> products);
}

/// <summary>Optional callbacks and the clock of a <see cref="NutritionRecalculationService.RunAsync"/>.</summary>
public sealed record NutritionRecalculationHooks
{
    /// <summary>A recipe whose calculation threw (it is skipped; the batch goes on).</summary>
    public Action<Guid, Exception>? OnFailed { get; init; }

    /// <summary>A batch was stored (never called on a dry run). The API patches the catalogue index from it.</summary>
    public Action<IReadOnlyList<RecipeNutritionWrite>>? OnStored { get; init; }

    /// <summary>After each batch: (ids done, ids requested).</summary>
    public Action<int, int>? OnProgress { get; init; }

    /// <summary>The clock for <c>CalculatedAt</c> (default <see cref="TimeProvider.System"/>).</summary>
    public TimeProvider? Time { get; init; }

    /// <summary>
    /// The importer's console output: one line per failed recipe and a progress line every 5,000 recipes (and at the end).
    /// </summary>
    public static NutritionRecalculationHooks Writing(TextWriter log)
    {
        ArgumentNullException.ThrowIfNull(log);
        return new NutritionRecalculationHooks
        {
            OnFailed = (id, ex) => log.WriteLine($"  recipe {id}: calculation failed ({ex.GetType().Name}: {ex.Message}); skipped."),
            OnProgress = (done, total) =>
            {
                if (done % 5000 < NutritionRecalculationService.BatchSize || done == total)
                {
                    log.WriteLine($"  {done:N0}/{total:N0} recipes");
                }
            },
        };
    }
}

/// <summary>
/// The nutrition recalculation loop (plan section 5.5), through the ports only: <see cref="INutritionInputReader"/> then
/// <see cref="NutritionCalculator"/> then <see cref="IRecipeNutritionStore"/>, in batches of <see cref="BatchSize"/>.
/// Shared by the importer's <c>calc-nutrition</c> / E2E seed and the API (<see cref="NutritionRecalculator"/>: the
/// recalculation worker and the recipe write handlers).
/// <list type="bullet">
/// <item><b>Stale race:</b> each batch takes its <c>CalculatedAt</c> <i>before</i> reading the inputs, so a
/// <see cref="IRecipeNutritionStore.MarkStaleByProductsAsync"/> that lands while the batch runs (<c>StaleSince &gt;
/// CalculatedAt</c>) survives the write and the row is picked up again.</item>
/// <item>A recipe whose calculation throws is reported with its id and skipped; it never blocks the batch.</item>
/// <item>A read or store failure is not caught: the batch is not stored and the exception reaches the caller.</item>
/// </list>
/// </summary>
public static class NutritionRecalculationService
{
    /// <summary>Recipes per read and per store call (the ports' limit).</summary>
    public const int BatchSize = 500;

    /// <summary>Recalculates <paramref name="recipeIds"/> and stores the results (unless <paramref name="dryRun"/>).</summary>
    /// <param name="reader">The input reader.</param>
    /// <param name="store">The result store.</param>
    /// <param name="yields">
    /// The yield factors of the estimated final weight (the <see cref="CookingYieldTable"/> singleton of
    /// <c>AddPersistence()</c>, or <c>CookingYieldTableLoader.Load()</c> in the importer). Required on purpose: a run without
    /// it would store results without the estimate. Tests that do not care pass <see cref="CookingYieldTable.Empty"/>.
    /// </param>
    /// <param name="recipeIds">The recipes (any number; read in batches of <see cref="BatchSize"/>).</param>
    /// <param name="trigger">What caused it (history rows).</param>
    /// <param name="dryRun">Calculate only: nothing is stored and <see cref="NutritionRecalculationHooks.OnStored"/> is not called.</param>
    /// <param name="sink">Receives every result (the importer's report), or null.</param>
    /// <param name="cancellationToken">Cancellation (checked between batches and passed to the ports).</param>
    /// <param name="hooks">Callbacks and clock, or null.</param>
    public static async Task<NutritionRecalculationRun> RunAsync(
        INutritionInputReader reader,
        IRecipeNutritionStore store,
        CookingYieldTable yields,
        IReadOnlyList<Guid> recipeIds,
        NutritionTrigger trigger,
        bool dryRun,
        INutritionResultSink? sink,
        CancellationToken cancellationToken,
        NutritionRecalculationHooks? hooks = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(yields);
        ArgumentNullException.ThrowIfNull(recipeIds);
        var time = hooks?.Time ?? TimeProvider.System;
        var calculated = 0;
        var missing = 0;
        var done = 0;
        var failedIds = new List<Guid>();
        var ids = recipeIds.Distinct().ToList();
        foreach (var page in ids.Chunk(BatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Taken before the read: a stale mark made after this moment survives the write (IRecipeNutritionStore).
            var startedAt = time.GetUtcNow().UtcDateTime;
            var batch = await reader.ReadAsync(page, cancellationToken);
            missing += page.Length - batch.Recipes.Count;

            var writes = new List<RecipeNutritionWrite>(batch.Recipes.Count);
            foreach (var recipe in batch.Recipes)
            {
                try
                {
                    var result = NutritionCalculator.Calculate(recipe, batch.Products, yields);
                    sink?.Add(recipe, result, batch.Products);
                    writes.Add(RecipeNutritionWrite.From(result, trigger, startedAt));
                    calculated++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failedIds.Add(recipe.RecipeId);
                    hooks?.OnFailed?.Invoke(recipe.RecipeId, ex);
                }
            }

            if (!dryRun && writes.Count > 0)
            {
                await store.UpsertAsync(writes, cancellationToken);
                hooks?.OnStored?.Invoke(writes);
            }

            done += page.Length;
            hooks?.OnProgress?.Invoke(done, ids.Count);
        }

        return new NutritionRecalculationRun(recipeIds.Count, calculated, failedIds.Count, missing, failedIds);
    }
}

using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Importer.Nutrition;

/// <summary>The outcome of one <see cref="NutritionRecalculation.RunAsync"/>.</summary>
/// <param name="Requested">Ids asked for.</param>
/// <param name="Calculated">Recipes the calculator produced a result for (existing recipes only).</param>
/// <param name="Failed">Recipes that threw (logged with their id and skipped).</param>
/// <param name="Missing">Ids that no longer exist.</param>
internal sealed record RecalculationRun(int Requested, int Calculated, int Failed, int Missing);

/// <summary>
/// The batch loop of the nutrition recalculation (plan section 5.5, M6): <c>INutritionInputReader</c> then <c>NutritionCalculator</c> then
/// <c>IRecipeNutritionStore</c>, in batches of 500, through the ports only. It is written so the API's recalculation worker can run the
/// very same loop (the handoff proposes moving it to <c>Application/Nutrition</c> as <c>NutritionRecalculation</c>).
/// <para>
/// <b>Stale race:</b> each batch takes its <c>CalculatedAt</c> <i>before</i> reading the inputs, so a mark that lands while the batch is
/// running (<c>StaleSince &gt; CalculatedAt</c>) survives the write. A recipe that throws is reported with its id and skipped.
/// </para>
/// </summary>
internal static class NutritionRecalculation
{
    public const int BatchSize = 500;

    public static async Task<RecalculationRun> RunAsync(
        INutritionInputReader reader,
        IRecipeNutritionStore store,
        IReadOnlyList<Guid> recipeIds,
        NutritionTrigger trigger,
        bool dryRun,
        NutritionStatsCollector? collector,
        CancellationToken ct,
        TextWriter? log = null)
    {
        var calculated = 0;
        var failed = 0;
        var missing = 0;
        var done = 0;
        foreach (var page in recipeIds.Chunk(BatchSize))
        {
            ct.ThrowIfCancellationRequested();
            var startedAt = DateTime.UtcNow;
            var batch = await reader.ReadAsync(page, ct);
            missing += page.Length - batch.Recipes.Count;

            var writes = new List<RecipeNutritionWrite>(batch.Recipes.Count);
            foreach (var recipe in batch.Recipes)
            {
                try
                {
                    var result = NutritionCalculator.Calculate(recipe, batch.Products);
                    collector?.Add(recipe, result, batch.Products);
                    writes.Add(RecipeNutritionWrite.From(result, trigger, startedAt));
                    calculated++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    log?.WriteLine($"  recipe {recipe.RecipeId}: calculation failed ({ex.GetType().Name}: {ex.Message}); skipped.");
                }
            }

            if (!dryRun && writes.Count > 0)
            {
                await store.UpsertAsync(writes, ct);
            }

            done += page.Length;
            if (log is not null && (done % 5000 < BatchSize || done == recipeIds.Count))
            {
                log.WriteLine($"  {done:N0}/{recipeIds.Count:N0} recipes");
            }
        }

        return new RecalculationRun(recipeIds.Count, calculated, failed, missing);
    }
}

/// <summary>
/// Aggregates calculator results for the <c>calc-nutrition</c> report: status per content source, plausibility, the exclusion reasons and
/// the "top blockers" (products that keep the most recipes from a full value).
/// </summary>
internal sealed class NutritionStatsCollector(IReadOnlyDictionary<Guid, ContentSource> contentSources)
{
    public sealed class Blocker
    {
        public int Recipes;
        public int SoleBlocker;
        public int UnavailableRecipes;
        public NutritionMatchStatus MatchStatus;
        public Dictionary<(NutritionExclusionReason Reason, Unit? Unit), int> Reasons { get; } = [];
    }

    public Dictionary<(ContentSource Source, NutritionStatus Status), int> Status { get; } = [];

    public Dictionary<ContentSource, int> NeedsReview { get; } = [];

    public Dictionary<PlausibilityRule, int> PlausibilityRules { get; } = [];

    /// <summary>Per reason: how many excluded lines, and in how many distinct recipes.</summary>
    public Dictionary<NutritionExclusionReason, (int Lines, int Recipes)> Reasons { get; } = [];

    public Dictionary<Guid, Blocker> Blockers { get; } = [];

    public int Total { get; private set; }

    public void Add(NutritionRecipeInput recipe, NutritionResult result, IReadOnlyDictionary<Guid, NutritionProductInput> products)
    {
        Total++;
        var source = contentSources.GetValueOrDefault(recipe.RecipeId, ContentSource.Gotvach);
        Status[(source, result.Status)] = Status.GetValueOrDefault((source, result.Status)) + 1;

        if (result.NeedsReview)
        {
            NeedsReview[source] = NeedsReview.GetValueOrDefault(source) + 1;
            foreach (var rule in result.Plausibility.Select(p => p.Rule).Distinct())
            {
                PlausibilityRules[rule] = PlausibilityRules.GetValueOrDefault(rule) + 1;
            }
        }

        if (result.Excluded.Count == 0)
        {
            return;
        }

        var unitByPosition = recipe.Lines.ToDictionary(l => l.Position, l => l.Quantity.Unit);
        foreach (var reasonGroup in result.Excluded.GroupBy(e => e.Reason))
        {
            var (lines, recipes) = Reasons.GetValueOrDefault(reasonGroup.Key);
            Reasons[reasonGroup.Key] = (lines + reasonGroup.Count(), recipes + 1);
        }

        var distinctProducts = result.Excluded.Select(e => e.ProductId).Distinct().Count();
        foreach (var byProduct in result.Excluded.GroupBy(e => e.ProductId))
        {
            if (!Blockers.TryGetValue(byProduct.Key, out var blocker))
            {
                Blockers[byProduct.Key] = blocker = new Blocker
                {
                    MatchStatus = products.TryGetValue(byProduct.Key, out var p) ? p.MatchStatus : NutritionMatchStatus.Unmatched,
                };
            }

            blocker.Recipes++;
            if (distinctProducts == 1)
            {
                blocker.SoleBlocker++;
            }

            if (result.Status == NutritionStatus.Unavailable)
            {
                blocker.UnavailableRecipes++;
            }

            foreach (var line in byProduct)
            {
                var unit = unitByPosition.TryGetValue(line.Position, out var u) ? u : (Unit?)null;
                var key = (line.Reason, line.Reason is NutritionExclusionReason.NoDensity or NutritionExclusionReason.NoUnitWeight ? unit : null);
                blocker.Reasons[key] = blocker.Reasons.GetValueOrDefault(key) + 1;
            }
        }
    }
}

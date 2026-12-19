using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Importer.Nutrition;

/// <summary>
/// Aggregates calculator results for the <c>calc-nutrition</c> report: status per content source, plausibility, the exclusion reasons and
/// the "top blockers" (products that keep the most recipes from a full value).
/// </summary>
internal sealed class NutritionStatsCollector(IReadOnlyDictionary<Guid, ContentSource> contentSources) : INutritionResultSink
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

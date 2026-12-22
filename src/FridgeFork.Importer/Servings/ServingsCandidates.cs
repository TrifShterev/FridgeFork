using System.Globalization;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Recipes;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Nutrition;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Csv;
using FridgeFork.Importer.Parsing;
using FridgeFork.Importer.Source;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Servings;

/// <summary>One recipe to verify, with everything the model may see (never the current servings).</summary>
internal sealed record ServingsCandidate(
    Guid RecipeId,
    string Key,
    string Scope,
    int Current,
    string Title,
    string? Course,
    string? Cuisine,
    IReadOnlyList<string> IngredientLines,
    IReadOnlyList<string> Steps,
    ExplicitYield? Explicit);

/// <summary>The recipes in the scope of <c>verify-servings</c> (nutrition plan section 5.6) and their evidence.</summary>
internal static class ServingsCandidates
{
    /// <summary>The ServingsScaler limit: a gotvach recipe whose source portions are outside 1 to this value is in the "default" scope.</summary>
    public const int MaxSourcePortions = ServingsScaler.MaxServings;

    public sealed record ScopeCounts(int Kaggle, int KaggleNoCsvRow, int GotvachDefault, int GotvachNoSourceRow);

    /// <summary>True when the gotvach source portions are missing or outside 1 to <see cref="MaxSourcePortions"/> (the recipe needs verification).</summary>
    public static bool IsDefaultScope(int? sourcePortions) => sourcePortions is not (>= 1 and <= MaxSourcePortions);

    private sealed record Row(Guid Id, string ExternalId, int BaseServings, string? Course, string? Cuisine);

    public static async Task<(List<ServingsCandidate> Candidates, ScopeCounts Counts)> LoadAsync(
        FridgeForkDbContext db, ImporterSettings settings, string scope, TextWriter log, CancellationToken ct)
    {
        var candidates = new List<ServingsCandidate>();
        var kaggle = 0;
        var kaggleNoRow = 0;
        var gotvach = 0;
        var gotvachNoRow = 0;

        if (scope is ServingsScope.Kaggle or ServingsScope.All)
        {
            var rows = await db.Recipes.AsNoTracking()
                .Where(r => r.ContentSource == ContentSource.Kaggle && r.ServingsSource == ServingsSource.AiEstimated
                    && r.AdminEditedAt == null && r.DeletedAt == null && r.ExternalId != null)
                .Select(r => new Row(r.Id, r.ExternalId!, r.BaseServings, r.Course == null ? null : r.Course.ToString(), r.Cuisine))
                .ToListAsync(ct);
            kaggle = rows.Count;

            var data = Path.Combine(ImporterSettings.RepositoryRoot(), "DataInit", "Recipes and pictures");
            var csv = CsvRecipeReader.Read(
                Path.Combine(data, "Food Ingredients and Recipe Dataset with Image Name Mapping.csv"),
                Path.Combine(data, "Food Images", "Food Images"),
                int.MaxValue);
            var byKey = csv.Rows.ToDictionary(r => r.Key, StringComparer.Ordinal);
            await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Kaggle CSV: {csv.Rows.Count:N0} usable rows."));

            foreach (var row in rows.OrderBy(r => r.ExternalId, StringComparer.Ordinal))
            {
                if (!byKey.TryGetValue(row.ExternalId, out var source))
                {
                    kaggleNoRow++;
                    continue;
                }

                candidates.Add(new ServingsCandidate(
                    row.Id, row.ExternalId, ServingsScope.Kaggle, row.BaseServings,
                    source.Title, row.Course?.ToLowerInvariant(), row.Cuisine,
                    source.IngredientLines, source.Steps,
                    ExplicitYieldParser.Find(source.Title, source.Steps)));
            }
        }

        if (scope is ServingsScope.GotvachDefault or ServingsScope.All)
        {
            var rows = await db.Recipes.AsNoTracking()
                .Where(r => r.ContentSource == ContentSource.Gotvach && r.AdminEditedAt == null && r.DeletedAt == null && r.ExternalId != null
                    && (r.ServingsSource == ServingsSource.Source || r.ServingsSource == ServingsSource.AiEstimated))
                .Select(r => new Row(r.Id, r.ExternalId!, r.BaseServings, r.Course == null ? null : r.Course.ToString(), r.Cuisine))
                .ToListAsync(ct);
            var source = await new SourceReader(settings.SourceConnectionString).ReadAllAsync(ct);
            var ingredientNames = source.Ingredients.ToDictionary(i => i.Id, i => i.Name ?? string.Empty);
            var linesByRecipe = source.RecipeIngredients.GroupBy(i => i.RecipeId).ToDictionary(g => g.Key, g => g.ToList());
            var recipesById = source.Recipes.ToDictionary(r => r.Id.ToString(CultureInfo.InvariantCulture), StringComparer.Ordinal);
            var splitter = new InstructionSplitter();

            foreach (var row in rows.OrderBy(r => r.ExternalId, StringComparer.Ordinal))
            {
                if (!recipesById.TryGetValue(row.ExternalId, out var recipe))
                {
                    gotvachNoRow++;
                    continue;
                }

                if (!IsDefaultScope(recipe.PortionsCount))
                {
                    continue;
                }

                gotvach++;
                var lines = (linesByRecipe.GetValueOrDefault(recipe.Id) ?? [])
                    .Select(i => CsvText.CleanLine($"{i.Quantity} {ingredientNames.GetValueOrDefault(i.IngredientId, string.Empty)}"))
                    .Where(l => l.Length > 0)
                    .Select(l => CsvText.Truncate(l, RecipeStructuringLimits.MaxIngredientLineLength))
                    .Take(RecipeStructuringLimits.MaxIngredientLines)
                    .ToList();
                var steps = splitter.Split(recipe.Instructions);
                if (lines.Count == 0 || steps.Count == 0)
                {
                    gotvachNoRow++;
                    continue;
                }

                candidates.Add(new ServingsCandidate(
                    row.Id, row.ExternalId, ServingsScope.GotvachDefault, row.BaseServings,
                    CsvText.Truncate(CsvText.CleanLine(recipe.Name ?? string.Empty), TranslationLimits.MaxTitleLength),
                    row.Course?.ToLowerInvariant(), row.Cuisine, lines, steps, null));
            }
        }

        return (candidates, new ScopeCounts(kaggle, kaggleNoRow, gotvach, gotvachNoRow));
    }

    /// <summary>
    /// The two deterministic hints (total kcal, total ingredient mass in g) for recipes whose nutrition is High or Medium, from the same calculator
    /// <c>calc-nutrition</c> uses. A Low value is partial (it would understate the energy), so it gives no hint, like Unavailable.
    /// </summary>
    public static async Task<Dictionary<Guid, (int Kcal, int Grams)>> HintsAsync(INutritionInputReader reader, IReadOnlyCollection<Guid> recipeIds, CancellationToken ct)
    {
        var hints = new Dictionary<Guid, (int, int)>();
        var yields = FridgeFork.Infrastructure.Persistence.CookingYieldTableLoader.Load();
        foreach (var page in recipeIds.Chunk(FridgeFork.Application.Nutrition.NutritionRecalculationService.BatchSize))
        {
            var batch = await reader.ReadAsync(page, ct);
            foreach (var recipe in batch.Recipes)
            {
                var result = NutritionCalculator.Calculate(recipe, batch.Products, yields);
                if (result.Status is NutritionStatus.High or NutritionStatus.Medium
                    && result.Total?.EnergyKcal is { } kcal && kcal > 0m && result.TotalGrams > 0m)
                {
                    hints[recipe.RecipeId] = ((int)Math.Round(kcal, MidpointRounding.AwayFromZero), (int)Math.Round(result.TotalGrams, MidpointRounding.AwayFromZero));
                }
            }
        }

        return hints;
    }
}

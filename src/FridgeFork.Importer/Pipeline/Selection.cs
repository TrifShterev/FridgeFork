using System.Globalization;
using System.Text;
using FridgeFork.Application.Translation;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Mapping;

namespace FridgeFork.Importer.Pipeline;

/// <summary>Maps the classifier's vocabulary codes to Domain enums by name (1:1).</summary>
internal static class ClassificationCodes
{
    public static bool IsValid(RecipeClassification c) =>
        Enum.TryParse<Course>(c.Course, ignoreCase: false, out _)
        && Enum.TryParse<Difficulty>(c.Difficulty, ignoreCase: false, out _)
        && ClassificationVocabulary.Cuisine.All.Contains(c.Cuisine, StringComparer.Ordinal);

    public static bool IsValid(ProductClassification c) =>
        Enum.TryParse<ProductCategory>(c.Category, ignoreCase: false, out var category) && category != ProductCategory.Unclassified;

    public static Course? Course(string code) => Enum.TryParse<Course>(code, false, out var v) ? v : null;

    public static Difficulty? Difficulty(string code) => Enum.TryParse<Difficulty>(code, false, out var v) ? v : null;

    public static ProductCategory? Category(string code) => Enum.TryParse<ProductCategory>(code, false, out var v) ? v : null;

    /// <summary>The value stored in <c>Recipe.Cuisine</c>.</summary>
    public static string StoredCuisine(string code) => ClassificationVocabulary.Cuisine.ToStoredCode(code);
}

internal sealed record SelectionResult(SelectionFile File, string Report);

/// <summary>
/// Picks the launch set: balanced across course x cuisine (square-root weights so small cuisines still get a fair
/// share, with a small floor per cell) and weighted toward common products (a recipe scores higher the more of its
/// ingredients are products used by many pool recipes). Deterministic: ties break on a hash of the recipe id.
/// </summary>
internal static class SelectionBuilder
{
    // Menu courses first; Side is never a menu course, so it only gets a small slice.
    private static readonly (string Course, double Weight)[] CourseWeights =
    [
        (ClassificationVocabulary.Course.Main, 0.40),
        (ClassificationVocabulary.Course.Starter, 0.30),
        (ClassificationVocabulary.Course.Dessert, 0.25),
        (ClassificationVocabulary.Course.Side, 0.05),
    ];

    private const int CellFloor = 5;

    public static SelectionResult Build(
        MappedCatalogue catalogue,
        IReadOnlyDictionary<string, ClassifiedRecipe> classified,
        IReadOnlyCollection<string> poolKeys,
        int count,
        IReadOnlyCollection<string> keep,
        ISet<string> dead,
        bool topUp)
    {
        var poolSet = poolKeys.ToHashSet(StringComparer.Ordinal);
        var recipes = catalogue.Recipes
            .Where(r => poolSet.Contains(r.ExternalId) && classified.ContainsKey(r.ExternalId) && !dead.Contains(r.ExternalId))
            .ToList();

        // How common is each product across the candidate pool (in recipes).
        var usage = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var recipe in recipes)
        {
            foreach (var product in Pool.DistinctProductKeys(recipe))
            {
                usage[product] = usage.GetValueOrDefault(product) + 1;
            }
        }

        var maxLog = usage.Count == 0 ? 1.0 : Math.Log(1 + usage.Values.Max());
        double Score(MappedRecipe r)
        {
            var products = Pool.DistinctProductKeys(r);
            var common = products.Count == 0 ? 0 : products.Average(p => Math.Log(1 + usage[p]) / maxLog);
            return common - 0.015 * Math.Max(0, products.Count - 12);
        }

        var cells = recipes
            .GroupBy(r => (Course: classified[r.ExternalId].Course, Cuisine: classified[r.ExternalId].Cuisine))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(Score).ThenBy(r => Pool.StableOrder(r.ExternalId)).ToList());

        // Course level, then cuisine level inside each course.
        var courseCaps = CourseWeights.Select(c => cells.Where(k => k.Key.Course == c.Course).Sum(k => k.Value.Count)).ToArray();
        var courseAlloc = Allocate(count, courseCaps, CourseWeights.Select(c => c.Weight).ToArray(), floor: 0);

        var target = new Dictionary<(string Course, string Cuisine), int>();
        for (var i = 0; i < CourseWeights.Length; i++)
        {
            var course = CourseWeights[i].Course;
            var courseCells = cells.Where(k => k.Key.Course == course).OrderBy(k => k.Key.Cuisine, StringComparer.Ordinal).ToList();
            var floor = Math.Min(CellFloor, courseCells.Count == 0 ? 0 : courseAlloc[i] / courseCells.Count / 2);
            var alloc = Allocate(
                courseAlloc[i],
                courseCells.Select(k => k.Value.Count).ToArray(),
                courseCells.Select(k => Math.Sqrt(k.Value.Count)).ToArray(),
                floor);
            for (var j = 0; j < courseCells.Count; j++)
            {
                target[courseCells[j].Key] = alloc[j];
            }
        }

        var chosen = new List<MappedRecipe>();
        var chosenKeys = new HashSet<string>(StringComparer.Ordinal);
        var byKey = recipes.ToDictionary(r => r.ExternalId, StringComparer.Ordinal);
        if (topUp)
        {
            foreach (var key in keep.Where(byKey.ContainsKey))
            {
                chosen.Add(byKey[key]);
                chosenKeys.Add(key);
            }
        }

        foreach (var (cell, recipesInCell) in cells.OrderBy(k => k.Key.Course, StringComparer.Ordinal).ThenBy(k => k.Key.Cuisine, StringComparer.Ordinal))
        {
            var have = chosen.Count(r => classified[r.ExternalId].Course == cell.Course && classified[r.ExternalId].Cuisine == cell.Cuisine);
            foreach (var recipe in recipesInCell.Where(r => !chosenKeys.Contains(r.ExternalId)).Take(Math.Max(0, target.GetValueOrDefault(cell) - have)))
            {
                chosen.Add(recipe);
                chosenKeys.Add(recipe.ExternalId);
            }
        }

        // Top up the shortfall (a cell had fewer candidates than its share) with the best remaining overall.
        if (chosen.Count < count)
        {
            foreach (var recipe in recipes.Where(r => !chosenKeys.Contains(r.ExternalId)).OrderByDescending(Score).ThenBy(r => Pool.StableOrder(r.ExternalId)).Take(count - chosen.Count))
            {
                chosen.Add(recipe);
                chosenKeys.Add(recipe.ExternalId);
            }
        }

        var ordered = chosen.OrderBy(r => r.SourceId).ToList();
        var file = new SelectionFile(count, ordered.Select(r => r.ExternalId).ToList());
        return new SelectionResult(file, Report(ordered, classified, catalogue, recipes.Count, count, usage));
    }

    /// <summary>
    /// Splits <paramref name="total"/> over buckets: first a floor per bucket, then proportional to the weights, never
    /// above a bucket's capacity. Deterministic; leftovers go one by one to the heaviest open buckets.
    /// </summary>
    internal static int[] Allocate(int total, int[] capacity, double[] weight, int floor)
    {
        var alloc = new int[capacity.Length];
        var remaining = total;
        for (var i = 0; i < alloc.Length && floor > 0; i++)
        {
            alloc[i] = Math.Min(capacity[i], floor);
            remaining -= alloc[i];
        }

        while (remaining > 0)
        {
            var open = Enumerable.Range(0, alloc.Length).Where(i => alloc[i] < capacity[i] && weight[i] > 0).ToList();
            if (open.Count == 0)
            {
                break;
            }

            var sum = open.Sum(i => weight[i]);
            var snapshot = remaining;
            var given = 0;
            foreach (var i in open)
            {
                var share = (int)Math.Floor(snapshot * weight[i] / sum);
                var give = Math.Min(Math.Min(share, capacity[i] - alloc[i]), remaining);
                alloc[i] += give;
                remaining -= give;
                given += give;
            }

            if (given == 0)
            {
                foreach (var i in open.OrderByDescending(i => weight[i]).ThenBy(i => i))
                {
                    if (remaining == 0)
                    {
                        break;
                    }

                    alloc[i]++;
                    remaining--;
                }
            }
        }

        return alloc;
    }

    private static string Report(
        List<MappedRecipe> chosen,
        IReadOnlyDictionary<string, ClassifiedRecipe> classified,
        MappedCatalogue catalogue,
        int candidates,
        int requested,
        Dictionary<string, int> poolUsage)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        var cuisines = chosen.Select(r => classified[r.ExternalId].Cuisine).Distinct().Order(StringComparer.Ordinal).ToList();
        var courses = CourseWeights.Select(c => c.Course).ToList();

        sb.AppendLine("# Launch selection");
        sb.AppendLine();
        sb.AppendLine(string.Create(inv, $"Generated by `dotnet run --project src/FridgeFork.Importer -- select`. Counts only; no recipe text. Requested {requested:N0}, selected **{chosen.Count:N0}** of {candidates:N0} classified candidates."));
        sb.AppendLine();
        sb.AppendLine("## Recipes per course x cuisine");
        sb.AppendLine();
        sb.AppendLine("| Cuisine | " + string.Join(" | ", courses) + " | Total |");
        sb.AppendLine("|---|" + string.Concat(courses.Select(_ => "---:|")) + "---:|");
        foreach (var cuisine in cuisines)
        {
            var counts = courses.Select(course => chosen.Count(r => classified[r.ExternalId].Course == course && classified[r.ExternalId].Cuisine == cuisine)).ToList();
            sb.AppendLine(string.Create(inv, $"| {cuisine} | {string.Join(" | ", counts)} | {counts.Sum()} |"));
        }

        var totals = courses.Select(course => chosen.Count(r => classified[r.ExternalId].Course == course)).ToList();
        sb.AppendLine(string.Create(inv, $"| **Total** | {string.Join(" | ", totals)} | **{totals.Sum()}** |"));

        var selectedUsage = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var recipe in chosen)
        {
            foreach (var product in Pool.DistinctProductKeys(recipe))
            {
                selectedUsage[product] = selectedUsage.GetValueOrDefault(product) + 1;
            }
        }

        var lines = chosen.Sum(r => r.Ingredients.Count);
        var poolTop = poolUsage.OrderByDescending(p => p.Value).Take(200).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        var topLines = chosen.Sum(r => r.Ingredients.Count(i => poolTop.Contains(i.ProductKey)));
        sb.AppendLine();
        sb.AppendLine("## Product coverage");
        sb.AppendLine();
        sb.AppendLine(string.Create(inv, $"- Distinct products used by the selection: **{selectedUsage.Count:N0}** (of {catalogue.Products.Count:N0} in the whole source)."));
        sb.AppendLine(string.Create(inv, $"- Products used by 5+ selected recipes: {selectedUsage.Values.Count(v => v >= 5):N0}; by 20+: {selectedUsage.Values.Count(v => v >= 20):N0}; by one recipe only: {selectedUsage.Values.Count(v => v == 1):N0}."));
        sb.AppendLine(string.Create(inv, $"- Ingredient lines on the pool's 200 most common products: {topLines:N0} of {lines:N0} ({(lines == 0 ? 0 : 100.0 * topLines / lines):F1}%)."));
        sb.AppendLine(string.Create(inv, $"- Average ingredients per selected recipe: {(chosen.Count == 0 ? 0 : (double)lines / chosen.Count):F1}."));
        return sb.ToString();
    }
}

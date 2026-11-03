using System.Globalization;
using FridgeFork.Application.Translation;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Pipeline;

/// <summary>Counts of one diet classification run, for the summary.</summary>
internal sealed record DietRunSummary(
    int ProductsToDo,
    int RecipesToDo,
    int ProductsApplied,
    int ProductsKeptConfirmed,
    int RecipesApplied,
    int RecipesKeptConfirmed,
    int ProductsFailed,
    int RecipesFailed,
    bool Stopped,
    Dictionary<ProductDietTraits, int> TraitCounts,
    int MediterraneanTrue,
    int MediterraneanFalse);

/// <summary>
/// The diet classification stage: reads the FridgeFork database (products used by recipes, recipes), asks the
/// classifier, stages every batch to JSON lines so an interrupted run resumes without paying twice, then writes
/// the results with <see cref="Product.SuggestDietTraits"/> / <see cref="Recipe.SuggestMediterranean"/> (never over Confirmed).
/// A run with nothing to do calls nothing and writes nothing.
/// </summary>
internal sealed class DietStages(Staging staging, ICatalogueClassifier classifier, TextWriter log)
{
    private const int SaveChunk = 200;

    public async Task<DietRunSummary> RunAsync(FridgeForkDbContext db, bool all, int? limit, bool resetFailures, CancellationToken ct, bool doProducts = true, bool doRecipes = true)
    {
        var failures = staging.Failures();
        if (resetFailures)
        {
            await log.WriteLineAsync($"Reset {failures.ResetRetryable(StageNames.ClassifyProductDiets) + failures.ResetRetryable(StageNames.ClassifyRecipeDiets)} retryable failures.");
        }

        // ---- products used by recipes
        var usedProductIds = db.RecipeIngredients.AsNoTracking().Select(i => i.ProductId).Distinct();
        var productQuery = db.Products.AsNoTracking().Where(p => usedProductIds.Contains(p.Id));
        if (!doProducts)
        {
            productQuery = productQuery.Where(p => false);
        }

        if (!all)
        {
            productQuery = productQuery.Where(p => p.DietStatus == ClassificationStatus.Unclassified);
        }
        else
        {
            productQuery = productQuery.Where(p => p.DietStatus != ClassificationStatus.Confirmed);
        }

        var products = await productQuery
            .Select(p => new
            {
                p.Id,
                Name = p.Translations.Where(t => t.Lang == Language.Bg).Select(t => t.Name).FirstOrDefault(),
            })
            .OrderBy(p => p.Id)
            .ToListAsync(ct);
        var productInputs = products
            .Where(p => !string.IsNullOrWhiteSpace(p.Name))
            .Select(p => new ProductClassificationInput(Key('p', p.Id), Clip(p.Name!, TranslationLimits.MaxProductNameLength)))
            .Take(limit ?? int.MaxValue)
            .ToList();

        // ---- recipes
        var recipeQuery = db.Recipes.AsNoTracking().Where(r => r.DeletedAt == null);
        recipeQuery = all
            ? recipeQuery.Where(r => r.DietStatus != ClassificationStatus.Confirmed)
            : recipeQuery.Where(r => r.DietStatus == ClassificationStatus.Unclassified);
        if (!doRecipes)
        {
            recipeQuery = recipeQuery.Where(r => false);
        }
        var recipeHeads = await recipeQuery
            .Select(r => new
            {
                r.Id,
                r.Cuisine,
                Title = r.Translations.Where(t => t.Lang == Language.Bg).Select(t => t.Title).FirstOrDefault(),
            })
            .OrderBy(r => r.Id)
            .Take(limit ?? int.MaxValue)
            .ToListAsync(ct);
        var recipeIds = recipeHeads.Select(r => r.Id).ToList();

        var recipeInputs = new List<RecipeDietInput>();
        var ingredientNames = await LoadIngredientNamesAsync(db, recipeIds, ct);
        foreach (var head in recipeHeads.Where(r => !string.IsNullOrWhiteSpace(r.Title)))
        {
            var names = ingredientNames.GetValueOrDefault(head.Id) ?? [];
            recipeInputs.Add(new RecipeDietInput(Key('r', head.Id), Clip(head.Title!, TranslationLimits.MaxTitleLength), names, head.Cuisine));
        }

        await log.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
            $"Diet classification{(all ? " (--all: re-running Suggested rows too)" : string.Empty)}: {productInputs.Count:N0} products and {recipeInputs.Count:N0} recipes to do."));

        // ---- products: classify, stage
        var productStore = staging.ProductDiets;
        var productStaged = productStore.LoadAll();
        var productTodo = productInputs.Where(p => !productStaged.ContainsKey(p.Key)).ToList();
        var productResult = await AiStageRunner.RunAsync(
            StageNames.ClassifyProductDiets,
            language: null,
            productTodo,
            p => p.Key,
            batch => AiBatchPlanner.PlanProductClassification(batch),
            async (batch, token) =>
            {
                var result = await classifier.ClassifyProductDietsAsync(batch, token);
                productStore.Append(result.Items.Select(c => new ClassifiedProductDiet(c.Key, [.. c.Traits])));
                return new BatchOutcome(result.Items.Select(c => c.Key).ToHashSet(StringComparer.Ordinal), result.Failures, result.Usage);
            },
            failures,
            log,
            ct);

        // ---- recipes: classify, stage
        var recipeStore = staging.RecipeDiets;
        var recipeStaged = recipeStore.LoadAll();
        var recipeTodo = recipeInputs.Where(r => !recipeStaged.ContainsKey(r.Key)).ToList();
        var recipeResult = productResult.Stopped
            ? new StageResult(0, 0, 0, true, productResult.StopReason, AiUsage.Zero)
            : await AiStageRunner.RunAsync(
                StageNames.ClassifyRecipeDiets,
                language: null,
                recipeTodo,
                r => r.Key,
                batch => AiBatchPlanner.PlanRecipeDiets(batch),
                async (batch, token) =>
                {
                    var result = await classifier.ClassifyRecipeDietsAsync(batch, token);
                    recipeStore.Append(result.Items.Select(c => new ClassifiedRecipeDiet(c.Key, c.IsMediterranean)));
                    return new BatchOutcome(result.Items.Select(c => c.Key).ToHashSet(StringComparer.Ordinal), result.Failures, result.Usage);
                },
                failures,
                log,
                ct);

        // ---- apply the staged results to the database
        var traitCounts = new Dictionary<ProductDietTraits, int>();
        int productsApplied = 0, productsKept = 0, recipesApplied = 0, recipesKept = 0, medTrue = 0, medFalse = 0;

        var wantedProducts = productInputs.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        var stagedProducts = productStore.LoadAll().Values.Where(s => wantedProducts.Contains(s.Key)).ToList();
        foreach (var chunk in stagedProducts.Chunk(SaveChunk))
        {
            var ids = chunk.ToDictionary(s => IdOf(s.Key));
            var rows = await db.Products.Where(p => ids.Keys.Contains(p.Id)).ToListAsync(ct);
            foreach (var row in rows)
            {
                var traits = ParseTraits(ids[row.Id].Traits);
                if (row.SuggestDietTraits(traits))
                {
                    productsApplied++;
                    foreach (var flag in Enum.GetValues<ProductDietTraits>().Where(f => f != ProductDietTraits.None && traits.HasFlag(f)))
                    {
                        traitCounts[flag] = traitCounts.GetValueOrDefault(flag) + 1;
                    }

                    if (traits == ProductDietTraits.None)
                    {
                        traitCounts[ProductDietTraits.None] = traitCounts.GetValueOrDefault(ProductDietTraits.None) + 1;
                    }
                }
                else
                {
                    productsKept++;
                }
            }

            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        var wantedRecipes = recipeInputs.Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
        var stagedRecipes = recipeStore.LoadAll().Values.Where(s => wantedRecipes.Contains(s.Key)).ToList();
        foreach (var chunk in stagedRecipes.Chunk(SaveChunk))
        {
            var ids = chunk.ToDictionary(s => IdOf(s.Key));
            var rows = await db.Recipes.Where(r => ids.Keys.Contains(r.Id)).ToListAsync(ct);
            foreach (var row in rows)
            {
                var value = ids[row.Id].IsMediterranean;
                if (row.SuggestMediterranean(value))
                {
                    recipesApplied++;
                    if (value)
                    {
                        medTrue++;
                    }
                    else
                    {
                        medFalse++;
                    }
                }
                else
                {
                    recipesKept++;
                }
            }

            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        // A finished run (nothing stopped it) has everything in the database: the staged copies are no longer needed.
        var stopped = productResult.Stopped || recipeResult.Stopped;
        if (!stopped)
        {
            DeleteIfExists(productStore.FilePath);
            DeleteIfExists(recipeStore.FilePath);
        }

        var productsFailed = productInputs.Count(p => failures.IsExhausted(StageNames.ClassifyProductDiets, p.Key));
        var recipesFailed = recipeInputs.Count(r => failures.IsExhausted(StageNames.ClassifyRecipeDiets, r.Key));
        return new DietRunSummary(
            productInputs.Count, recipeInputs.Count, productsApplied, productsKept, recipesApplied, recipesKept,
            productsFailed, recipesFailed, stopped, traitCounts, medTrue, medFalse);
    }

    public static void Print(DietRunSummary s, TextWriter log)
    {
        var inv = CultureInfo.InvariantCulture;
        log.WriteLine(string.Create(inv, $"Products: {s.ProductsToDo:N0} to do, {s.ProductsApplied:N0} written, {s.ProductsKeptConfirmed:N0} kept (Confirmed), {s.ProductsFailed:N0} failed (left for a later run)."));
        log.WriteLine(string.Create(inv, $"Recipes:  {s.RecipesToDo:N0} to do, {s.RecipesApplied:N0} written, {s.RecipesKeptConfirmed:N0} kept (Confirmed), {s.RecipesFailed:N0} failed (left for a later run)."));
        if (s.TraitCounts.Count > 0)
        {
            log.WriteLine("Traits written this run: " + string.Join(", ", s.TraitCounts.OrderBy(p => p.Key).Select(p => string.Create(inv, $"{p.Key} {p.Value:N0}"))));
        }

        if (s.RecipesApplied > 0)
        {
            log.WriteLine(string.Create(inv, $"Mediterranean written this run: true {s.MediterraneanTrue:N0}, false {s.MediterraneanFalse:N0}."));
        }

        if (s.Stopped)
        {
            log.WriteLine("STOPPED early: staged results are kept; run classify-diets again to resume.");
        }
        else if (s.ProductsToDo == 0 && s.RecipesToDo == 0)
        {
            log.WriteLine("Nothing to classify.");
        }
    }

    /// <summary>How many used products and not-deleted recipes still lack a diet classification (for the load hint).</summary>
    public static async Task<(int Products, int Recipes)> CountUnclassifiedAsync(FridgeForkDbContext db, CancellationToken ct)
    {
        var used = db.RecipeIngredients.AsNoTracking().Select(i => i.ProductId).Distinct();
        var products = await db.Products.AsNoTracking().CountAsync(p => p.DietStatus == ClassificationStatus.Unclassified && used.Contains(p.Id), ct);
        var recipes = await db.Recipes.AsNoTracking().CountAsync(r => r.DeletedAt == null && r.DietStatus == ClassificationStatus.Unclassified, ct);
        return (products, recipes);
    }

    private static async Task<Dictionary<Guid, List<string>>> LoadIngredientNamesAsync(FridgeForkDbContext db, List<Guid> recipeIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, List<string>>();
        foreach (var chunk in recipeIds.Chunk(500))
        {
            var ids = chunk.ToList();
            var lines = await (
                    from i in db.RecipeIngredients.AsNoTracking()
                    where ids.Contains(i.RecipeId)
                    orderby i.RecipeId, i.Position
                    select new
                    {
                        i.RecipeId,
                        Name = db.ProductTranslations
                            .Where(t => t.ProductId == i.ProductId && t.Lang == Language.Bg)
                            .Select(t => t.Name)
                            .FirstOrDefault(),
                    })
                .ToListAsync(ct);
            foreach (var line in lines.Where(l => !string.IsNullOrWhiteSpace(l.Name)))
            {
                if (!result.TryGetValue(line.RecipeId, out var list))
                {
                    result[line.RecipeId] = list = [];
                }

                var name = Clip(line.Name!, TranslationLimits.MaxIngredientNameLength);
                if (list.Count < TranslationLimits.MaxIngredients && !list.Contains(name, StringComparer.Ordinal))
                {
                    list.Add(name);
                }
            }
        }

        return result;
    }

    private static ProductDietTraits ParseTraits(IEnumerable<string> names)
    {
        var traits = ProductDietTraits.None;
        foreach (var name in names)
        {
            if (Enum.TryParse<ProductDietTraits>(name, ignoreCase: false, out var flag) && Enum.IsDefined(flag))
            {
                traits |= flag;
            }
        }

        return traits;
    }

    private static string Key(char prefix, Guid id) => prefix + id.ToString("N");

    private static Guid IdOf(string key) => Guid.ParseExact(key[1..], "N");

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}

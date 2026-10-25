using FridgeFork.Domain.Catalogue;
using FridgeFork.Importer.Loading;
using FridgeFork.Importer.Mapping;

namespace FridgeFork.Importer.Pipeline;

internal sealed record LoadPlan(
    List<LoadableProduct> Products,
    List<LoadableRecipe> Recipes,
    SortedDictionary<string, int> NotLoaded,
    int ProductsWithoutTranslation,
    int ProductsWithoutClassification);

/// <summary>
/// Joins the mapped facts with the staged AI results and keeps only the selected recipes that are complete:
/// rewritten (current source hash), classified, and drafted in both EN and FI with the right shape.
/// Everything else is counted by reason and left out.
/// </summary>
internal static class LoadPlanner
{
    private const int MaxTitle = 200;
    private const int MaxDescription = 1000;

    public static LoadPlan Build(MappedCatalogue catalogue, Staging staging, SelectionFile selection, int? limit)
    {
        var rewrites = staging.Rewrites.LoadAll();
        var classified = staging.ClassifiedRecipes.LoadAll();
        var translations = staging.RecipeTranslations.LoadAll();
        var classifiedProducts = staging.ClassifiedProducts.LoadAll();
        var productTranslations = staging.ProductTranslations.LoadAll();
        var notLoaded = new SortedDictionary<string, int>(StringComparer.Ordinal);

        void Skip(string reason) => notLoaded[reason] = notLoaded.GetValueOrDefault(reason) + 1;

        var recipes = new List<LoadableRecipe>();
        foreach (var mapped in AiStages.SelectedRecipes(catalogue, selection))
        {
            if (limit is { } max && recipes.Count >= max)
            {
                break;
            }

            if (!rewrites.TryGetValue(mapped.ExternalId, out var rewrite))
            {
                Skip("not rewritten");
                continue;
            }

            if (rewrite.SourceHash != mapped.SourceHash || rewrite.Steps.Count != mapped.StepsBg.Count)
            {
                Skip("rewrite is stale (source changed)");
                continue;
            }

            if (!classified.TryGetValue(mapped.ExternalId, out var classification)
                || ClassificationCodes.Course(classification.Course) is not { } course
                || ClassificationCodes.Difficulty(classification.Difficulty) is not { } difficulty)
            {
                Skip("not classified");
                continue;
            }

            if (!translations.TryGetValue(mapped.ExternalId + "|en", out var en))
            {
                Skip("no EN draft");
                continue;
            }

            if (!translations.TryGetValue(mapped.ExternalId + "|fi", out var fi))
            {
                Skip("no FI draft");
                continue;
            }

            var notes = AiStages.NotesOf(mapped);
            var bgNotes = mapped.Ingredients.Where(i => !string.IsNullOrWhiteSpace(i.NoteBg)).Select(i => i.NoteBg!.Trim()).ToList();
            if (en.Steps.Count != rewrite.Steps.Count || fi.Steps.Count != rewrite.Steps.Count
                || en.Notes.Count != notes.Count || fi.Notes.Count != notes.Count)
            {
                Skip("translation shape mismatch");
                continue;
            }

            if (new[] { rewrite.Title, en.Title, fi.Title }.Any(t => t.Length > MaxTitle)
                || new[] { rewrite.Description, en.Description, fi.Description }.Any(d => d is { Length: > MaxDescription }))
            {
                Skip("title or description too long for the schema");
                continue;
            }

            recipes.Add(new LoadableRecipe(
                mapped,
                new RecipeContent(rewrite.Title, rewrite.Description, rewrite.Steps, bgNotes),
                new RecipeContent(en.Title, en.Description, en.Steps, en.Notes),
                new RecipeContent(fi.Title, fi.Description, fi.Steps, fi.Notes),
                course,
                ClassificationCodes.StoredCuisine(classification.Cuisine),
                difficulty));
        }

        var synonyms = catalogue.Products.ToDictionary(p => p.Key, p => p.SynonymsBg, StringComparer.Ordinal);
        var products = new List<LoadableProduct>();
        int withoutTranslation = 0, withoutClassification = 0;
        foreach (var key in recipes.SelectMany(r => Pool.DistinctProductKeys(r.Mapped)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var id = ProductKeys.For(key);
            classifiedProducts.TryGetValue(id, out var classification);
            productTranslations.TryGetValue(id + "|en", out var en);
            productTranslations.TryGetValue(id + "|fi", out var fi);
            if (en is null || fi is null)
            {
                withoutTranslation++;
            }

            var category = classification is null ? null : ClassificationCodes.Category(classification.Category);
            if (category is null)
            {
                withoutClassification++;
            }

            products.Add(new LoadableProduct(
                key,
                synonyms.GetValueOrDefault(key) ?? [],
                category ?? ProductCategory.Unclassified,
                classification?.IsPantryStaple ?? false,
                en is null ? null : new ProductNames(en.Name, en.Synonyms),
                fi is null ? null : new ProductNames(fi.Name, fi.Synonyms)));
        }

        return new LoadPlan(products, recipes, notLoaded, withoutTranslation, withoutClassification);
    }
}

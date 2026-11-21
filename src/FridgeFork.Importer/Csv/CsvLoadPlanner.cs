using System.Globalization;
using System.Text.Json;
using FridgeFork.Application.Translation;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Loading;
using FridgeFork.Importer.Mapping;
using FridgeFork.Importer.Parsing;
using FridgeFork.Importer.Pipeline;

namespace FridgeFork.Importer.Csv;

/// <summary>Everything one load needs, plus why the other rows are not loadable yet.</summary>
internal sealed record CsvLoadPlan(
    List<LoadableProduct> NewProducts,
    Dictionary<string, Guid> KnownProductIds,
    List<LoadableRecipe> Recipes,
    SortedDictionary<string, int> NotLoaded,
    int ProductsMatched,
    int ProductsNew);

/// <summary>The text that goes to translation for one structured recipe, and the same text the Source (EN) translation stores.</summary>
internal static class CsvRecipeText
{
    public const string SourceCategory = "Kaggle";

    public static string NormalisedProduct(StructuredRowRecord row) =>
        CsvText.Truncate(ProductMatcher.Normalise(row.Product), RecipeStructuringLimits.MaxProductLength);

    /// <summary>The rows that become ingredient lines: not a section header, with a product name.</summary>
    public static List<StructuredRowRecord> KeptRows(StructuredRecipeRecord structured) =>
        structured.Rows.Where(r => !r.Skip && NormalisedProduct(r).Length > 0).ToList();

    public static string? Note(StructuredRowRecord row)
    {
        var note = CsvText.Truncate(CsvText.CleanLine(row.Note), TranslationLimits.MaxIngredientNameLength);
        return note.Length == 0 ? null : note;
    }

    /// <summary>Title, steps and the ingredient notes in ingredient order (one per ingredient that has a note).</summary>
    public static RecipeText Build(CsvRecipeRow row, StructuredRecipeRecord structured) =>
        new(row.Title, null, KeptRows(structured).Select(Note).OfType<string>().ToList(), row.Steps);

    public static string Hash(RecipeText text) => CsvText.Hash([text.Title], text.IngredientNames, text.Steps);
}

/// <summary>
/// Joins the CSV rows with the staged AI results (structure, product classification and translation, recipe translation)
/// and the database match of the products. A recipe is loadable only when its structure, its BG and FI drafts and the
/// BG/FI drafts and classification of every NEW product it uses are all present (a product created without them would
/// never be completed, because the next run matches it as an existing product).
/// </summary>
internal static class CsvLoadPlanner
{
    public static CsvLoadPlan Build(
        IReadOnlyList<CsvRecipeRow> rows,
        IReadOnlyDictionary<string, StructuredRecipeRecord> structured,
        IReadOnlyDictionary<string, TranslatedRecipeRecord> recipeTranslations,
        IReadOnlyDictionary<string, ClassifiedProduct> classifiedProducts,
        IReadOnlyDictionary<string, TranslatedProductRecord> productTranslations,
        ProductMatcher matcher)
    {
        var notLoaded = new SortedDictionary<string, int>(StringComparer.Ordinal);
        void Skip(string reason) => notLoaded[reason] = notLoaded.GetValueOrDefault(reason) + 1;

        var known = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var newProducts = new Dictionary<string, LoadableProduct>(StringComparer.Ordinal);
        var incompleteProducts = new HashSet<string>(StringComparer.Ordinal);
        var matchedNames = new HashSet<string>(StringComparer.Ordinal);
        var recipes = new List<LoadableRecipe>();

        foreach (var row in rows)
        {
            if (!structured.TryGetValue(row.Key, out var s) || s.InputHash != row.InputHash)
            {
                Skip("not structured");
                continue;
            }

            if (!Enum.TryParse<Course>(s.Course, false, out var course) || !Enum.TryParse<Difficulty>(s.Difficulty, false, out var difficulty))
            {
                Skip("invalid classification");
                continue;
            }

            var kept = CsvRecipeText.KeptRows(s);
            if (kept.Count == 0)
            {
                Skip("no ingredients");
                continue;
            }

            var text = CsvRecipeText.Build(row, s);
            var hash = CsvRecipeText.Hash(text);
            if (!TryDraft(recipeTranslations, row.Key, "bg", hash, text, out var bg))
            {
                Skip("no BG draft");
                continue;
            }

            if (!TryDraft(recipeTranslations, row.Key, "fi", hash, text, out var fi))
            {
                Skip("no FI draft");
                continue;
            }

            // Resolve every product of the recipe; new ones need their drafts and classification.
            var ingredients = new List<MappedIngredient>();
            var resolved = new List<(string Name, string Key, LoadableProduct? New, Guid? Existing)>();
            var complete = true;
            foreach (var line in kept)
            {
                var name = CsvRecipeText.NormalisedProduct(line);
                if (matcher.Match(name) is { } existingId)
                {
                    resolved.Add((name, "id:" + existingId.ToString("N"), null, existingId));
                    continue;
                }

                if (!newProducts.TryGetValue(name, out var loadable))
                {
                    loadable = NewProduct(name, classifiedProducts, productTranslations);
                    if (loadable is null)
                    {
                        incompleteProducts.Add(name);
                        complete = false;
                        break;
                    }

                    // Registered below, once the whole recipe is known to be loadable.
                }

                resolved.Add((name, loadable.Key, loadable, null));
            }

            if (!complete)
            {
                Skip("new product not classified or translated yet");
                continue;
            }

            foreach (var (name, key, created, existingId) in resolved)
            {
                if (created is not null)
                {
                    newProducts.TryAdd(name, created);
                }
                else
                {
                    known[key] = existingId!.Value;
                    matchedNames.Add(name);
                }
            }

            for (var i = 0; i < kept.Count; i++)
            {
                ingredients.Add(new MappedIngredient(i + 1, resolved[i].Key, ToQuantity(kept[i]), kept[i].Optional, CsvRecipeText.Note(kept[i]), QuantityParseKind.Measured));
            }

            var mapped = new MappedRecipe
            {
                ExternalId = row.Key,
                SourceId = row.Index,
                ContentSource = ContentSource.Kaggle,
                TitleBg = row.Title,
                Slug = Slug.FromTitle(row.Title),
                Minutes = Math.Clamp(s.TotalMinutes, 1, RecipeStructuringLimits.MaxTotalMinutes),
                BaseServings = Math.Clamp(s.BaseServings, 1, RecipeStructuringLimits.MaxServings),
                SourcePortions = s.BaseServings,
                Course = course,
                CategoryKind = CategoryKind.Dish,
                SourceCategory = CsvRecipeText.SourceCategory,
                SourceUrl = null,
                StepsBg = row.Steps,
                Ingredients = ingredients,
                InstructionLength = row.Steps.Sum(x => x.Length),
                UnmappedIngredientLines = 0,
                SourceHash = CsvText.Hash([JsonSerializer.Serialize(s, StagingJson.Options)]),
            };

            recipes.Add(new LoadableRecipe(
                mapped,
                Bg: ToContent(bg),
                En: new RecipeContent(text.Title, null, text.Steps, text.IngredientNames),
                Fi: ToContent(fi),
                course,
                ClassificationCodes.StoredCuisine(s.Cuisine),
                difficulty));
        }

        return new CsvLoadPlan(newProducts.Values.OrderBy(p => p.Key, StringComparer.Ordinal).ToList(), known, recipes, notLoaded, matchedNames.Count, newProducts.Count);
    }

    /// <summary>The distinct normalised product names of the structured recipes, in a stable order.</summary>
    public static List<string> DistinctProductNames(IEnumerable<StructuredRecipeRecord> structured) =>
        structured.SelectMany(CsvRecipeText.KeptRows).Select(CsvRecipeText.NormalisedProduct).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    private static bool TryDraft(
        IReadOnlyDictionary<string, TranslatedRecipeRecord> translations,
        string key,
        string iso,
        string hash,
        RecipeText source,
        out TranslatedRecipeRecord draft)
    {
        if (translations.TryGetValue(key + "|" + iso, out var found)
            && found.SourceHash == hash
            && found.Steps.Count == source.Steps.Count
            && found.Notes.Count == source.IngredientNames.Count
            && found.Title.Length is > 0 and <= TranslationLimits.MaxTitleLength
            && (found.Description is null || found.Description.Length <= 1000))
        {
            draft = found;
            return true;
        }

        draft = null!;
        return false;
    }

    private static RecipeContent ToContent(TranslatedRecipeRecord record) => new(record.Title, record.Description, record.Steps, record.Notes);

    private static LoadableProduct? NewProduct(
        string name,
        IReadOnlyDictionary<string, ClassifiedProduct> classified,
        IReadOnlyDictionary<string, TranslatedProductRecord> translations)
    {
        var id = ProductKeys.For(name);
        if (!classified.TryGetValue(id, out var classification)
            || ClassificationCodes.Category(classification.Category) is not { } category
            || !translations.TryGetValue(id + "|bg", out var bg)
            || !translations.TryGetValue(id + "|fi", out var fi))
        {
            return null;
        }

        return new LoadableProduct(
            "en:" + name,
            SynonymsBg: [],
            category,
            classification.IsPantryStaple,
            En: null,
            Fi: new ProductNames(fi.Name, fi.Synonyms),
            SourceLanguage: Language.En,
            SourceName: name,
            Bg: new ProductNames(bg.Name, bg.Synonyms));
    }

    /// <summary>The domain quantity of a structured row; an invalid combination becomes Unspecified.</summary>
    public static Quantity ToQuantity(StructuredRowRecord row)
    {
        if (!StructuringVocabulary.TryParseUnit(row.Unit, out var unit))
        {
            return Quantity.Unspecified;
        }

        if (unit == Unit.ToTaste)
        {
            return Quantity.ToTaste;
        }

        if (unit == Unit.Unspecified)
        {
            return Quantity.Unspecified;
        }

        if (row.Amount is not { } amount)
        {
            return new Quantity(null, null, unit);
        }

        amount = Math.Round(amount, 3, MidpointRounding.AwayFromZero);
        if (amount <= 0 || amount > 9_999_999m)
        {
            return Quantity.Unspecified;
        }

        decimal? max = row.AmountMax is { } m ? Math.Round(m, 3, MidpointRounding.AwayFromZero) : null;
        if (max is { } upper && (upper <= amount || upper > 9_999_999m))
        {
            max = null;
        }

        return new Quantity(amount, max, unit);
    }
}

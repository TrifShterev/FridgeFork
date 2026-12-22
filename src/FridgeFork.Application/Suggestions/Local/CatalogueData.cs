using System.Collections.Frozen;
using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Common;
using FridgeFork.Application.Recipes;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Suggestions.Local;

/// <summary>A product in the index. Only shown names are kept (see <see cref="RecipeVisibility.IsShown"/>).</summary>
public sealed class IndexedProduct
{
    internal IndexedProduct(CatalogueProductRow row, int usageCount)
    {
        Id = row.Id;
        Category = row.Category;
        IsPantryStaple = row.IsPantryStaple;
        Status = row.Status;
        DietTraits = row.DietTraits;
        IsDietClassified = row.IsDietClassified;
        // Defence in depth: only confirmed allergens are kept, whatever the reader returned.
        IsAllergenConfirmed = row.IsAllergenConfirmed;
        Allergens = row.IsAllergenConfirmed ? row.Allergens : Allergen.None;
        UsageCount = usageCount;
        Names = row.Names
            .Where(n => !string.IsNullOrWhiteSpace(n.Name) && RecipeVisibility.IsShown(Origin.Catalogue, n.Status))
            .GroupBy(n => n.Lang)
            .ToFrozenDictionary(g => g.Key, g => g.First());
        SourceLanguage = row.Names.FirstOrDefault(n => n.Status == TranslationStatus.Source && !string.IsNullOrWhiteSpace(n.Name))?.Lang;
        FallbackName = row.Names.FirstOrDefault(n => n.Status == TranslationStatus.Source && !string.IsNullOrWhiteSpace(n.Name))?.Name
            ?? row.Names.FirstOrDefault(n => n.Lang == Language.Bg)?.Name
            ?? row.Names.FirstOrDefault()?.Name
            ?? string.Empty;
    }

    /// <summary>The language of the product's Source name (BG for the original catalogue, EN for "en:" products), or null.</summary>
    private Language? SourceLanguage { get; }

    public Guid Id { get; }

    public ProductCategory Category { get; }

    public bool IsPantryStaple { get; }

    public ProductStatus Status { get; }

    /// <summary>Diet-relevant traits (trusted only when <see cref="IsDietClassified"/>).</summary>
    public ProductDietTraits DietTraits { get; }

    /// <summary>True when the product's diet traits have been classified.</summary>
    public bool IsDietClassified { get; }

    /// <summary>
    /// The product's EU Annex II allergens, confirmed by a reviewer; <see cref="Allergen.None"/> when not confirmed (see
    /// <see cref="IsAllergenConfirmed"/>: unknown is never "absent"). AI drafts never reach the index.
    /// </summary>
    public Allergen Allergens { get; }

    /// <summary>True when <see cref="Allergens"/> was confirmed (an empty set then means "none of the 14").</summary>
    public bool IsAllergenConfirmed { get; }

    /// <summary>Listed recipes whose ingredient lines reference this product (search relevance, quick-add order).</summary>
    public int UsageCount { get; }

    /// <summary>Shown names per language.</summary>
    public IReadOnlyDictionary<Language, CatalogueProductNameRow> Names { get; }

    private string FallbackName { get; }

    /// <summary>True when product search lists it in <paramref name="language"/>: Active, with a shown name there.</summary>
    public bool IsSearchable(Language language) => Status == ProductStatus.Active && Names.ContainsKey(language);

    /// <summary>
    /// The shown name in <paramref name="language"/>, else the source-language name (Source status: BG for the original
    /// catalogue, EN for imported English products), else the shown Bulgarian name, else any name.
    /// </summary>
    public string NameIn(Language language) =>
        Names.TryGetValue(language, out var name) ? name.Name
        : SourceLanguage is { } source && Names.TryGetValue(source, out var sourceName) ? sourceName.Name
        : Names.TryGetValue(Language.Bg, out var bg) ? bg.Name
        : FallbackName;
}

/// <summary>A listed recipe in the index: the fields matching, menus and recipe cards need.</summary>
public sealed class IndexedRecipe
{
    internal IndexedRecipe(CatalogueRecipeRow row, IReadOnlyDictionary<Guid, CatalogueProductRow> products)
    {
        Id = row.Id;
        Slug = row.Slug;
        Origin = row.Origin;
        Course = row.Course;
        Cuisine = string.IsNullOrWhiteSpace(row.Cuisine) ? null : row.Cuisine.Trim().ToLowerInvariant();
        Minutes = row.Minutes;
        Difficulty = row.Difficulty;
        BaseServings = row.BaseServings;
        ImageKey = row.ImageKey;
        HasPhoto = MediaKeys.IsValid(row.ImageKey);

        Titles = row.Translations
            .Where(t => RecipeVisibility.IsShown(row.Origin, t.Status))
            .GroupBy(t => t.Lang)
            .ToFrozenDictionary(g => g.Key, g => g.First().Title);

        var required = row.Ingredients.Where(i => !i.IsOptional).Select(i => i.ProductId).Distinct().ToArray();
        Required = required;
        Optional = row.Ingredients.Where(i => i.IsOptional).Select(i => i.ProductId).Distinct().Except(required).ToArray();
        AllProducts = required.Concat(Optional).ToFrozenSet();

        // Diets judge every required product, pantry staples included (sugar, flour, butter matter for diets);
        // optional ingredients are ignored. A product the snapshot does not have counts as unclassified.
        Diets = DietRules.Compatible(
            required.Select(id => products.TryGetValue(id, out var product)
                ? (product.DietTraits, product.IsDietClassified)
                : (ProductDietTraits.None, false)),
            row.IsMediterranean);
        DietCodeList = DietCodes.ToCodes(Diets);

        ContentSource = row.ContentSource;
        // Every recipe in the index is listed, so only the content source decides.
        IsIndexable = RecipeIndexing.IsIndexable(isListed: true, row.ContentSource);
        UpdatedAt = Utc.From(row.UpdatedAt);
        Languages = [.. LanguageCodes.All.Where(Titles.ContainsKey)];
        _nutrition = RecipeCardNutrition.From(row.Nutrition);
    }

    private volatile RecipeCardNutrition? _nutrition;

    public Guid Id { get; }

    /// <summary>
    /// The per-serving card nutrition (status, energy, protein, carbohydrate, fat and the hidden flags), or null when the
    /// recipe has no calculated value (no row or Unavailable). Loaded with the index and replaced in place by
    /// <see cref="CatalogueIndex.ApplyNutrition"/> / <see cref="CatalogueIndex.ApplyNutritionHidden"/> after a recalculation
    /// or an Admin hide (a reference swap: readers see the old or the new object, never a mix). Cards show it only through
    /// <see cref="RecipeCardNutrition.IsShownOnCards"/> and only while the <c>nutrition</c> feature is on for the caller.
    /// </summary>
    public RecipeCardNutrition? Nutrition
    {
        get => _nutrition;
        internal set => _nutrition = value;
    }

    public string Slug { get; }

    public Origin Origin { get; }

    public Course? Course { get; }

    /// <summary>Lower-case cuisine code, or null.</summary>
    public string? Cuisine { get; }

    public int Minutes { get; }

    public Difficulty? Difficulty { get; }

    public int BaseServings { get; }

    public string? ImageKey { get; }

    /// <summary>
    /// True when the recipe has a photo the card can show: <see cref="ImageKey"/> is set and well-formed
    /// (<see cref="MediaKeys.IsValid"/>, the same test that gives the card an <c>imageUrl</c>). Ranking tiebreak and the
    /// featured-recipes pool.
    /// </summary>
    public bool HasPhoto { get; }

    /// <summary>Shown titles per language.</summary>
    public IReadOnlyDictionary<Language, string> Titles { get; }

    /// <summary>Distinct required product ids (a product listed as both required and optional counts as required).</summary>
    public IReadOnlyList<Guid> Required { get; }

    /// <summary>Distinct optional product ids that are not also required.</summary>
    public IReadOnlyList<Guid> Optional { get; }

    public IReadOnlySet<Guid> AllProducts { get; }

    /// <summary>
    /// The diets the recipe fits (<see cref="DietRules.Compatible"/> over its required products, computed once when
    /// the index version is built).
    /// </summary>
    public Diet Diets { get; }

    /// <summary><see cref="Diets"/> as wire codes (<see cref="DietCodes.ToCodes"/>), computed once for the cards.</summary>
    public IReadOnlyList<string> DietCodeList { get; }

    /// <summary>Where the content comes from (gotvach.bg, Kaggle, user, admin; legacy web rows from the removed AI web search).</summary>
    public ContentSource ContentSource { get; }

    /// <summary>
    /// True when search engines may index the recipe (<see cref="RecipeIndexing.IsIndexable(bool, ContentSource)"/>: it is
    /// listed, being in the index, and not from gotvach.bg). Every SEO feed (sitemap feed, browse, facets, related) keeps
    /// only these.
    /// </summary>
    public bool IsIndexable { get; }

    /// <summary>When the content last changed (UTC), or null when the reader did not say.</summary>
    public DateTimeOffset? UpdatedAt { get; }

    /// <summary>The languages the recipe is shown in itself (rule 7), in bg, en, fi order.</summary>
    public IReadOnlyList<Language> Languages { get; }

    /// <summary>
    /// True when the recipe may be shown in <paramref name="language"/> itself (rule 7, <see cref="RecipeVisibility.IsShown"/>:
    /// that translation is Source or Reviewed, or Machine on a User recipe), with no fallback to another language.
    /// </summary>
    public bool IsShownIn(Language language) => Titles.ContainsKey(language);

    /// <summary>The language the card is shown in for a request in <paramref name="language"/>.</summary>
    public Language ServedLanguage(Language language)
    {
        if (Titles.ContainsKey(language))
        {
            return language;
        }

        foreach (var candidate in LanguageCodes.All)
        {
            if (Titles.ContainsKey(candidate))
            {
                return candidate;
            }
        }

        return language;
    }

    public string TitleIn(Language language) => Titles.TryGetValue(ServedLanguage(language), out var title) ? title : Slug;
}

/// <summary>
/// One immutable, fully built version of the index. Readers take a reference once per request and never see a
/// half-applied update.
/// </summary>
public sealed class CatalogueData
{
    private readonly FrozenDictionary<Language, ProductSearchIndex> _search;
    private readonly FrozenDictionary<Language, Lazy<RecipeTextIndex>> _recipeText;
    private readonly FrozenDictionary<Language, Lazy<IndexedRecipe[]>> _withPhoto;
    private readonly FrozenDictionary<Language, Lazy<IndexableCatalogue>> _indexable;
    private readonly Lazy<IndexedRecipe[]> _sitemap;

    internal CatalogueData(
        IReadOnlyDictionary<Guid, CatalogueRecipeRow> recipeRows,
        IReadOnlyDictionary<Guid, CatalogueProductRow> productRows,
        DateTimeOffset loadedAt)
    {
        _recipeRows = recipeRows as Dictionary<Guid, CatalogueRecipeRow> ?? new Dictionary<Guid, CatalogueRecipeRow>(recipeRows);
        ProductRows = productRows;
        LoadedAt = loadedAt;

        var listed = recipeRows.Values
            .Where(IsListed)
            .Select(r => new IndexedRecipe(r, productRows))
            .Where(r => r.Required.Count > 0)
            .OrderBy(r => r.Id)
            .ToArray();
        Recipes = listed;
        RecipesById = listed.ToFrozenDictionary(r => r.Id);
        RecipesBySlug = listed.GroupBy(r => r.Slug, StringComparer.Ordinal)
            .ToFrozenDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var usage = new Dictionary<Guid, int>();
        foreach (var recipe in listed)
        {
            foreach (var productId in recipe.AllProducts)
            {
                usage[productId] = usage.GetValueOrDefault(productId) + 1;
            }
        }

        Products = productRows.Values
            .Select(p => new IndexedProduct(p, usage.GetValueOrDefault(p.Id)))
            .ToFrozenDictionary(p => p.Id);
        _search = LanguageCodes.All.ToFrozenDictionary(lang => lang, lang => new ProductSearchIndex(lang, Products.Values));
        _recipeText = LanguageCodes.All.ToFrozenDictionary(
            lang => lang,
            lang => new Lazy<RecipeTextIndex>(() => new RecipeTextIndex(lang, Recipes, Products), LazyThreadSafetyMode.ExecutionAndPublication));
        _withPhoto = LanguageCodes.All.ToFrozenDictionary(
            lang => lang,
            lang => new Lazy<IndexedRecipe[]>(() => [.. listed.Where(r => r.HasPhoto && r.IsShownIn(lang))], LazyThreadSafetyMode.ExecutionAndPublication));
        _indexable = LanguageCodes.All.ToFrozenDictionary(
            lang => lang,
            lang => new Lazy<IndexableCatalogue>(() => new IndexableCatalogue(lang, listed, RecipeTextIn(lang)), LazyThreadSafetyMode.ExecutionAndPublication));
        _sitemap = new Lazy<IndexedRecipe[]>(
            () => [.. listed.Where(r => r.IsIndexable && r.Languages.Count > 0).OrderBy(r => r.Slug, StringComparer.Ordinal)],
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public DateTimeOffset LoadedAt { get; }

    /// <summary>Listed recipes (visible to guests and with at least one required ingredient), ordered by id.</summary>
    public IReadOnlyList<IndexedRecipe> Recipes { get; }

    public IReadOnlyDictionary<Guid, IndexedRecipe> RecipesById { get; }

    public IReadOnlyDictionary<string, IndexedRecipe> RecipesBySlug { get; }

    /// <summary>Every product, any status.</summary>
    public IReadOnlyDictionary<Guid, IndexedProduct> Products { get; }

    /// <summary>
    /// Every recipe row of this version (listed or not). Read and changed only by <see cref="CatalogueIndex"/> writers, under
    /// its write lock: <see cref="ReplaceRecipeRow"/> keeps the row in step with an in-place nutrition patch, so a later
    /// partial update (which rebuilds from these rows) does not bring old values back.
    /// </summary>
    internal IReadOnlyDictionary<Guid, CatalogueRecipeRow> RecipeRows => _recipeRows;

    internal IReadOnlyDictionary<Guid, CatalogueProductRow> ProductRows { get; }

    private readonly Dictionary<Guid, CatalogueRecipeRow> _recipeRows;

    /// <summary>Replaces one stored row (caller holds the index's write lock; readers never enumerate the rows).</summary>
    internal void ReplaceRecipeRow(CatalogueRecipeRow row) => _recipeRows[row.Id] = row;

    public ProductSearchIndex SearchIn(Language language) => _search[language];

    /// <summary>
    /// Folded recipe titles and ingredient names for catalogue search in <paramref name="language"/>; built on first use
    /// for this index version (a search never folds the whole catalogue again).
    /// </summary>
    public RecipeTextIndex RecipeTextIn(Language language) => _recipeText[language].Value;

    /// <summary>
    /// Listed recipes (<see cref="Recipes"/>, so already guest-visible: public, not deleted or hidden) that have a photo
    /// (<see cref="IndexedRecipe.HasPhoto"/>) and are shown in <paramref name="language"/> itself
    /// (<see cref="IndexedRecipe.IsShownIn"/>), ordered by id. Built on first use for this index version.
    /// </summary>
    public IReadOnlyList<IndexedRecipe> WithPhotoIn(Language language) => _withPhoto[language].Value;

    /// <summary>
    /// Indexable recipes (<see cref="IndexedRecipe.IsIndexable"/>) shown in <paramref name="language"/> itself, in browse
    /// order, grouped by cuisine and course. Built on first use for this index version.
    /// </summary>
    public IndexableCatalogue IndexableIn(Language language) => _indexable[language].Value;

    /// <summary>
    /// Every indexable recipe shown in at least one language, ordered by slug (ordinal), for the sitemap feed. Built on
    /// first use for this index version.
    /// </summary>
    public IReadOnlyList<IndexedRecipe> SitemapRecipes => _sitemap.Value;

    private static bool IsListed(CatalogueRecipeRow row)
    {
        var statuses = new Dictionary<Language, TranslationStatus>();
        foreach (var translation in row.Translations)
        {
            statuses.TryAdd(translation.Lang, translation.Status);
        }

        return RecipeVisibility.IsListed(row.Origin, row.Visibility, statuses) && !string.IsNullOrWhiteSpace(row.Slug);
    }
}

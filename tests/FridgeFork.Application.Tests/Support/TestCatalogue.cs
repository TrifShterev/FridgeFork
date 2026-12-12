using System.Security.Cryptography;
using System.Text;
using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Tests.Support;

/// <summary>
/// A small in-memory catalogue builder (CatalogueSnapshot rows, no database). Products and recipes are addressed by
/// short keys; ids are derived from the keys, so they are stable and readable in failures. A product used by a
/// recipe but never declared is added as a plain Vegetables product named after its key (bg Source, en/fi Reviewed).
/// </summary>
internal sealed class TestCatalogue
{
    private readonly Dictionary<string, CatalogueProductRow> _products = new(StringComparer.Ordinal);
    private readonly List<CatalogueRecipeRow> _recipes = [];
    private readonly Dictionary<Guid, string> _keys = [];

    public static Guid P(string key) => IdOf("product:" + key);

    public static Guid R(string key) => IdOf("recipe:" + key);

    /// <summary>A well-formed recipe photo key (<c>recipes/{32 hex}.webp</c>), derived from a text.</summary>
    public static string PhotoKey(string text) => $"recipes/{IdOf("photo:" + text):N}.webp";

    public static Guid IdOf(string text) => new(MD5.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>A name row. Defaults to a Reviewed name without synonyms.</summary>
    public static CatalogueProductNameRow Name(Language lang, string text, TranslationStatus status = TranslationStatus.Reviewed, params string[] synonyms) =>
        new(lang, text, synonyms, status);

    /// <summary>The usual three names of a product: bg Source, en and fi Reviewed.</summary>
    public static CatalogueProductNameRow[] AllNames(string bg, string? en = null, string? fi = null) =>
    [
        Name(Language.Bg, bg, TranslationStatus.Source),
        Name(Language.En, en ?? bg),
        Name(Language.Fi, fi ?? bg),
    ];

    /// <summary>Declares a product with the given names (default: bg/en/fi all equal to the key).</summary>
    public TestCatalogue Product(
        string key,
        ProductCategory category = ProductCategory.Vegetables,
        bool staple = false,
        ProductStatus status = ProductStatus.Active,
        params CatalogueProductNameRow[] names)
    {
        _products[key] = new CatalogueProductRow(P(key), category, staple, status, names.Length > 0 ? names : AllNames(key));
        return this;
    }

    /// <summary>Sets the allergen projection of a declared product (what the reader would project).</summary>
    public TestCatalogue Allergens(string key, FridgeFork.Domain.Catalogue.Allergen allergens, bool confirmed)
    {
        _products[key] = _products[key] with { Allergens = allergens, IsAllergenConfirmed = confirmed };
        return this;
    }

    /// <summary>Declares plain products (so they can be put in a fridge without any recipe using them).</summary>
    public TestCatalogue Products(params string[] keys)
    {
        foreach (var key in keys)
        {
            Product(key);
        }

        return this;
    }

    /// <summary>Declares a pantry staple (salt, oil).</summary>
    public TestCatalogue Staple(string key) => Product(key, ProductCategory.Pantry, staple: true);

    /// <summary>
    /// Declares a recipe. Defaults: Catalogue origin, Public, bg Source + en/fi Reviewed (titles = key), 60 minutes
    /// (no time bonus), 4 servings.
    /// </summary>
    public TestCatalogue Recipe(
        string key,
        Course? course,
        string? cuisine,
        IEnumerable<string> required,
        IEnumerable<string>? optional = null,
        int minutes = 60,
        Origin origin = Origin.Catalogue,
        Visibility visibility = Visibility.Public,
        IReadOnlyList<CatalogueRecipeTextRow>? translations = null,
        string? slug = null,
        string? imageKey = null,
        ContentSource source = ContentSource.Kaggle,
        DateTime? updatedAt = null)
    {
        var requiredKeys = required.ToList();
        var optionalKeys = (optional ?? []).ToList();
        foreach (var k in requiredKeys.Concat(optionalKeys))
        {
            _keys[P(k)] = k;
        }

        var ingredients = requiredKeys.Select(k => new CatalogueIngredientRow(P(k), IsOptional: false))
            .Concat(optionalKeys.Select(k => new CatalogueIngredientRow(P(k), IsOptional: true)))
            .ToList();
        return RecipeWithIngredients(key, course, cuisine, ingredients, minutes, origin, visibility, translations, slug, imageKey, source, updatedAt);
    }

    /// <summary>Declares a recipe from raw ingredient rows (to test duplicate and ordering rules).</summary>
    public TestCatalogue RecipeWithIngredients(
        string key,
        Course? course,
        string? cuisine,
        IReadOnlyList<CatalogueIngredientRow> ingredients,
        int minutes = 60,
        Origin origin = Origin.Catalogue,
        Visibility visibility = Visibility.Public,
        IReadOnlyList<CatalogueRecipeTextRow>? translations = null,
        string? slug = null,
        string? imageKey = null,
        ContentSource source = ContentSource.Kaggle,
        DateTime? updatedAt = null)
    {
        _recipes.Add(new CatalogueRecipeRow(
            R(key),
            slug ?? key,
            origin,
            visibility,
            course,
            cuisine,
            minutes,
            Difficulty.Easy,
            4,
            imageKey,
            ingredients,
            translations ?? Texts(key))
        {
            ContentSource = source,
            UpdatedAt = updatedAt,
        });
        return this;
    }

    /// <summary>The standard translations: bg Source, en and fi Reviewed, titles = key + language suffix.</summary>
    public static IReadOnlyList<CatalogueRecipeTextRow> Texts(string title) =>
    [
        new(Language.Bg, title + " bg", TranslationStatus.Source),
        new(Language.En, title + " en", TranslationStatus.Reviewed),
        new(Language.Fi, title + " fi", TranslationStatus.Reviewed),
    ];

    public CatalogueSnapshot Snapshot()
    {
        var products = new Dictionary<string, CatalogueProductRow>(_products, StringComparer.Ordinal);
        foreach (var ingredient in _recipes.SelectMany(r => r.Ingredients))
        {
            if (!products.Values.Any(p => p.Id == ingredient.ProductId))
            {
                var name = _keys.TryGetValue(ingredient.ProductId, out var key) ? key : ingredient.ProductId.ToString("N")[..8];
                products["auto:" + ingredient.ProductId] = new CatalogueProductRow(
                    ingredient.ProductId, ProductCategory.Vegetables, false, ProductStatus.Active, AllNames(name));
            }
        }

        return new CatalogueSnapshot([.. _recipes], [.. products.Values]);
    }

    public CatalogueIndex Index()
    {
        var index = new CatalogueIndex(TimeProvider.System);
        index.Load(Snapshot());
        return index;
    }

    public static IReadOnlySet<Guid> Fridge(params string[] keys) => keys.Select(P).ToHashSet();

    public static IReadOnlyList<FridgeItemDto> Items(params string[] keys) => [.. keys.Select(k => new FridgeItemDto(P(k)))];
}

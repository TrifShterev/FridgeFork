using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Domain.Common;
using FridgeFork.Importer.Mapping;
using FridgeFork.Importer.Source;

namespace FridgeFork.Importer.Pipeline;

internal static class ProductKeys
{
    /// <summary>
    /// The correlation key sent to the AI for a product. Product names are Bulgarian text, but a key may only hold
    /// A-Z a-z 0-9 _ . : -, so it is "p" plus 16 hex characters of the name's SHA-256 (stable across runs).
    /// </summary>
    public static string For(string productName) =>
        "p" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(productName)))[..16].ToLowerInvariant();
}

internal static class StageNames
{
    public const string StructureRecipes = "structure-recipes";
    public const string ClassifyRecipes = "classify-recipes";
    public const string ClassifyProducts = "classify-products";
    public const string ClassifyProductDiets = "classify-product-diets";
    public const string ClassifyRecipeDiets = "classify-recipe-diets";
    public const string TranslateRecipes = "translate-recipes";
    public const string TranslateProducts = "translate-products";
}

internal static class LanguageMap
{
    public static Language ToDomain(TranslationLanguage language) => language switch
    {
        TranslationLanguage.Bg => Language.Bg,
        TranslationLanguage.En => Language.En,
        TranslationLanguage.Fi => Language.Fi,
        _ => throw new ArgumentOutOfRangeException(nameof(language)),
    };

    public static TranslationLanguage ToAi(string isoCode) => TranslationLanguages.ParseIsoCode(isoCode);
}

/// <summary>Reads the restored source and maps it in memory (every stage starts from this; it takes a few seconds).</summary>
internal static class CatalogueSource
{
    public static async Task<MappedCatalogue> ReadAndMapAsync(string sourceConnectionString, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var source = await new SourceReader(sourceConnectionString).ReadAllAsync(cancellationToken);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Read {source.Recipes.Count:N0} recipes, {source.RecipeIngredients.Count:N0} ingredient lines, {source.Ingredients.Count:N0} names, {source.Categories.Count:N0} categories in {stopwatch.Elapsed.TotalSeconds:F1}s."));

        var catalogue = new CatalogueMapper().Map(source);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Mapped in {stopwatch.Elapsed.TotalSeconds:F1}s."));
        return catalogue;
    }
}

/// <summary>The candidate pool: Quality-filtered dishes (drinks and preserves are not menu material), in a stable pseudo-random order.</summary>
internal static class Pool
{
    public static IReadOnlyList<MappedRecipe> Build(MappedCatalogue catalogue, int poolSize)
    {
        var pool = catalogue.Recipes
            .Where(r => ImportFilter.Keeps(r, ImportFilterKind.Quality) && r.CategoryKind is CategoryKind.Dish or CategoryKind.UnknownDish)
            .OrderBy(r => StableOrder(r.ExternalId))
            .ThenBy(r => r.SourceId)
            .ToList();
        return poolSize > 0 && pool.Count > poolSize ? pool.Take(poolSize).ToList() : pool;
    }

    /// <summary>A stable pseudo-random rank for a key: the first 8 bytes of its SHA-256.</summary>
    public static ulong StableOrder(string key) =>
        BitConverter.ToUInt64(SHA256.HashData(Encoding.UTF8.GetBytes(key)), 0);

    public static IReadOnlyList<string> DistinctProductKeys(MappedRecipe recipe) =>
        recipe.Ingredients.Select(i => i.ProductKey).Distinct(StringComparer.Ordinal).ToList();
}

internal static class Results
{
    public static BatchOutcome Outcome<T>(AiBatchResult<T> result, Func<T, string> keyOf, Func<T, bool>? include = null) =>
        new(
            result.Items.Where(i => include?.Invoke(i) ?? true).Select(keyOf).ToHashSet(StringComparer.Ordinal),
            result.Failures,
            result.Usage);
}

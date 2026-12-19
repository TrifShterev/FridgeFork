using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Abstractions.Nutrition;

/// <summary>
/// Reads the reference foods for the admin nutrition review (nutrition plan section 7.1, "admin candidate search"):
/// name search across sources, the deterministic candidates of a product, one food in full and the source list.
/// Implemented by domain-data (<c>Infrastructure/Persistence</c>), registered by <c>AddPersistence()</c>. Read-only,
/// <c>AsNoTracking</c>, parameterized; never EF types.
/// </summary>
public interface IFoodNutritionSearch
{
    /// <summary>
    /// Foods with a <c>FoodNutritionNames</c> row whose <c>Name</c> contains <see cref="FoodSearchQuery.Search"/>
    /// (case- and accent-insensitive as the column collation allows; <c>%</c>, <c>_</c>, <c>[</c> escaped), optionally
    /// only in <see cref="FoodSearchQuery.Lang"/> and only from the source <see cref="FoodSearchQuery.SourceCode"/>.
    /// Unless <see cref="FoodSearchQuery.IncludeUnusable"/>, retired foods, energy-flagged foods and foods without energy are
    /// left out. One hit per food: the best name (exact match first, then names that start with the search, then the
    /// shortest name). Order: exact, then prefix, then the rest; within a group by the matched name's length, then
    /// <c>SourceCode</c>, then <c>SourceFoodId</c>. Paged; one query for the page, one for the total.
    /// </summary>
    Task<FoodSearchPage> SearchAsync(FoodSearchQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// The deterministic candidates of a product, best first, at most <paramref name="max"/> (1..20): <b>exactly</b> the
    /// ranking <c>match-nutrition</c> uses (the importer's <c>NutritionFoodIndex.Search</c> over the product's bg/en/fi
    /// names and synonyms: usable foods only, Bulgarian names against НЦОЗА, English against Fineli EN and USDA, Finnish
    /// against Fineli FI, dishes only when no plain food scores). Empty for an unknown product or one without names. The
    /// food index may be cached in memory (singleton, rebuilt lazily after at most 10 minutes or on demand); it must not
    /// be loaded at start-up (the build runs <c>Program.cs</c> without a database).
    /// </summary>
    Task<IReadOnlyList<FoodCandidateRecord>> CandidatesForProductAsync(Guid productId, int max, CancellationToken cancellationToken);

    /// <summary>One food in full (values, names, flags, every portion), whatever its flags, or null when unknown.</summary>
    Task<FoodDetailRecord?> GetFoodAsync(Guid foodId, CancellationToken cancellationToken);

    /// <summary>Every <c>NutritionSources</c> row with its number of foods (retired included), ordered by <c>Code</c>.</summary>
    Task<IReadOnlyList<NutritionSourceRecord>> ListSourcesAsync(CancellationToken cancellationToken);
}

/// <summary>A food name search (see <see cref="IFoodNutritionSearch.SearchAsync"/>).</summary>
/// <param name="Search">Trimmed, 2–100 characters.</param>
/// <param name="SourceCode">Only foods of this source (<c>fineli</c>, <c>ncpha</c>, <c>usda-sr</c>, ...), or null.</param>
/// <param name="Lang">Only names in this language, or null for any.</param>
/// <param name="IncludeUnusable">Also retired, energy-flagged and energy-less foods.</param>
/// <param name="Page">1-based page.</param>
/// <param name="PageSize">1..50.</param>
public sealed record FoodSearchQuery(string Search, string? SourceCode, Language? Lang, bool IncludeUnusable, int Page, int PageSize);

/// <summary>A page of food search hits.</summary>
public sealed record FoodSearchPage(IReadOnlyList<FoodSearchHit> Items, int TotalCount);

/// <summary>One food that matched a search, with the name that matched.</summary>
public sealed record FoodSearchHit(FoodSummaryRecord Food, string MatchedName, Language MatchedLang);

/// <summary>How a deterministic candidate matched the product's names.</summary>
public enum FoodCandidateTier
{
    /// <summary>Only the head word matched.</summary>
    Head = 0,

    /// <summary>Every token of a product name appears in the food name.</summary>
    AllTokens = 1,

    /// <summary>A product synonym equals the food name.</summary>
    Synonym = 2,

    /// <summary>A product name equals the food name.</summary>
    Exact = 3,
}

/// <summary>One deterministic candidate of a product.</summary>
/// <param name="Food">The food.</param>
/// <param name="Score">The base score 0–100 (what <c>MatchScore</c> stores).</param>
/// <param name="Tier">How it matched.</param>
public sealed record FoodCandidateRecord(FoodSummaryRecord Food, int Score, FoodCandidateTier Tier);

/// <summary>A <c>NutritionSources</c> row.</summary>
public sealed record NutritionSourceRecord(
    string Code,
    string Name,
    string? Licence,
    string AttributionText,
    string? Url,
    string? ReleaseLabel,
    int FoodCount);

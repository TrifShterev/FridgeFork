using FridgeFork.Application.Common;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

// The suggestion contract. The namespace is the parent (not Suggestions.Local) so it stays engine-neutral: the local
// matching engine (application-api, Suggestions/Local) is the only engine today; AI web recipe search was removed.
namespace FridgeFork.Application.Suggestions;

/// <summary>
/// Suggests recipes (and, from 6 products, menus) for a fridge. Implementations are registered as keyed services
/// (<see cref="SuggestionEngineKeys"/>): <c>local</c> behind <c>POST /suggestions</c>.
/// </summary>
public interface ISuggestionEngine
{
    SuggestionSource Source { get; }

    Task<SuggestionsResponse> SuggestAsync(SuggestionQuery query, CancellationToken cancellationToken);
}

/// <summary>DI keys of the engines.</summary>
public static class SuggestionEngineKeys
{
    public const string Local = "local";
}

/// <summary>Product-count gates and result sizes of the suggestion engines.</summary>
public static class SuggestionRules
{
    /// <summary>Fewer products than this: a hint only, no results.</summary>
    public const int MinProductsForRecipes = 3;

    /// <summary>From this many products: recipes and menus.</summary>
    public const int MinProductsForMenus = 6;

    public const int RecipeCount = 3;
    public const int MenuCount = 3;

    /// <summary>Upper bound on fridge items per request (validated).</summary>
    public const int MaxFridgeItems = 100;

    /// <summary>Highest <c>recipeRound</c> / <c>menuRound</c> ("Spin the fork!" presses) a request may ask for.</summary>
    public const int MaxRound = 20;

    public static SuggestionGate GateFor(int productCount) => productCount switch
    {
        < MinProductsForRecipes => SuggestionGate.Hint,
        < MinProductsForMenus => SuggestionGate.Recipes,
        _ => SuggestionGate.RecipesAndMenus,
    };
}

/// <summary>Which engine produced a result.</summary>
public enum SuggestionSource
{
    Local = 0,
}

/// <summary>What the fridge allows.</summary>
public enum SuggestionGate
{
    /// <summary>Fewer than 3 products: show a hint, no results.</summary>
    Hint = 0,

    /// <summary>3–5 products: 3 recipes.</summary>
    Recipes = 1,

    /// <summary>6 or more products: 3 recipes and 3 menus.</summary>
    RecipesAndMenus = 2,
}

/// <summary>Input of an engine.</summary>
/// <param name="Language">The response language.</param>
/// <param name="Items">The fridge.</param>
/// <param name="UserId">The signed-in user, or null for guests.</param>
/// <param name="ClientId">The guest client id, or null.</param>
public sealed record SuggestionQuery(Language Language, IReadOnlyList<FridgeItemDto> Items, Guid? UserId = null, Guid? ClientId = null)
{
    /// <summary>
    /// Cooking time lower bound in minutes (inclusive), or null. With either bound set, only recipes whose total
    /// <c>Minutes</c> is in range, and not 0 (unknown), may be suggested or put in a menu. See <see cref="CookingTimeRange"/>.
    /// </summary>
    public int? MinMinutes { get; init; }

    /// <summary>Cooking time upper bound in minutes (inclusive), or null. See <see cref="MinMinutes"/>.</summary>
    public int? MaxMinutes { get; init; }

    /// <summary>
    /// The <c>nutrition</c> feature is on for the caller: cards carry the nutrition badge (<see cref="RecipeCardDto.WithNutrition"/>).
    /// Resolved by the handler; default false.
    /// </summary>
    public bool WithNutrition { get; init; }

    /// <summary>The two bounds as a filter (off when both are null).</summary>
    public CookingTimeRange CookingTime => new(MinMinutes, MaxMinutes);

    /// <summary>
    /// Diets every suggested recipe (and every menu course) must fit, or <see cref="Diet.None"/> for no filter: the local
    /// engine keeps only recipes whose computed diets include all of these. Mapped from wire codes by
    /// <see cref="DietCodes"/>.
    /// </summary>
    public Diet Diets { get; init; }

    /// <summary>
    /// Which set of recipes to return: 0 is the best set; round k is built like round 0 but excludes every
    /// recipe returned in rounds 0..k−1 (deterministic, no server state). 0..<see cref="SuggestionRules.MaxRound"/>.
    /// </summary>
    public int RecipeRound { get; init; }

    /// <summary>
    /// Which set of menus to return: like <see cref="RecipeRound"/>, round k excludes every recipe used in the
    /// menus of rounds 0..k−1. Independent of <see cref="RecipeRound"/>.
    /// </summary>
    public int MenuRound { get; init; }
}

/// <summary>One product in the fridge.</summary>
/// <param name="ProductId">A catalogue product id (from product search).</param>
/// <param name="Quantity">How much is there, if the user said. Matching does not use amounts yet.</param>
public sealed record FridgeItemDto(Guid ProductId, QuantityDto? Quantity = null);

/// <summary>Suggestions for a fridge.</summary>
/// <param name="Gate">What the product count allows; <c>hint</c> means both lists are empty.</param>
/// <param name="ProductCount">Distinct known products in the fridge (what the gates count; pantry staples included).</param>
/// <param name="Source">The engine that answered.</param>
/// <param name="Recipes">Up to 3 recipe cards, best first, varied by cuisine and course.</param>
/// <param name="Menus">Up to 3 menus (only with 6+ products).</param>
/// <param name="IgnoredProductIds">Fridge product ids the catalogue does not know (stale local data); not counted.</param>
/// <param name="HasMoreRecipes">True when the next <c>recipeRound</c> would return at least one recipe not shown yet.</param>
/// <param name="HasMoreMenus">True when the next <c>menuRound</c> would return at least one menu (of recipes not used in a menu yet).</param>
public sealed record SuggestionsResponse(
    SuggestionGate Gate,
    int ProductCount,
    SuggestionSource Source,
    IReadOnlyList<RecipeCardDto> Recipes,
    IReadOnlyList<MenuCardDto> Menus,
    IReadOnlyList<Guid> IgnoredProductIds,
    bool HasMoreRecipes,
    bool HasMoreMenus);

/// <summary>A recipe card with its match against the fridge.</summary>
/// <param name="RecipeId">Recipe id (for saving).</param>
/// <param name="Slug">Recipe slug (for the recipe page URL).</param>
/// <param name="Title">Title in <paramref name="Language"/>.</param>
/// <param name="Language">The language the title is in (the requested one for catalogue recipes).</param>
/// <param name="Origin">Catalogue or user recipe (<c>web</c> only on recipes saved before AI web search was removed).</param>
/// <param name="Course">Course, or null when unclassified.</param>
/// <param name="Cuisine">Lower-case cuisine code, or null.</param>
/// <param name="Minutes">Total time in minutes.</param>
/// <param name="Difficulty">Difficulty, or null.</param>
/// <param name="Coverage">Matched required ÷ total required ingredients (pantry staples count as matched), 0..1.</param>
/// <param name="RequiredCount">Distinct required products.</param>
/// <param name="MatchedCount">Required products available (fridge or pantry staple).</param>
/// <param name="UsedProductIds">Fridge products the recipe uses ("Uses N of your products"); pantry staples excluded.</param>
/// <param name="Missing">Required products that are missing; optional ingredients and pantry staples are never listed.</param>
/// <param name="Diets">
/// Diet codes the recipe fits (DietCode values, DietCodes.All order) for the card's diet chips; empty when none or unknown
/// (and for the caller's own private recipes, which are not in the catalogue index). In memory.
/// </param>
/// <param name="CommentCount">
/// Public comments on the recipe (not deleted or hidden), from the in-memory comment-count cache (refreshed after each
/// comment change and every 10 minutes); 0 when none or not loaded yet.
/// </param>
/// <param name="ImageUrl">Path of the recipe's photo (<c>/api/v1/media/recipes/{key}.webp</c>), or null when it has none (the app shows a placeholder).</param>
/// <param name="RatingAverage">
/// The recipe's average rating ("Fork-o-meter", 1..5, one decimal), or null when nobody has voted: show the badge only
/// when <paramref name="RatingCount"/> is 1 or more. From the in-memory rating cache (refreshed after each vote and every
/// 10 minutes), never a database query per search.
/// </param>
/// <param name="RatingCount">How many votes the average is from (0 = no badge).</param>
/// <param name="EnergyKcalPerServing">
/// The nutrition badge ("≈ 420 kcal"): energy per serving of the recipe as written, rounded (nearest 10 kcal, 5 below
/// 100); it never changes with servings. Null when there is no badge: the <c>nutrition</c> feature is off for the caller,
/// the status is Low or Unavailable, the values wait for an Admin review, or the recipe is not in the catalogue index (the
/// caller's own private recipes). From memory, never a query per card.
/// </param>
/// <param name="NutritionStatus">
/// <c>high</c> (plain value) or <c>medium</c> (prefix "≈" and an "Estimated" title) when
/// <paramref name="EnergyKcalPerServing"/> is set; null otherwise.
/// </param>
public sealed record RecipeCardDto(
    Guid RecipeId,
    string Slug,
    string Title,
    Language Language,
    Origin Origin,
    Course? Course,
    string? Cuisine,
    int Minutes,
    Difficulty? Difficulty,
    double Coverage,
    int RequiredCount,
    int MatchedCount,
    IReadOnlyList<Guid> UsedProductIds,
    IReadOnlyList<MissingProductDto> Missing,
    IReadOnlyList<string> Diets,
    int CommentCount,
    string? ImageUrl = null,
    double? RatingAverage = null,
    int RatingCount = 0,
    int? EnergyKcalPerServing = null,
    Domain.Nutrition.NutritionStatus? NutritionStatus = null)
{
    /// <summary>
    /// This card with the nutrition badge of <paramref name="recipe"/> when <paramref name="show"/> (the <c>nutrition</c>
    /// feature is on for the caller) and the recipe's values may appear on cards (High or Medium, not hidden); otherwise
    /// unchanged.
    /// </summary>
    public RecipeCardDto WithNutrition(Local.IndexedRecipe? recipe, bool show) =>
        show && recipe?.Nutrition is { IsShownOnCards: true } nutrition
            ? this with { EnergyKcalPerServing = nutrition.CardEnergyKcal, NutritionStatus = nutrition.Status }
            : this;
}

/// <summary>A product a recipe or menu needs that the fridge lacks.</summary>
/// <param name="ProductId">Product id (so the client can add it to the fridge or a list).</param>
/// <param name="Name">Name in the response language.</param>
/// <param name="Category">Product category (for the category dot).</param>
public sealed record MissingProductDto(Guid ProductId, string Name, ProductCategory Category);

/// <summary>A three-course menu.</summary>
/// <param name="MenuId">Deterministic id derived from the three recipe ids (same dishes, same id), used to save the menu.</param>
/// <param name="Cuisine">The cuisine the menu was built around.</param>
/// <param name="Starter">The starter.</param>
/// <param name="Main">The main course.</param>
/// <param name="Dessert">The dessert.</param>
/// <param name="BorrowedCourses">Courses taken from another cuisine because the menu's cuisine had none left.</param>
/// <param name="TotalMinutes">Sum of the three recipes' minutes.</param>
/// <param name="Coverage">Matched ÷ required over the three recipes, 0..1.</param>
/// <param name="Missing">Union of the three recipes' missing products, without duplicates.</param>
public sealed record MenuCardDto(
    Guid MenuId,
    string Cuisine,
    RecipeCardDto Starter,
    RecipeCardDto Main,
    RecipeCardDto Dessert,
    IReadOnlyList<Course> BorrowedCourses,
    int TotalMinutes,
    double Coverage,
    IReadOnlyList<MissingProductDto> Missing);

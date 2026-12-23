using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Abstractions.Catalogue;

/// <summary>
/// Reads everything the in-memory <c>CatalogueIndex</c> needs (matching, menus, product search and recipe cards)
/// in one pass. Implemented by domain-data in <c>Infrastructure/Persistence</c>; registered <b>scoped</b> by
/// <c>AddPersistence()</c>.
/// <para>
/// Called by the start-up hosted service, by <c>POST /admin/catalogue/reload</c>, and after approvals (partial
/// reads). It is never called per search. Implementations must be read-only (<c>AsNoTracking</c>), must not
/// filter on translation status (the index applies the visibility rules itself) and must return plain rows: no
/// EF entities, no lazy navigation.
/// </para>
/// <para>
/// <b>Soft-deleted recipes</b> (<c>Recipe.DeletedAt</c> set; see <c>IAdminRecipeEditor</c>) are never returned by
/// either method, so a partial read after an admin delete drops the recipe from the index.
/// </para>
/// </summary>
public interface ICatalogueReader
{
    /// <summary>
    /// Returns every recipe whose <see cref="Recipe.Visibility"/> is <see cref="Visibility.Public"/> (any
    /// <see cref="Origin"/>), and every product (any <see cref="ProductStatus"/>). Recipes that are not Public may
    /// be omitted; the index ignores them anyway.
    /// </summary>
    Task<CatalogueSnapshot> ReadAllAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Returns the given recipes (whatever their visibility, so the index can drop recipes that became hidden) plus
    /// every product their ingredient lines reference. Ids that do not exist are simply absent from the result.
    /// Used to update the index in-process after approvals, unapprovals and web-engine inserts.
    /// </summary>
    Task<CatalogueSnapshot> ReadRecipesAsync(IReadOnlyCollection<Guid> recipeIds, CancellationToken cancellationToken);
}

/// <summary>A consistent read of recipes and products. Lists are never null.</summary>
public sealed record CatalogueSnapshot(
    IReadOnlyList<CatalogueRecipeRow> Recipes,
    IReadOnlyList<CatalogueProductRow> Products)
{
    public static CatalogueSnapshot Empty { get; } = new([], []);
}

/// <summary>
/// One recipe as the index needs it. Maps 1:1 to <see cref="Recipe"/> columns; <see cref="Slug"/> is the
/// recipe-level slug (slugs are not per language).
/// </summary>
/// <param name="Id"><see cref="Recipe"/>.Id.</param>
/// <param name="Slug"><see cref="Recipe.Slug"/>.</param>
/// <param name="Origin"><see cref="Recipe.Origin"/>.</param>
/// <param name="Visibility"><see cref="Recipe.Visibility"/>.</param>
/// <param name="Course"><see cref="Recipe.Course"/>; null when unclassified.</param>
/// <param name="Cuisine"><see cref="Recipe.Cuisine"/> (lower-case code); null when unclassified.</param>
/// <param name="Minutes"><see cref="Recipe.Minutes"/> (total time).</param>
/// <param name="Difficulty"><see cref="Recipe.Difficulty"/>.</param>
/// <param name="BaseServings"><see cref="Recipe.BaseServings"/>.</param>
/// <param name="ImageKey"><see cref="Recipe.ImageKey"/>.</param>
/// <param name="Ingredients">Every ingredient line (one entry per <see cref="RecipeIngredient"/> row, duplicates included).</param>
/// <param name="Translations">One entry per existing <see cref="RecipeTranslation"/> row (bg, en, fi as present).</param>
public sealed record CatalogueRecipeRow(
    Guid Id,
    string Slug,
    Origin Origin,
    Visibility Visibility,
    Course? Course,
    string? Cuisine,
    int Minutes,
    Difficulty? Difficulty,
    int BaseServings,
    string? ImageKey,
    IReadOnlyList<CatalogueIngredientRow> Ingredients,
    IReadOnlyList<CatalogueRecipeTextRow> Translations)
{
    /// <summary>
    /// <see cref="Recipe.IsMediterranean"/>: true when the recipe fits the Mediterranean diet, false when it does not,
    /// null when unclassified (treated as not Mediterranean). Defaults to null.
    /// </summary>
    public bool? IsMediterranean { get; init; }

    /// <summary>
    /// <see cref="Recipe.ContentSource"/>. Drives search-engine indexing (<c>RecipeIndexing.IsIndexable</c>): gotvach.bg
    /// recipes are never indexable. Defaults to <see cref="ContentSource.Gotvach"/>, so a reader that does not project
    /// it yet fails closed (nothing is indexable) instead of open.
    /// </summary>
    public ContentSource ContentSource { get; init; }

    /// <summary>
    /// When the recipe's content last changed (UTC): the latest of <see cref="Recipe.UpdatedAt"/> and the
    /// <c>UpdatedAt</c> of its translation rows (any language). Feeds <c>lastmod</c> of the sitemap feed. Null when the
    /// reader does not project it (the feed then sends <c>updatedAt</c> null).
    /// </summary>
    public DateTime? UpdatedAt { get; init; }

    /// <summary>
    /// The recipe's <c>RecipeNutrition</c> row reduced to what recipe cards need (nutrition plan section 7.1, "loaded at
    /// warm-up"), or null when the recipe has no row, or its status is <c>Unavailable</c> and it is neither
    /// <c>HiddenByAdmin</c> nor accepted by an Admin (<c>ReviewAcceptedRules</c> not null). All mean "no card value"; a hidden
    /// or accepted Unavailable row is projected so the Admin's decision survives in-process patches. Both
    /// <see cref="ICatalogueReader.ReadAllAsync"/> and <see cref="ICatalogueReader.ReadRecipesAsync"/> project it, in the
    /// same pass (a left join, no query per recipe). Defaults to null, so a reader that does not project it yet shows no
    /// card values.
    /// </summary>
    public CatalogueNutritionRow? Nutrition { get; init; }
}

/// <summary>
/// The card part of a <c>RecipeNutrition</c> row: whole-recipe values at <paramref name="BaseServings"/> (the row's
/// snapshot); the index divides them per serving. Projected for High, Medium and Low rows, and for Unavailable rows only
/// when they are <c>HiddenByAdmin</c> or have an acceptance (<see cref="ReviewAcceptance"/> not null).
/// </summary>
/// <param name="Status"><c>RecipeNutrition.Status</c>.</param>
/// <param name="EnergyKcal"><c>EnergyKcal</c> (whole recipe).</param>
/// <param name="ProteinG"><c>ProteinG</c> (whole recipe).</param>
/// <param name="CarbohydrateG"><c>CarbohydrateG</c> (whole recipe).</param>
/// <param name="FatG"><c>FatG</c> (whole recipe).</param>
/// <param name="BaseServings"><c>RecipeNutrition.BaseServings</c>.</param>
/// <param name="NeedsReview"><c>NeedsReview</c>.</param>
/// <param name="HiddenByAdmin"><c>HiddenByAdmin</c>.</param>
public sealed record CatalogueNutritionRow(
    Domain.Nutrition.NutritionStatus Status,
    decimal? EnergyKcal,
    decimal? ProteinG,
    decimal? CarbohydrateG,
    decimal? FatG,
    int BaseServings,
    bool NeedsReview,
    bool HiddenByAdmin)
{
    /// <summary><c>RecipeNutrition.ReviewRules</c>.</summary>
    public Domain.Nutrition.RecipeReviewRules ReviewRules { get; init; }

    /// <summary>
    /// <c>RecipeReviewAcceptance.From(ReviewAcceptedRules, ReviewAcceptedKcalPerServing)</c>, also when it no longer covers the
    /// values; null when never accepted. The index keeps it through recalculations and works out <see cref="NeedsReview"/>
    /// from it, like the store does.
    /// </summary>
    public Application.Nutrition.RecipeReviewAcceptance? ReviewAcceptance { get; init; }
}

/// <summary>An ingredient line reduced to what matching needs.</summary>
/// <param name="ProductId"><see cref="RecipeIngredient.ProductId"/>.</param>
/// <param name="IsOptional"><see cref="RecipeIngredient.IsOptional"/>.</param>
public sealed record CatalogueIngredientRow(Guid ProductId, bool IsOptional);

/// <summary>A recipe's title in one language with that translation's review state.</summary>
/// <param name="Lang"><see cref="RecipeTranslation.Lang"/>.</param>
/// <param name="Title"><see cref="RecipeTranslation.Title"/>.</param>
/// <param name="Status"><see cref="RecipeTranslation.Status"/>.</param>
public sealed record CatalogueRecipeTextRow(Language Lang, string Title, TranslationStatus Status);

/// <summary>A product with its names. Maps 1:1 to <see cref="Product"/> plus its translations.</summary>
/// <param name="Id"><see cref="Product"/>.Id.</param>
/// <param name="Category"><see cref="Product.Category"/>.</param>
/// <param name="IsPantryStaple"><see cref="Product.IsPantryStaple"/>.</param>
/// <param name="Status"><see cref="Product.Status"/>.</param>
/// <param name="Names">One entry per existing <see cref="ProductTranslation"/> row.</param>
public sealed record CatalogueProductRow(
    Guid Id,
    ProductCategory Category,
    bool IsPantryStaple,
    ProductStatus Status,
    IReadOnlyList<CatalogueProductNameRow> Names)
{
    /// <summary><see cref="Product.DietTraits"/>. Defaults to none.</summary>
    public ProductDietTraits DietTraits { get; init; }

    /// <summary>
    /// True when <see cref="Product.DietStatus"/> is not <see cref="ClassificationStatus.Unclassified"/>, so
    /// <see cref="DietTraits"/> can be trusted. Defaults to false: a recipe requiring an unclassified product fits no
    /// trait-based diet (only Mediterranean, which is judged per recipe).
    /// </summary>
    public bool IsDietClassified { get; init; }

    /// <summary>
    /// <see cref="Product.Allergens"/>, <b>only when</b> <see cref="Product.AllergenStatus"/> is
    /// <see cref="ClassificationStatus.Confirmed"/>; otherwise <see cref="Allergen.None"/>. An AI draft
    /// (<see cref="ClassificationStatus.Suggested"/>) must never be projected here: everything in the index may reach
    /// users. Defaults to none.
    /// </summary>
    public Allergen Allergens { get; init; }

    /// <summary>
    /// True when <see cref="Product.AllergenStatus"/> is <see cref="ClassificationStatus.Confirmed"/> (a reviewer, or
    /// imported reviewed data, set <see cref="Allergens"/>; an empty set then means "contains none of the 14"). Defaults
    /// to false: unknown, never shown as absent.
    /// </summary>
    public bool IsAllergenConfirmed { get; init; }
}

/// <summary>A product's name and synonyms in one language.</summary>
/// <param name="Lang"><see cref="ProductTranslation.Lang"/>.</param>
/// <param name="Name"><see cref="ProductTranslation.Name"/>.</param>
/// <param name="Synonyms"><see cref="ProductTranslation.Synonyms"/> (never null; may be empty).</param>
/// <param name="Status"><see cref="ProductTranslation.Status"/>.</param>
public sealed record CatalogueProductNameRow(
    Language Lang,
    string Name,
    IReadOnlyList<string> Synonyms,
    TranslationStatus Status);

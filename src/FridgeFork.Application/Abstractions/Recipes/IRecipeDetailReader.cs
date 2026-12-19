using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Abstractions.Recipes;

/// <summary>
/// Loads one recipe for the recipe page. Implemented by domain-data (<c>Infrastructure/Persistence</c>), registered
/// <b>scoped</b> by <c>AddPersistence()</c>. Read-only (<c>AsNoTracking</c>), one round trip where practical
/// (split queries are fine).
/// <para>
/// The reader does <b>not</b> apply visibility rules: it returns the recipe whatever its <see cref="Visibility"/>
/// and translation statuses, and the handler decides (<c>RecipeVisibility</c>). It only selects the texts of the
/// requested language, so the response stays small.
/// </para>
/// <para>Soft-deleted recipes (<c>Recipe.DeletedAt</c> set) are treated as not existing: return null.</para>
/// </summary>
public interface IRecipeDetailReader
{
    /// <summary>
    /// Finds the recipe by its exact slug (slugs are stored lower-case; compare ordinally / with the binary
    /// collation). Returns null when no recipe has that slug.
    /// </summary>
    /// <param name="slug">The recipe slug, already validated as <c>[a-z0-9-]{1,100}</c>.</param>
    /// <param name="language">
    /// The language whose texts to load into <see cref="RecipeDetailRecord.Text"/>. When the recipe has no
    /// translation row in that language, <see cref="RecipeDetailRecord.Text"/> is null (statuses are still filled).
    /// </param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<RecipeDetailRecord?> GetBySlugAsync(string slug, Language language, CancellationToken cancellationToken);
}

/// <summary>A recipe with the texts of one language.</summary>
/// <param name="Id">Recipe id.</param>
/// <param name="Slug"><see cref="Recipe.Slug"/>.</param>
/// <param name="Origin"><see cref="Recipe.Origin"/>.</param>
/// <param name="Visibility"><see cref="Recipe.Visibility"/>.</param>
/// <param name="Course"><see cref="Recipe.Course"/>.</param>
/// <param name="Cuisine"><see cref="Recipe.Cuisine"/>.</param>
/// <param name="Minutes"><see cref="Recipe.Minutes"/>.</param>
/// <param name="PrepMinutes"><see cref="Recipe.PrepMinutes"/>.</param>
/// <param name="CookMinutes"><see cref="Recipe.CookMinutes"/>.</param>
/// <param name="Difficulty"><see cref="Recipe.Difficulty"/>.</param>
/// <param name="BaseServings"><see cref="Recipe.BaseServings"/>.</param>
/// <param name="ImageKey"><see cref="Recipe.ImageKey"/>.</param>
/// <param name="SourceUrl"><see cref="Recipe.SourceUrl"/>.</param>
/// <param name="Statuses">
/// The <see cref="RecipeTranslation.Status"/> of every translation row the recipe has, keyed by language
/// (a missing key means there is no row in that language).
/// </param>
/// <param name="UpdatedAt">
/// The latest <c>UpdatedAt</c> of the recipe and of its translation in the requested language (UTC).
/// </param>
/// <param name="Text">The requested language's texts, or null when the recipe has no translation in it.</param>
public sealed record RecipeDetailRecord(
    Guid Id,
    string Slug,
    Origin Origin,
    Visibility Visibility,
    Course? Course,
    string? Cuisine,
    int Minutes,
    int? PrepMinutes,
    int? CookMinutes,
    Difficulty? Difficulty,
    int BaseServings,
    string? ImageKey,
    string? SourceUrl,
    IReadOnlyDictionary<Language, TranslationStatus> Statuses,
    DateTime UpdatedAt,
    RecipeDetailText? Text)
{
    /// <summary><see cref="Recipe.ImageAttribution"/> (e.g. "FoodiesFeed"), or null. Set by the reader next to <c>ImageKey</c>.</summary>
    public string? ImageAttribution { get; init; }

    /// <summary><see cref="Recipe.ImageSourceUrl"/> (the photo's page), or null. Set by the reader next to <c>ImageKey</c>.</summary>
    public string? ImageSourceUrl { get; init; }

    /// <summary>
    /// <see cref="Recipe.AuthorId"/> as stored (set on User recipes; null on other origins and once the author's account
    /// was erased). Set whether or not the author's account is soft-deleted: the handler uses it for "is this the caller's
    /// own recipe".
    /// </summary>
    public Guid? AuthorId { get; init; }

    /// <summary>
    /// The byline: the author's <c>ApplicationUser.DisplayName</c>, projected inline in the same query, <b>only</b> when
    /// <c>Origin</c> = User, <c>AuthorId</c> is set, the account exists and is <b>not soft-deleted</b>
    /// (<c>AspNetUsers.DeletedAt</c> null) and the name is not blank; null otherwise. Never the e-mail.
    /// </summary>
    public string? AuthorName { get; init; }

    /// <summary>
    /// <see cref="Recipe.ContentSource"/>. Drives <c>isIndexable</c> on the recipe page (<c>RecipeIndexing</c>).
    /// Defaults to <see cref="ContentSource.Gotvach"/>, so a reader that does not project it yet fails closed (not
    /// indexable).
    /// </summary>
    public ContentSource ContentSource { get; init; }

    /// <summary>
    /// The recipe's stored <c>RecipeNutrition</c> row, projected in the same query (nutrition plan section 7.1: "the reader
    /// joins the one row"), with <see cref="RecipeNutritionRecord.FinalWeightGrams"/> from the recipe and
    /// <see cref="RecipeNutritionRecord.SourceCodes"/> as documented there; null when the recipe has no row. The reader
    /// projects it whatever the status or flags: the handler applies the display rules and the feature switch.
    /// Defaults to null, so a reader that does not project it yet shows no nutrition.
    /// </summary>
    public RecipeNutritionRecord? Nutrition { get; init; }
}

/// <summary>The texts of one language.</summary>
/// <param name="Lang">The language of every text below.</param>
/// <param name="Title"><see cref="RecipeTranslation.Title"/>.</param>
/// <param name="Description"><see cref="RecipeTranslation.Description"/>.</param>
/// <param name="Ingredients">Every ingredient line, ordered by <see cref="RecipeIngredient.Position"/>.</param>
/// <param name="Steps">Every step, ordered by <see cref="RecipeStep.Order"/>.</param>
public sealed record RecipeDetailText(
    Language Lang,
    string Title,
    string? Description,
    IReadOnlyList<RecipeDetailIngredient> Ingredients,
    IReadOnlyList<RecipeDetailStep> Steps);

/// <summary>One ingredient line in the requested language.</summary>
/// <param name="Position"><see cref="RecipeIngredient.Position"/> (from 1).</param>
/// <param name="ProductId"><see cref="RecipeIngredient.ProductId"/>.</param>
/// <param name="ProductName">
/// The product's <see cref="ProductTranslation.Name"/> in the requested language, whatever its status; the
/// Bulgarian name when the product has no row in that language.
/// </param>
/// <param name="Category"><see cref="Product.Category"/>.</param>
/// <param name="IsPantryStaple"><see cref="Product.IsPantryStaple"/>.</param>
/// <param name="Quantity"><see cref="RecipeIngredient.Quantity"/>, unscaled.</param>
/// <param name="IsOptional"><see cref="RecipeIngredient.IsOptional"/>.</param>
/// <param name="Note">
/// <see cref="RecipeIngredientTranslation.Note"/> in the requested language, or null when the line has no note row
/// in that language.
/// </param>
public sealed record RecipeDetailIngredient(
    int Position,
    Guid ProductId,
    string ProductName,
    ProductCategory Category,
    bool IsPantryStaple,
    Quantity Quantity,
    bool IsOptional,
    string? Note);

/// <summary>One numbered step in the requested language.</summary>
/// <param name="Order"><see cref="RecipeStep.Order"/> (from 1).</param>
/// <param name="Text"><see cref="RecipeStepTranslation.Text"/> in the requested language (empty when missing).</param>
public sealed record RecipeDetailStep(int Order, string Text);

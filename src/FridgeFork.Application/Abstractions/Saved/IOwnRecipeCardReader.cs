using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Abstractions.Saved;

/// <summary>
/// Card data for the caller's <b>own approved</b> recipes, so My Kitchen (dashboard, cookbooks, custom menus, planner)
/// and the shopping list can show and accept them even when they are not in the in-memory catalogue index (a Private recipe never is).
/// Implemented by domain-data (<c>Infrastructure/Persistence/Stores/OwnRecipeCardReader</c>), registered <b>scoped</b> by
/// <c>AddPersistence()</c>. Read-only (<c>AsNoTracking</c>), never EF types.
/// </summary>
public interface IOwnRecipeCardReader
{
    /// <summary>
    /// The recipes among <paramref name="recipeIds"/> that are <paramref name="authorId"/>'s own and approved:
    /// <c>Origin</c> = User, <c>AuthorId</c> = <paramref name="authorId"/>, <c>DeletedAt</c> null and <c>Visibility</c>
    /// Public or Private. Ids that do not qualify (unknown, another author's, Pending, Rejected, deleted) are simply left
    /// out, so a foreign id looks like an unknown one. Order is not significant. An empty <paramref name="recipeIds"/>
    /// returns an empty list without a query. One round trip for the recipes (plus at most one for the titles and one for
    /// the ingredient counts; no N+1); the caller sends at most a few hundred ids.
    /// </summary>
    /// <param name="authorId">The caller (from the access token).</param>
    /// <param name="recipeIds">The recipe ids to look up.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyList<OwnRecipeCard>> GetApprovedAsync(
        Guid authorId,
        IReadOnlyCollection<Guid> recipeIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// The ingredient lines of the recipes among <paramref name="recipeIds"/> that are <paramref name="authorId"/>'s own
    /// and approved, for the shopping list (adding from the recipe page and from the meal planner) when a recipe is not
    /// in the catalogue index. The same filter as <see cref="GetApprovedAsync"/>: <c>Origin</c> = User,
    /// <c>AuthorId</c> = <paramref name="authorId"/>, <c>DeletedAt</c> null and <c>Visibility</c> Public or Private; any
    /// other id (unknown, another author's, Pending, Rejected, deleted) is simply left out.
    /// <list type="bullet">
    /// <item>One entry per qualifying recipe (order not significant), with <c>Recipe.BaseServings</c> and <b>every</b>
    /// <c>RecipeIngredient</c> row of that recipe, optional lines included (<see cref="RecipeIngredientLineRow.IsOptional"/>
    /// says which), ordered by <c>Position</c>. A recipe without ingredient rows is returned with an empty
    /// <see cref="OwnRecipeIngredients.Lines"/>.</item>
    /// <item>Quantities are the stored ones (at the recipe's base servings), unscaled: map <c>RecipeIngredient.Quantity</c>
    /// exactly like <c>IRecipeIngredientReader.ReadLinesAsync</c> does.</item>
    /// <item>An empty <paramref name="recipeIds"/> returns an empty list <b>without a query</b>. Duplicated ids are
    /// tolerated (each recipe returned once). Read-only (<c>AsNoTracking</c>), parameterized (<c>Contains</c>); at most two
    /// round trips (recipes, then their lines), never one per recipe. The caller sends at most a few hundred ids.</item>
    /// </list>
    /// </summary>
    /// <param name="authorId">The caller (from the access token).</param>
    /// <param name="recipeIds">The recipe ids to look up (ids the catalogue index does not hold).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyList<OwnRecipeIngredients>> GetIngredientsAsync(
        Guid authorId,
        IReadOnlyCollection<Guid> recipeIds,
        CancellationToken cancellationToken);
}

/// <summary>An own approved recipe's ingredient lines (see <see cref="IOwnRecipeCardReader.GetIngredientsAsync"/>).</summary>
/// <param name="Id"><c>Recipe.Id</c>.</param>
/// <param name="BaseServings"><c>Recipe.BaseServings</c>.</param>
/// <param name="Lines">
/// Every ingredient row of the recipe (optional ones included), ordered by <c>Position</c>; each row's
/// <see cref="RecipeIngredientLineRow.RecipeId"/> equals <paramref name="Id"/>.
/// </param>
public sealed record OwnRecipeIngredients(Guid Id, int BaseServings, IReadOnlyList<RecipeIngredientLineRow> Lines);

/// <summary>An own approved recipe, with what a recipe card needs.</summary>
/// <param name="Id"><c>Recipe.Id</c>.</param>
/// <param name="Slug"><c>Recipe.Slug</c>.</param>
/// <param name="Visibility"><c>Recipe.Visibility</c>: Public or Private.</param>
/// <param name="Course"><c>Recipe.Course</c>.</param>
/// <param name="Cuisine"><c>Recipe.Cuisine</c>.</param>
/// <param name="Minutes"><c>Recipe.Minutes</c>.</param>
/// <param name="Difficulty"><c>Recipe.Difficulty</c>.</param>
/// <param name="BaseServings"><c>Recipe.BaseServings</c>.</param>
/// <param name="ImageKey"><c>Recipe.ImageKey</c>, or null.</param>
/// <param name="RequiredCount">The number of distinct products of the recipe's <b>non-optional</b> ingredient lines.</param>
/// <param name="Titles">
/// Every translation row (language, title, status), whatever its status; the application picks the served language
/// (rule 7: Source, Reviewed and Machine are shown on a User recipe).
/// </param>
public sealed record OwnRecipeCard(
    Guid Id,
    string Slug,
    Visibility Visibility,
    Course? Course,
    string? Cuisine,
    int Minutes,
    Difficulty? Difficulty,
    int BaseServings,
    string? ImageKey,
    int RequiredCount,
    IReadOnlyList<OwnRecipeTitle> Titles);

/// <summary>One translation row's title.</summary>
/// <param name="Lang">The language.</param>
/// <param name="Title"><c>RecipeTranslation.Title</c>.</param>
/// <param name="Status"><c>RecipeTranslation.Status</c>.</param>
public sealed record OwnRecipeTitle(Language Lang, string Title, TranslationStatus Status);

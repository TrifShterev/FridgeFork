using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Abstractions.Saved;

/// <summary>
/// Card data for the approved user recipes a signed-in viewer may use outside the in-memory catalogue index (a Private
/// recipe never is in it), so My Kitchen (dashboard, cookbooks, custom menus, planner) and the shopping list can show
/// and accept them. Implemented by domain-data (<c>Infrastructure/Persistence/Stores/OwnRecipeCardReader</c>), registered
/// <b>scoped</b> by <c>AddPersistence()</c>. Read-only (<c>AsNoTracking</c>), never EF types.
/// <para>
/// <b>Qualifying recipes</b> (both methods use the same filter): <c>Origin</c> = User, <c>DeletedAt</c> null, and
/// either
/// </para>
/// <list type="bullet">
/// <item><b>own</b>: <c>AuthorId</c> = the viewer and <c>Visibility</c> Public or Private
/// (<see cref="OwnRecipeCard.IsOwn"/> = true); or</item>
/// <item><b>company-shared</b>: <c>Visibility</c> = <b>Private</b> (never Public, Pending or Rejected), <c>AuthorId</c>
/// another account that is <b>not soft-deleted</b>, and the author's <c>OrganizationId</c> equals the viewer's (both
/// non-null; the organization's active state does not matter) (<see cref="OwnRecipeCard.IsOwn"/> = false).</item>
/// </list>
/// <para>
/// Every other id (unknown, an outsider's, a colleague's Public, Pending or Rejected recipe, a deleted one, a deleted
/// colleague's) is simply left out, so a foreign id looks like an unknown one. A viewer without an organization gets
/// only their own recipes. Callers that must tell the two kinds apart (the self-rating block, the saves-cap exemption)
/// use <see cref="OwnRecipeCard.IsOwn"/>.
/// </para>
/// </summary>
public interface IOwnRecipeCardReader
{
    /// <summary>
    /// The qualifying recipes among <paramref name="recipeIds"/> for <paramref name="viewerId"/> (see the filter above), each with
    /// <see cref="OwnRecipeCard.IsOwn"/> set. Order is not significant. An empty <paramref name="recipeIds"/> returns an
    /// empty list without a query. At most one round trip for the viewer's organization and one for the recipes (titles
    /// and ingredient counts in the same projection, or at most one more query each; no N+1); the caller sends at most a
    /// few hundred ids.
    /// </summary>
    /// <param name="viewerId">The caller (from the access token).</param>
    /// <param name="recipeIds">The recipe ids to look up.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyList<OwnRecipeCard>> GetApprovedAsync(
        Guid viewerId,
        IReadOnlyCollection<Guid> recipeIds,
        CancellationToken cancellationToken);

    /// <summary>
    /// The ingredient lines of the qualifying recipes among <paramref name="recipeIds"/> (the same filter as
    /// <see cref="GetApprovedAsync"/>: own approved recipes and company-shared ones), for the shopping list (adding from
    /// the recipe page and from the meal planner) when a recipe is not in the catalogue index. Any other id is simply
    /// left out.
    /// <list type="bullet">
    /// <item>One entry per qualifying recipe (order not significant), with <c>Recipe.BaseServings</c> and <b>every</b>
    /// <c>RecipeIngredient</c> row of that recipe, optional lines included (<see cref="RecipeIngredientLineRow.IsOptional"/>
    /// says which), ordered by <c>Position</c>. A recipe without ingredient rows is returned with an empty
    /// <see cref="OwnRecipeIngredients.Lines"/>.</item>
    /// <item>Quantities are the stored ones (at the recipe's base servings), unscaled: map <c>RecipeIngredient.Quantity</c>
    /// exactly like <c>IRecipeIngredientReader.ReadLinesAsync</c> does.</item>
    /// <item>An empty <paramref name="recipeIds"/> returns an empty list <b>without a query</b>. Duplicated ids are
    /// tolerated (each recipe returned once). Read-only (<c>AsNoTracking</c>), parameterized (<c>Contains</c>); at most
    /// three round trips (the viewer's organization, the recipes, then their lines), never one per recipe. The caller
    /// sends at most a few hundred ids.</item>
    /// </list>
    /// </summary>
    /// <param name="viewerId">The caller (from the access token).</param>
    /// <param name="recipeIds">The recipe ids to look up (ids the catalogue index does not hold).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyList<OwnRecipeIngredients>> GetIngredientsAsync(
        Guid viewerId,
        IReadOnlyCollection<Guid> recipeIds,
        CancellationToken cancellationToken);
}

/// <summary>A qualifying recipe's ingredient lines (see <see cref="IOwnRecipeCardReader.GetIngredientsAsync"/>).</summary>
/// <param name="Id"><c>Recipe.Id</c>.</param>
/// <param name="BaseServings"><c>Recipe.BaseServings</c>.</param>
/// <param name="Lines">
/// Every ingredient row of the recipe (optional ones included), ordered by <c>Position</c>; each row's
/// <see cref="RecipeIngredientLineRow.RecipeId"/> equals <paramref name="Id"/>.
/// </param>
public sealed record OwnRecipeIngredients(Guid Id, int BaseServings, IReadOnlyList<RecipeIngredientLineRow> Lines);

/// <summary>A qualifying approved recipe (own or company-shared), with what a recipe card needs.</summary>
/// <param name="Id"><c>Recipe.Id</c>.</param>
/// <param name="Slug"><c>Recipe.Slug</c>.</param>
/// <param name="Visibility"><c>Recipe.Visibility</c>: Public or Private (always Private when <paramref name="IsOwn"/> is false).</param>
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
/// <param name="IsOwn">
/// True when the viewer wrote the recipe; false for a colleague's company-shared Private recipe. Defaults to true, so
/// existing callers and fakes that build own cards need no change.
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
    IReadOnlyList<OwnRecipeTitle> Titles,
    bool IsOwn = true);

/// <summary>One translation row's title.</summary>
/// <param name="Lang">The language.</param>
/// <param name="Title"><c>RecipeTranslation.Title</c>.</param>
/// <param name="Status"><c>RecipeTranslation.Status</c>.</param>
public sealed record OwnRecipeTitle(Language Lang, string Title, TranslationStatus Status);

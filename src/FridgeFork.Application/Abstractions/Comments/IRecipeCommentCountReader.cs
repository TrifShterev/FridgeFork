namespace FridgeFork.Application.Abstractions.Comments;

/// <summary>
/// Public comment counts per recipe, for the in-memory <c>RecipeCommentCountCache</c> (recipe cards and the recipe page
/// show "N comments" without a query per card, AGENTS.md rule 6). Implemented by domain-data in
/// <c>Infrastructure/Persistence/Stores</c> and registered <b>scoped</b> by <c>AddPersistence()</c>; until it is
/// registered, the API's start-up warm-up logs a warning once and every count stays 0.
/// <para>
/// A comment counts when it is <b>not removed</b> (<c>DeletedAt IS NULL AND HiddenAt IS NULL</c>, the public view's
/// rule), top-level and replies alike, and its recipe exists and is not soft-deleted (<c>Recipe.DeletedAt IS NULL</c>).
/// The author's account state does not matter (an erased author's comment still shows, without a name). Read-only
/// (<c>AsNoTracking</c>); no visibility filter on the recipe (the application shows counts for listed recipes only).
/// </para>
/// </summary>
public interface IRecipeCommentCountReader
{
    /// <summary>
    /// The count of every recipe with at least one counted comment, keyed by recipe id; recipes without one are absent.
    /// One grouped query (<c>GROUP BY RecipeId</c>, index <c>(RecipeId, ThreadId, CreatedAt)</c>), used once after start-up
    /// and after rare changes that touch many recipes (<c>RecipeTotalsReloader</c>); never on a timer or per page view.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, int>> GetAllCountsAsync(CancellationToken cancellationToken);

    /// <summary>The count of one recipe (0 when none, or the recipe does not exist). One aggregate query.</summary>
    Task<int> GetCountAsync(Guid recipeId, CancellationToken cancellationToken);
}

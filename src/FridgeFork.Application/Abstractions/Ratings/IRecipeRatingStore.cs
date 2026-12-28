namespace FridgeFork.Application.Abstractions.Ratings;

/// <summary>
/// Recipe ratings ("Fork-o-meter"): one <c>RecipeRating</c> row per user and recipe (key <c>UserId</c> + <c>RecipeId</c>),
/// <c>Stars</c> 1–5. Implemented by domain-data in <c>Infrastructure/Persistence/Stores</c>, registered <b>scoped</b> by
/// <c>AddPersistence()</c>.
/// <para>
/// Every write takes the voter's <c>userId</c>, which handlers take from the access token (<c>ICurrentUser</c>), never
/// from the URL or body: an implementation scopes every per-user read and write to that user. Each write commits on its
/// own (its own unit of work). The callers have already checked that the recipe is listed (<c>CatalogueIndex</c>) and is
/// not the voter's own; a foreign-key violation that still happens (recipe or account hard-deleted meanwhile) is thrown as
/// <see cref="Persistence.EntityNotFoundException"/>, never as an EF Core or SqlClient exception.
/// </para>
/// <para>
/// <b>Totals</b> (<see cref="GetTotalsAsync"/>, <see cref="GetAllTotalsAsync"/>) count only votes of accounts that are not
/// soft-deleted (<c>AspNetUsers.DeletedAt IS NULL</c>); a permanent erase removes the rows (cascade). Totals are read-only
/// (<c>AsNoTracking</c>) and never filter on the recipe's visibility: the application shows them for listed recipes only.
/// </para>
/// </summary>
public interface IRecipeRatingStore
{
    /// <summary>
    /// Sets the user's vote on a recipe: updates <c>Stars</c> and <c>UpdatedAt</c> of the existing row, or inserts a row
    /// with <c>CreatedAt</c> = <c>UpdatedAt</c> = <paramref name="nowUtc"/>. No MERGE: update first, insert when no row was
    /// updated; when two concurrent votes of the same user race and the insert hits a primary-key violation, retry it as an
    /// update (last write wins, never an error, never two rows).
    /// </summary>
    /// <param name="userId">The voter (from the access token).</param>
    /// <param name="recipeId">The recipe.</param>
    /// <param name="stars">1..5 (already validated; the table's check constraint enforces it too).</param>
    /// <param name="nowUtc">The request's "now" (UTC).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task UpsertAsync(Guid userId, Guid recipeId, byte stars, DateTime nowUtc, CancellationToken cancellationToken);

    /// <summary>Removes the user's vote on a recipe. Idempotent: false when there was none.</summary>
    Task<bool> DeleteAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken);

    /// <summary>The user's own vote on a recipe (1..5), or null when they have not voted. Read-only.</summary>
    Task<byte?> GetMineAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken);

    /// <summary>
    /// The sum of <c>Stars</c> and the number of votes on one recipe, over votes of accounts that are not soft-deleted
    /// (<c>AspNetUsers.DeletedAt IS NULL</c>). (0, 0) when there are none. One aggregate query.
    /// </summary>
    Task<RatingTotals> GetTotalsAsync(Guid recipeId, CancellationToken cancellationToken);

    /// <summary>
    /// The totals of every recipe with at least one counted vote (same filter as <see cref="GetTotalsAsync"/>), keyed by
    /// recipe id; recipes without counted votes are absent. One grouped query (<c>GROUP BY RecipeId</c>), used to load the
    /// in-memory rating cache once after start-up and again after rare changes that touch many recipes
    /// (<c>RecipeTotalsReloader</c>); never on a timer or per page view.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, RatingTotals>> GetAllTotalsAsync(CancellationToken cancellationToken);
}

/// <summary>The votes counted for one recipe.</summary>
/// <param name="Sum">The sum of their stars.</param>
/// <param name="Count">How many votes.</param>
public readonly record struct RatingTotals(int Sum, int Count)
{
    /// <summary>No votes.</summary>
    public static RatingTotals None => default;
}

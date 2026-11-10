using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Abstractions.RecipeImages;

/// <summary>
/// The work list of the recipe-photo backfill (port; defined here, implemented by domain-data in
/// <c>Infrastructure/Persistence</c> as a scoped store). "Missing photo" means <c>Recipe.ImageKey IS NULL</c>. Every method
/// is one short unit of work; the caller resolves the port in its own scope and never holds it across batches.
/// </summary>
public interface IRecipeImageQueue
{
    /// <summary>
    /// Up to <paramref name="take"/> recipes that still need a photo: <c>ImageKey</c> is null, the recipe is not deleted, and
    /// either <c>ImageSearchStatus</c> is <c>NotSearched</c>, or it is <c>NoMatch</c> / <c>Failed</c> and
    /// <c>ImageSearchedAt</c> is before <paramref name="retryBefore"/>. Stable order (so a repeated call returns the same
    /// recipes while they stay pending). <c>TitleEn</c> is the recipe's English title in any translation status (used only
    /// for matching, never shown); a recipe without an English title is not returned.
    /// </summary>
    Task<IReadOnlyList<PendingRecipeImage>> GetPendingAsync(int take, DateTimeOffset retryBefore, CancellationToken cancellationToken);

    /// <summary>
    /// Stores the photo on the recipe: <c>ImageKey</c> = <paramref name="imageKey"/>, <c>ImageAttribution</c>,
    /// <c>ImageSourceUrl</c>, <c>ImageSearchStatus</c> = Matched, <c>ImageSearchedAt</c> = <paramref name="at"/>. Returns the
    /// previous <c>ImageKey</c> (or null) so the caller can delete that file after this update. A recipe that no longer
    /// exists is not an error (returns null).
    /// </summary>
    Task<string?> SetImageAsync(
        Guid recipeId,
        string imageKey,
        string attribution,
        string sourceUrl,
        DateTimeOffset at,
        CancellationToken cancellationToken);

    /// <summary>
    /// Records a search that found no photo (<c>NoMatch</c>) or failed (<c>Failed</c>): sets <c>ImageSearchStatus</c> and
    /// <c>ImageSearchedAt</c> = <paramref name="at"/>; <c>ImageKey</c> stays null. A missing recipe is not an error.
    /// </summary>
    Task MarkAsync(Guid recipeId, RecipeImageSearchStatus status, DateTimeOffset at, CancellationToken cancellationToken);
}

/// <summary>A recipe that needs a photo.</summary>
/// <param name="RecipeId">Recipe id.</param>
/// <param name="TitleEn">The English title, for matching.</param>
/// <param name="Course">The course, or null when unclassified (a matching hint).</param>
public sealed record PendingRecipeImage(Guid RecipeId, string TitleEn, Course? Course);

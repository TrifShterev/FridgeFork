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
    /// <c>ImageSourceUrl</c>, <c>ImageSearchStatus</c> = Matched, <c>ImageSearchedAt</c> = <paramref name="at"/>. Returns a
    /// <see cref="RecipeImageSwap"/>:
    /// <list type="bullet">
    /// <item>Applied: <see cref="RecipeImageSwap.Previous"/> is the replaced <c>ImageKey</c> (or null), so the caller can
    /// delete that file after this update.</item>
    /// <item>Not applied (nothing written, <see cref="RecipeImageSwap.Previous"/> null): the recipe no longer exists or is
    /// soft-deleted, or its <c>ImageSearchStatus</c> is <c>Uploaded</c> (<c>RecipeImageSearchStatus.Uploaded = 4</c>: a photo
    /// an admin uploaded, which the worker never overwrites). The guard is part of the compare-and-swap's <c>WHERE</c>, so an
    /// admin upload that lands while the worker holds the recipe still wins; a swap lost to it is not retried. The caller
    /// then deletes its own new file.</item>
    /// </list>
    /// </summary>
    Task<RecipeImageSwap> SetImageAsync(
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

/// <summary>The result of <see cref="IRecipeImageQueue.SetImageAsync"/>.</summary>
/// <param name="Applied">True when the photo was set on the recipe; false when the recipe is gone or has an admin-uploaded photo.</param>
/// <param name="Previous">The <c>ImageKey</c> the swap replaced (null when there was none, or when not applied).</param>
public sealed record RecipeImageSwap(bool Applied, string? Previous)
{
    /// <summary>The swap was not applied; nothing was written.</summary>
    public static RecipeImageSwap NotApplied { get; } = new(false, null);

    /// <summary>The swap was applied and replaced <paramref name="previous"/> (or nothing).</summary>
    public static RecipeImageSwap AppliedOver(string? previous) => new(true, previous);
}

/// <summary>A recipe that needs a photo.</summary>
/// <param name="RecipeId">Recipe id.</param>
/// <param name="TitleEn">The English title, for matching.</param>
/// <param name="Course">The course, or null when unclassified (a matching hint).</param>
public sealed record PendingRecipeImage(Guid RecipeId, string TitleEn, Course? Course);

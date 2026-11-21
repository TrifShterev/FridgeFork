using FridgeFork.Application.Abstractions.RecipeImages;
using FridgeFork.Application.Abstractions.Storage;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Recipes;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.RecipeImages;

/// <summary>The input of <see cref="BackfillRecipeImageHandler"/>: one recipe and the photo chosen for it.</summary>
/// <param name="RecipeId">The recipe.</param>
/// <param name="Photo">The chosen photo, or null when no photo fits (the recipe is marked NoMatch).</param>
public sealed record BackfillRecipeImageCommand(Guid RecipeId, StockPhoto? Photo);

/// <summary>How a recipe's photo search ended.</summary>
public enum BackfillOutcome
{
    /// <summary>The photo was stored and set on the recipe.</summary>
    Matched = 0,

    /// <summary>No photo fits; the recipe was marked NoMatch.</summary>
    NoMatch = 1,

    /// <summary>The download, decoding, storing or saving failed; the recipe was marked Failed (when the database allowed it).</summary>
    Failed = 2,

    /// <summary>
    /// A photo was fetched, but the recipe got an admin-uploaded photo meanwhile (or was deleted): the swap was not applied,
    /// the new file was deleted and the recipe was not marked. It is no longer pending.
    /// </summary>
    Skipped = 3,
}

/// <summary>
/// Use case: give one recipe its photo. Download (bounded) → re-encode to a 1200 px WebP without metadata → store under a
/// new random key (<see cref="MediaKeys.NewRecipeKey"/>; keys are never reused because <c>/media</c> is served
/// <c>immutable</c>) → set it on the recipe → delete the previous file, but only after the database update. No photo →
/// NoMatch. A swap the queue refuses (the recipe has an admin-uploaded photo, status <c>Uploaded</c>, or is gone) →
/// Skipped: the new file is deleted and the recipe is not marked. Any failure → Failed, logged, never thrown: the worker goes on with the next recipe. Only cancellation escapes,
/// and a <see cref="PhotoSourceThrottledException"/> from the download of a search source's photo (slug prefixed with a
/// <see cref="PhotoSearchSourceNames"/> name): the recipe is then not marked, so the worker can pause the source and leave
/// the recipe undecided. A throttled FoodiesFeed download is Failed, as before.
/// Scoped: it uses the scoped <see cref="IRecipeImageQueue"/>.
/// </summary>
public sealed partial class BackfillRecipeImageHandler(
    IRecipeImageQueue queue,
    IPhotoDownloader downloader,
    IImageProcessor processor,
    IImageStore store,
    RecipeImageOptions options,
    TimeProvider clock,
    ILogger<BackfillRecipeImageHandler> logger)
{
    /// <summary>The default credit (a FoodiesFeed photo); the stored credit is the photo's own <see cref="StockPhoto.Attribution"/>.</summary>
    public const string Attribution = StockPhotoAttribution.FoodiesFeed;

    public async Task<BackfillOutcome> HandleAsync(BackfillRecipeImageCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.Photo is null)
        {
            await TryMarkAsync(command.RecipeId, RecipeImageSearchStatus.NoMatch, cancellationToken);
            LogNoMatch(logger, command.RecipeId);
            return BackfillOutcome.NoMatch;
        }

        var photo = command.Photo;
        string? newKey = null;
        var saved = false;
        try
        {
            await using var download = await downloader.DownloadAsync(photo.ImageUrl, options.FoodiesFeed.MaxImageBytes, cancellationToken);
            var processed = await processor.ProcessRecipePhotoAsync(download, cancellationToken);
            if (processed.Content is null || processed.Rejection is not null)
            {
                throw new InvalidDataException($"The photo was refused by the image processor: {processed.Rejection}.");
            }

            newKey = MediaKeys.NewRecipeKey(processed.Extension ?? "webp");
            await store.PutAsync(newKey, processed.Content, processed.ContentType ?? "image/webp", cancellationToken);

            var swap = await queue.SetImageAsync(
                command.RecipeId, newKey, StockPhotoAttribution.ForStorage(photo.Attribution), photo.PageUrl.AbsoluteUri, clock.GetUtcNow(), cancellationToken);
            if (!swap.Applied)
            {
                // An admin uploaded a photo while this one was fetched (or the recipe is gone): the admin's photo wins.
                // Our file was never attached; remove it and leave the recipe's status alone.
                await TryDeleteAsync(newKey);
                LogSkipped(logger, command.RecipeId, photo.Slug);
                return BackfillOutcome.Skipped;
            }

            saved = true;
            LogMatched(logger, command.RecipeId, photo.Slug);

            await TryDeletePreviousAsync(swap.Previous, newKey, cancellationToken);
            return BackfillOutcome.Matched;
        }
        catch (OperationCanceledException)
        {
            if (!saved && newKey is not null)
            {
                await TryDeleteAsync(newKey);
            }

            throw;
        }
        catch (PhotoSourceThrottledException ex) when (PhotoSearchSourceNames.OfSlug(photo.Slug) is not null)
        {
            // A search source's image host said "slow down": not this recipe's fault. It stays undecided (no mark) and the
            // worker pauses that source.
            LogThrottled(logger, command.RecipeId, photo.Slug, ex.RetryAfter.TotalSeconds);
            if (!saved && newKey is not null)
            {
                await TryDeleteAsync(newKey);
            }

            throw;
        }
#pragma warning disable CA1031 // One recipe's failure must never stop the worker; it is logged and the recipe marked Failed.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFailed(logger, ex, command.RecipeId, photo.Slug);
            if (!saved && newKey is not null)
            {
                await TryDeleteAsync(newKey);
            }

            await TryMarkAsync(command.RecipeId, RecipeImageSearchStatus.Failed, cancellationToken);
            return BackfillOutcome.Failed;
        }
    }

    private async Task TryMarkAsync(Guid recipeId, RecipeImageSearchStatus status, CancellationToken cancellationToken)
    {
        try
        {
            await queue.MarkAsync(recipeId, status, clock.GetUtcNow(), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // Marking is best effort: the recipe is simply searched again later.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogMarkFailed(logger, ex, recipeId, status);
        }
    }

    private async Task TryDeletePreviousAsync(string? previous, string newKey, CancellationToken cancellationToken)
    {
        if (previous is null || string.Equals(previous, newKey, StringComparison.Ordinal) || !MediaKeys.IsValid(previous))
        {
            return;
        }

        try
        {
            await store.DeleteAsync(previous, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // A leftover file is harmless; it is logged.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogDeleteFailed(logger, ex, previous);
        }
    }

    /// <summary>Removes a stored file that was never attached to a recipe (best effort, not cancellable: it is cleanup).</summary>
    private async Task TryDeleteAsync(string key)
    {
        try
        {
            await store.DeleteAsync(key, CancellationToken.None);
        }
#pragma warning disable CA1031 // A leftover file is harmless; it is logged.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogDeleteFailed(logger, ex, key);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Recipe {RecipeId}: photo {Slug} stored (Matched)")]
    private static partial void LogMatched(ILogger logger, Guid recipeId, string slug);

    [LoggerMessage(Level = LogLevel.Information, Message = "Recipe {RecipeId}: photo {Slug} not set, the recipe has an admin-uploaded photo or is gone (Skipped)")]
    private static partial void LogSkipped(ILogger logger, Guid recipeId, string slug);

    [LoggerMessage(Level = LogLevel.Information, Message = "Recipe {RecipeId}: no fitting photo (NoMatch)")]
    private static partial void LogNoMatch(ILogger logger, Guid recipeId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recipe {RecipeId}: the image host of photo {Slug} is throttled ({Seconds:F0} s); the recipe stays undecided")]
    private static partial void LogThrottled(ILogger logger, Guid recipeId, string slug, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recipe {RecipeId}: storing photo {Slug} failed (Failed)")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid recipeId, string slug);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recipe {RecipeId}: could not mark the search as {Status}")]
    private static partial void LogMarkFailed(ILogger logger, Exception exception, Guid recipeId, RecipeImageSearchStatus status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not delete the stored image {Key}")]
    private static partial void LogDeleteFailed(ILogger logger, Exception exception, string key);
}

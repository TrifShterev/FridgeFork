using FluentValidation;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Storage;
using FridgeFork.Application.Common;
using FridgeFork.Application.RecipeImages;
using FridgeFork.Application.Users;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Admin.Recipes;

/// <summary>
/// An admin photo upload for a recipe (<c>PUT /api/v1/admin/recipes/{id}/photo</c>, <c>multipart/form-data</c>).
/// </summary>
/// <param name="RecipeId">Recipe id (route).</param>
/// <param name="IfMatch">The raw <c>If-Match</c> header (the recipe <c>etag</c>): missing → 428, stale or malformed → 412.</param>
/// <param name="Content">The uploaded file (form field <c>file</c>).</param>
/// <param name="Length">The file's length in bytes (0 = no or empty file → 400; over 5 MB → 413).</param>
/// <param name="Credit">
/// Optional credit name (form field <c>credit</c>): trimmed, blank = none, at most
/// <see cref="UploadAdminRecipePhotoCommandValidator.MaxCreditLength"/> characters, one line of plain text.
/// </param>
/// <param name="CreditUrl">
/// Optional credit link (form field <c>creditUrl</c>): trimmed, blank = none, an absolute https URL of at most
/// <see cref="UploadAdminRecipePhotoCommandValidator.MaxCreditUrlLength"/> characters. Needs <paramref name="Credit"/>.
/// </param>
public sealed record UploadAdminRecipePhotoCommand(
    Guid RecipeId,
    string? IfMatch,
    Stream Content,
    long Length,
    string? Credit,
    string? CreditUrl)
{
    /// <summary>The credit name to store: trimmed and white space collapsed, or null when blank.</summary>
    public string? NormalizedCredit
    {
        get
        {
            var clean = StockPhotoAttribution.Clean(Credit);
            return clean.Length == 0 ? null : clean;
        }
    }

    /// <summary>The credit link to store: trimmed, or null when blank.</summary>
    public string? NormalizedCreditUrl => string.IsNullOrWhiteSpace(CreditUrl) ? null : CreditUrl.Trim();
}

/// <summary>
/// Rules for <see cref="UploadAdminRecipePhotoCommand"/>: a non-empty file (the size limit answers 413, the type 415); an
/// optional credit name (one line, at most 50 characters after trimming); an optional https credit link (at most 400
/// characters) that is only accepted together with a name.
/// </summary>
public sealed class UploadAdminRecipePhotoCommandValidator : AbstractValidator<UploadAdminRecipePhotoCommand>
{
    /// <summary>The credit name's limit (the <c>Recipe.ImageAttribution</c> column).</summary>
    public const int MaxCreditLength = StockPhotoAttribution.MaxLength;

    /// <summary>The credit link's limit.</summary>
    public const int MaxCreditUrlLength = 400;

    public UploadAdminRecipePhotoCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
        RuleFor(c => c.Content).NotNull().OverridePropertyName("file");
        RuleFor(c => c.Length).GreaterThan(0).WithMessage("'file' is empty.").OverridePropertyName("file");

        RuleFor(c => (string?)c.Credit!.Trim())
            .MaximumLength(MaxCreditLength)
            .PlainTextLine()
            .When(c => !string.IsNullOrWhiteSpace(c.Credit))
            .OverridePropertyName("credit");

        RuleFor(c => (string?)c.CreditUrl!.Trim())
            .MaximumLength(MaxCreditUrlLength)
            .Must(BeHttpsUrl).WithMessage("'creditUrl' must be an absolute https URL.")
            .When(c => !string.IsNullOrWhiteSpace(c.CreditUrl))
            .OverridePropertyName("creditUrl");

        RuleFor(c => c.CreditUrl)
            .Must((command, _) => !string.IsNullOrWhiteSpace(command.Credit))
            .When(c => !string.IsNullOrWhiteSpace(c.CreditUrl))
            .WithMessage("A credit link needs a credit name.")
            .OverridePropertyName("creditUrl");
    }

    private static bool BeHttpsUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && !string.IsNullOrEmpty(uri.Host)
        && string.IsNullOrEmpty(uri.UserInfo);
}

/// <summary>
/// Use case: an admin (Admin or SuperAdmin with TOTP) sets or replaces any recipe's photo (catalogue, web or user recipe;
/// soft-deleted ones: 409 <c>recipe-deleted</c>), with <c>If-Match</c> on the recipe <c>etag</c>. The file is checked by
/// its signature (JPEG, PNG or WebP; 415 <c>unsupported-image</c> / <c>invalid-image</c>), at most 5 MB (413
/// <c>image-too-large</c>), re-encoded (EXIF/GPS stripped, longest edge 1,200 px, WebP) and stored under a new random key.
/// The recipe then points at it with status <c>Uploaded</c> (the stock-photo worker never replaces it) and the optional
/// credit; audited <c>recipes.photo.set</c>. Any failure after the file was stored deletes it again; after the commit the
/// previous file is deleted (best effort) and the catalogue index refreshed. Returns the recipe.
/// </summary>
public sealed class UploadAdminRecipePhotoHandler(
    IImageProcessor processor,
    IImageStore images,
    IAdminRecipeEditor editor,
    IAdminRecipeStore store,
    CatalogueIndexUpdater index,
    ICurrentUser caller,
    ILogger<UploadAdminRecipePhotoHandler> logger)
{
    public async Task<AdminRecipeResponse> HandleAsync(UploadAdminRecipePhotoCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var expected = AdminRecipeWrites.RequireVersion(command.IfMatch);
        if (command.Length > ImageLimits.MaxUploadBytes)
        {
            throw new ImageRejectedException(ImageRejection.TooLarge);
        }

        // Fail fast before any image work; the editor checks all of this again inside its transaction.
        var record = await store.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        if (record.DeletedAt is not null)
        {
            throw new StateConflictException("recipe-deleted", "Restore the recipe before changing its photo.");
        }

        if (!expected.SameAs(RecipeVersion.Of(record)))
        {
            throw new ConcurrencyConflictException();
        }

        var processed = await processor.ProcessRecipePhotoAsync(command.Content, cancellationToken);
        if (processed.Rejection is not null || processed.Content is null)
        {
            throw new ImageRejectedException(processed.Rejection ?? ImageRejection.Invalid);
        }

        var credit = command.NormalizedCredit;
        var creditUrl = credit is null ? null : command.NormalizedCreditUrl;
        var newKey = MediaKeys.NewRecipeKey(processed.Extension ?? "webp");
        await images.PutAsync(newKey, processed.Content, processed.ContentType ?? MediaKeys.ContentTypeOf(newKey), cancellationToken);

        string? previous;
        try
        {
            var details = AdminRecipeWrites.Json(new
            {
                slug = record.Slug,
                origin = record.Origin,
                newKey,
                previousKey = record.ImageKey,
                previousSource = AdminRecipeResponse.ImageSourceOf(record),
                credit,
                creditUrl,
                bytesIn = command.Length,
                bytesOut = processed.Content.Length,
            });
            previous = await editor.SetPhotoAsync(
                new AdminRecipePhotoSet(command.RecipeId, expected, newKey, credit, creditUrl, actor, details),
                cancellationToken);
        }
        catch
        {
            // The recipe never pointed at the new file: remove it (best effort, not cancellable: it is cleanup).
            await AdminRecipePhotoFiles.TryDeleteAsync(images, newKey, logger);
            throw;
        }

        if (previous is not null && !string.Equals(previous, newKey, StringComparison.Ordinal) && MediaKeys.IsValid(previous))
        {
            await AdminRecipePhotoFiles.TryDeleteAsync(images, previous, logger);
        }

        await index.RefreshAsync([command.RecipeId], cancellationToken);

        var updated = await store.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        return AdminRecipeResponse.From(updated);
    }
}

/// <summary>
/// Use case: an admin removes a recipe's photo (any source: stock, imported or uploaded), with <c>If-Match</c> on the
/// recipe <c>etag</c>. 409 <c>recipe-has-no-photo</c> when there is none, 409 <c>recipe-deleted</c> for a soft-deleted
/// recipe. The photo fields are cleared and the search status reset to <c>NotSearched</c>, so the stock-photo worker may
/// fill the recipe again; audited <c>recipes.photo.remove</c>. After the commit the file is deleted (best effort) and the
/// catalogue index refreshed. Returns the recipe.
/// </summary>
public sealed class RemoveAdminRecipePhotoHandler(
    IImageStore images,
    IAdminRecipeEditor editor,
    IAdminRecipeStore store,
    CatalogueIndexUpdater index,
    ICurrentUser caller,
    ILogger<RemoveAdminRecipePhotoHandler> logger)
{
    public async Task<AdminRecipeResponse> HandleAsync(AdminRecipeStateCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var expected = AdminRecipeWrites.RequireVersion(command.IfMatch);

        var record = await store.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        if (record.DeletedAt is not null)
        {
            throw new StateConflictException("recipe-deleted", "Restore the recipe before changing its photo.");
        }

        if (!expected.SameAs(RecipeVersion.Of(record)))
        {
            throw new ConcurrencyConflictException();
        }

        if (string.IsNullOrEmpty(record.ImageKey))
        {
            throw new StateConflictException("recipe-has-no-photo", "The recipe has no photo.");
        }

        var details = AdminRecipeWrites.Json(new
        {
            slug = record.Slug,
            origin = record.Origin,
            removedKey = record.ImageKey,
            source = AdminRecipeResponse.ImageSourceOf(record),
            credit = record.ImageAttribution,
        });
        var removed = await editor.ClearPhotoAsync(
            new AdminRecipeStateChange(command.RecipeId, expected, actor, details),
            cancellationToken);

        if (MediaKeys.IsValid(removed))
        {
            await AdminRecipePhotoFiles.TryDeleteAsync(images, removed, logger);
        }

        await index.RefreshAsync([command.RecipeId], cancellationToken);

        var updated = await store.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        return AdminRecipeResponse.From(updated);
    }
}

/// <summary>Best-effort file cleanup shared by the admin photo handlers.</summary>
internal static partial class AdminRecipePhotoFiles
{
    /// <summary>
    /// Deletes a stored file; never throws (a leftover file is harmless: its key is random and no longer referenced) and
    /// is not cancellable, because it runs after the database decided.
    /// </summary>
    public static async Task TryDeleteAsync(IImageStore images, string key, ILogger logger)
    {
        try
        {
            await images.DeleteAsync(key, CancellationToken.None);
        }
#pragma warning disable CA1031 // Cleanup is best effort; the failure is logged.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogDeleteFailed(logger, ex, key);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recipe photo file {Key} could not be deleted")]
    private static partial void LogDeleteFailed(ILogger logger, Exception exception, string key);
}

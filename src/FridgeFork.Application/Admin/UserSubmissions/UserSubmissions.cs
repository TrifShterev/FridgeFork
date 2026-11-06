using FluentValidation;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.UserRecipes;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Common;
using FridgeFork.Application.Translation;
using FridgeFork.Application.UserRecipes;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Admin.UserSubmissions;

/// <summary>The admin queue of user-submitted recipes (<c>GET /api/v1/admin/submissions</c>).</summary>
/// <param name="Page">1-based page (default 1).</param>
/// <param name="PageSize">1..100 (default 25).</param>
public sealed record SubmissionListRequest(int? Page, int? PageSize)
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
}

/// <summary>Rules for <see cref="SubmissionListRequest"/>.</summary>
public sealed class SubmissionListRequestValidator : AbstractValidator<SubmissionListRequest>
{
    public SubmissionListRequestValidator()
    {
        RuleFor(r => r.Page).InclusiveBetween(1, 100_000).When(r => r.Page is not null);
        RuleFor(r => r.PageSize).InclusiveBetween(1, SubmissionListRequest.MaxPageSize).When(r => r.PageSize is not null);
    }
}

/// <summary>A pending user recipe in the admin queue.</summary>
/// <param name="RecipeId">Recipe id (open it with <c>GET /admin/recipes/{id}</c>).</param>
/// <param name="Slug">Slug.</param>
/// <param name="Title">The title in the language it was written in.</param>
/// <param name="SourceLang">The language it was written in.</param>
/// <param name="AuthorId">The author's user id.</param>
/// <param name="AuthorName">The author's display name, or null.</param>
/// <param name="SubmittedAt">The author's last submit or edit (admin edits do not change it); the queue is ordered by it.</param>
/// <param name="Languages">Languages it can be shown in (source and machine translations), bg, en, fi order.</param>
/// <param name="TranslationMissing">True when it is not in all three languages: it cannot be approved until a translation retry succeeds.</param>
/// <param name="Minutes">Total minutes.</param>
/// <param name="Course">Course, or null.</param>
public sealed record SubmissionItemDto(
    Guid RecipeId,
    string Slug,
    string Title,
    Language SourceLang,
    Guid AuthorId,
    string? AuthorName,
    DateTimeOffset SubmittedAt,
    IReadOnlyList<Language> Languages,
    bool TranslationMissing,
    int Minutes,
    Course? Course);

/// <summary>A page of the user-recipe queue.</summary>
/// <param name="Items">Pending user recipes, oldest submission first.</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="TotalCount">Every pending user recipe (the "User recipes (n)" tab).</param>
public sealed record SubmissionListResponse(IReadOnlyList<SubmissionItemDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>An approve: URL and <c>If-Match</c> (the recipe <c>etag</c> from <c>GET /admin/recipes/{id}</c>).</summary>
/// <param name="RecipeId">Recipe id (route).</param>
/// <param name="IfMatch">The raw <c>If-Match</c> header: missing → 428, stale or malformed → 412.</param>
public sealed record ApproveUserRecipeCommand(Guid RecipeId, string? IfMatch);

/// <summary>Rules for <see cref="ApproveUserRecipeCommand"/>.</summary>
public sealed class ApproveUserRecipeCommandValidator : AbstractValidator<ApproveUserRecipeCommand>
{
    public ApproveUserRecipeCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
    }
}

/// <summary>The body of a reject.</summary>
/// <param name="Note">What the author should change (1..1,000 chars of plain text, line breaks allowed). The author sees it.</param>
public sealed record RejectUserRecipeRequest(string Note);

/// <summary>A reject: URL, <c>If-Match</c> and body.</summary>
/// <param name="RecipeId">Recipe id (route).</param>
/// <param name="IfMatch">The raw <c>If-Match</c> header: missing → 428, stale or malformed → 412.</param>
/// <param name="Body">The note.</param>
public sealed record RejectUserRecipeCommand(Guid RecipeId, string? IfMatch, RejectUserRecipeRequest Body);

/// <summary>Rules for <see cref="RejectUserRecipeCommand"/>.</summary>
public sealed class RejectUserRecipeCommandValidator : AbstractValidator<RejectUserRecipeCommand>
{
    public const int MaxNoteLength = 1000;

    public RejectUserRecipeCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.Note)
            .NotEmpty()
            .MaximumLength(MaxNoteLength)
            .PlainTextBlock()
            .OverridePropertyName("note")
            .When(c => c.Body is not null);
    }
}

/// <summary>Use case: the queue of pending user recipes (paged, oldest first).</summary>
public sealed class ListPendingSubmissionsHandler(IUserSubmissionReader reader, ICurrentUser caller)
{
    public async Task<SubmissionListResponse> HandleAsync(SubmissionListRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        caller.RequireAdmin();
        var page = await reader.ListPendingAsync(request.Page ?? 1, request.PageSize ?? SubmissionListRequest.DefaultPageSize, cancellationToken);
        return new SubmissionListResponse(
            [.. page.Items.Select(i => new SubmissionItemDto(
                i.RecipeId,
                i.Slug,
                i.Title,
                i.SourceLanguage,
                i.AuthorId,
                i.AuthorName,
                Utc.From(i.SubmittedAt),
                i.Languages,
                i.TranslationMissing,
                i.Minutes,
                i.Course))],
            page.Page,
            page.PageSize,
            page.TotalCount);
    }
}

/// <summary>
/// Use case: an admin approves a pending or rejected user recipe, with <c>If-Match</c>. 409 <c>recipe-not-pending</c> when
/// it is neither pending nor rejected; 409 <c>translation-missing</c> while a language is missing. The recipe becomes public (shown with its machine
/// translations), the rejection note is cleared, the audit row (<see cref="AuditActions.UserRecipeApprove"/>) is written
/// in the same transaction and the catalogue index is refreshed. Returns the recipe.
/// </summary>
public sealed class ApproveUserRecipeHandler(IUserRecipeStore store, IAdminRecipeStore recipes, CatalogueIndexUpdater index, ICurrentUser caller)
{
    public async Task<AdminRecipeResponse> HandleAsync(ApproveUserRecipeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var expected = AdminRecipeWrites.RequireVersion(command.IfMatch);
        var record = await UserSubmissionAccess.RequireSubmissionAsync(recipes, command.RecipeId, cancellationToken);

        var details = AdminRecipeWrites.Json(new { slug = record.Slug, authorId = record.AuthorId });
        await store.SetModerationAsync(
            new UserRecipeModeration(command.RecipeId, expected, Visibility.Public, null, actor, AuditActions.UserRecipeApprove, details),
            cancellationToken);
        await index.RefreshAsync([command.RecipeId], cancellationToken);

        var updated = await recipes.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        return AdminRecipeResponse.From(updated);
    }
}

/// <summary>
/// Use case: an admin rejects a pending user recipe with a note the author sees, with <c>If-Match</c>. 409
/// <c>recipe-not-pending</c> when it is not waiting. Audited (<see cref="AuditActions.UserRecipeReject"/>) in the same
/// transaction. The author may then edit it (back to the queue) or delete it. Returns the recipe.
/// </summary>
public sealed class RejectUserRecipeHandler(IUserRecipeStore store, IAdminRecipeStore recipes, ICurrentUser caller)
{
    public async Task<AdminRecipeResponse> HandleAsync(RejectUserRecipeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var expected = AdminRecipeWrites.RequireVersion(command.IfMatch);
        var record = await UserSubmissionAccess.RequireSubmissionAsync(recipes, command.RecipeId, cancellationToken);

        var note = command.Body.Note.Trim();
        var details = AdminRecipeWrites.Json(new { slug = record.Slug, authorId = record.AuthorId, note });
        await store.SetModerationAsync(
            new UserRecipeModeration(command.RecipeId, expected, Visibility.Rejected, note, actor, AuditActions.UserRecipeReject, details),
            cancellationToken);

        var updated = await recipes.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        return AdminRecipeResponse.From(updated);
    }
}

/// <summary>An admin's translation retry: URL and <c>?force=</c>.</summary>
/// <param name="RecipeId">Recipe id (route).</param>
/// <param name="Force">
/// Translate again from the current source text even when no language is missing: every machine translation is
/// regenerated and overwritten (source and reviewed rows never are). False: only while a language is missing.
/// </param>
public sealed record RetrySubmissionTranslationCommand(Guid RecipeId, bool Force);

/// <summary>Rules for <see cref="RetrySubmissionTranslationCommand"/>.</summary>
public sealed class RetrySubmissionTranslationCommandValidator : AbstractValidator<RetrySubmissionTranslationCommand>
{
    public RetrySubmissionTranslationCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
    }
}

/// <summary>
/// Use case: an admin retries the translation of a user recipe (Pending or Rejected; see
/// <c>UserRecipeWrites.RetryTranslationAsync</c> for the outcomes): while a language is missing, or with
/// <see cref="RetrySubmissionTranslationCommand.Force"/> at any time, to regenerate the machine translations from the
/// current (possibly admin-edited) source text. Audited (<see cref="AuditActions.UserRecipeRetryTranslation"/>, with
/// <c>force</c>) after a successful retry. Returns the recipe.
/// </summary>
public sealed class RetrySubmissionTranslationHandler(
    IUserRecipeStore store,
    IAdminRecipeStore recipes,
    IUserRecipeTranslator translator,
    IAuditLogWriter audit,
    ICurrentUser caller)
{
    public async Task<AdminRecipeResponse> HandleAsync(RetrySubmissionTranslationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var record = await UserSubmissionAccess.RequireSubmissionAsync(recipes, command.RecipeId, cancellationToken);

        await UserRecipeWrites.RetryTranslationAsync(store, translator, record, cancellationToken, command.Force);
        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.UserRecipeRetryTranslation,
                "Recipe",
                command.RecipeId.ToString(),
                actor.Ip,
                AdminRecipeWrites.Json(new { slug = record.Slug, authorId = record.AuthorId, force = command.Force })),
            cancellationToken);

        var updated = await recipes.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        return AdminRecipeResponse.From(updated);
    }
}

/// <summary>The submission an admin command targets: a non-deleted user recipe, or 404.</summary>
internal static class UserSubmissionAccess
{
    public static async Task<AdminRecipeRecord> RequireSubmissionAsync(IAdminRecipeStore recipes, Guid recipeId, CancellationToken cancellationToken)
    {
        var record = await recipes.GetAsync(recipeId, cancellationToken);
        if (record is null || record.Origin != Origin.User || record.DeletedAt is not null)
        {
            throw new EntityNotFoundException("Recipe", recipeId.ToString());
        }

        return record;
    }
}

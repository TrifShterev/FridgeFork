using FluentValidation;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.UserRecipes;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Common;
using FridgeFork.Application.Nutrition;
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

/// <summary>What a queue item asks the admin to decide. On the wire: <c>newRecipe</c>, <c>visibilityChange</c>.</summary>
public enum SubmissionKind
{
    /// <summary>A new recipe or an edit, waiting for approval (visibility <c>pending</c>).</summary>
    NewRecipe = 0,

    /// <summary>The author of an approved recipe asks to switch it between private and public.</summary>
    VisibilityChange = 1,
}

/// <summary>A user recipe in the admin queue.</summary>
/// <param name="RecipeId">Recipe id (open it with <c>GET /admin/recipes/{id}</c>).</param>
/// <param name="Slug">Slug.</param>
/// <param name="Title">The title in the language it was written in.</param>
/// <param name="SourceLang">The language it was written in.</param>
/// <param name="AuthorId">The author's user id.</param>
/// <param name="AuthorName">The author's display name, or null.</param>
/// <param name="SubmittedAt">
/// For a new recipe: the author's last submit or edit (admin edits do not change it). For a visibility change: when the
/// author asked. The queue is ordered by it.
/// </param>
/// <param name="Languages">Languages it can be shown in (source and machine translations), bg, en, fi order.</param>
/// <param name="TranslationMissing">True when it is not in all three languages: it cannot be approved until a translation retry succeeds.</param>
/// <param name="Minutes">Total minutes.</param>
/// <param name="Course">Course, or null.</param>
/// <param name="Kind"><c>newRecipe</c> (approve or reject) or <c>visibilityChange</c> (approve the change or decline it).</param>
/// <param name="Visibility">The recipe's current visibility: <c>pending</c> for a new recipe, <c>public</c> or <c>private</c> for a visibility change.</param>
/// <param name="RequestedVisibility">
/// For a new recipe: the visibility it gets when approved (<c>private</c> or <c>public</c>); null only on older pending
/// recipes (approval makes them public). For a visibility change: the open request (the visibility an approval gives).
/// </param>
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
    Course? Course,
    SubmissionKind Kind,
    Visibility Visibility,
    Visibility? RequestedVisibility);

/// <summary>A page of the user-recipe queue.</summary>
/// <param name="Items">Queue items (new recipes and visibility changes), oldest first.</param>
/// <param name="Page">Page number.</param>
/// <param name="PageSize">Page size.</param>
/// <param name="TotalCount">Every queue item (the "User recipes (n)" tab).</param>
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

/// <summary>The body of a decline of a visibility change.</summary>
/// <param name="Note">Why (1..1,000 chars of plain text, line breaks allowed). The author sees it.</param>
public sealed record DeclineVisibilityChangeRequest(string Note);

/// <summary>A decline of a visibility change: URL, <c>If-Match</c> and body.</summary>
/// <param name="RecipeId">Recipe id (route).</param>
/// <param name="IfMatch">The raw <c>If-Match</c> header: missing → 428, stale or malformed → 412.</param>
/// <param name="Body">The note.</param>
public sealed record DeclineVisibilityChangeCommand(Guid RecipeId, string? IfMatch, DeclineVisibilityChangeRequest Body);

/// <summary>Rules for <see cref="DeclineVisibilityChangeCommand"/>.</summary>
public sealed class DeclineVisibilityChangeCommandValidator : AbstractValidator<DeclineVisibilityChangeCommand>
{
    public DeclineVisibilityChangeCommandValidator()
    {
        RuleFor(c => c.RecipeId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.Note)
            .NotEmpty()
            .MaximumLength(RejectUserRecipeCommandValidator.MaxNoteLength)
            .PlainTextBlock()
            .OverridePropertyName("note")
            .When(c => c.Body is not null);
    }
}

/// <summary>Use case: the queue of user recipes waiting for a decision (new recipes and visibility changes; paged, oldest first).</summary>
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
                i.Course,
                UserSubmissionAccess.KindOf(i.Visibility),
                i.Visibility,
                i.RequestedVisibility))],
            page.Page,
            page.PageSize,
            page.TotalCount);
    }
}

/// <summary>
/// Use case: an admin approves a user recipe, with <c>If-Match</c>:
/// <list type="bullet">
/// <item>a <b>new recipe</b> (pending, or rejected earlier) gets the visibility the author asked for
/// (<c>RequestedVisibility</c>, which a rejection keeps; public only for older rows that have none) and is added to the
/// author's My Kitchen;</item>
/// <item>a <b>visibility change</b> (an approved recipe with an open request) switches to the requested visibility; My
/// Kitchen is not touched.</item>
/// </list>
/// 409 <c>recipe-not-pending</c> when there is nothing to approve; 409 <c>translation-missing</c> while a language is
/// missing (also for private). The request and the note are cleared, the audit row
/// (<see cref="AuditActions.UserRecipeApprove"/>, with <c>kind</c> and <c>visibility</c>) is written in the same
/// transaction and the catalogue index is refreshed (a recipe that became private leaves it: the index lists only public
/// recipes). The nutrition worker is signalled, so a recipe whose calculation failed when it was submitted gets its values.
/// Returns the recipe.
/// </summary>
public sealed class ApproveUserRecipeHandler(
    IUserRecipeStore store,
    IAdminRecipeStore recipes,
    CatalogueIndexUpdater index,
    ICurrentUser caller,
    NutritionRecalcSignal? nutrition = null)
{
    public async Task<AdminRecipeResponse> HandleAsync(ApproveUserRecipeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var expected = AdminRecipeWrites.RequireVersion(command.IfMatch);
        var record = await UserSubmissionAccess.RequireSubmissionAsync(recipes, command.RecipeId, cancellationToken);

        // The author's choice, kept through a rejection (only an approval or a declined change clears it). Only rows that
        // predate the choice have none; they go public, as before. Pending and Rejected follow the same rule.
        var target = record.RequestedVisibility is { } requested && UserRecipeVisibility.IsRequestable(requested)
            ? requested
            : Visibility.Public;
        var kind = UserSubmissionAccess.KindOf(record.Visibility);
        var details = AdminRecipeWrites.Json(new
        {
            slug = record.Slug,
            authorId = record.AuthorId,
            kind = kind == SubmissionKind.NewRecipe ? "newRecipe" : "visibilityChange",
            visibility = target == Visibility.Private ? "private" : "public",
        });
        await store.SetModerationAsync(
            new UserRecipeModeration(command.RecipeId, expected, target, null, actor, AuditActions.UserRecipeApprove, details),
            cancellationToken);
        nutrition?.Set();
        await index.RefreshAsync([command.RecipeId], cancellationToken);

        var updated = await recipes.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        return AdminRecipeResponse.From(updated);
    }
}

/// <summary>
/// Use case: an admin rejects a pending user recipe with a note the author sees, with <c>If-Match</c>. 409
/// <c>recipe-not-pending</c> when it is not waiting. Audited (<see cref="AuditActions.UserRecipeReject"/>) in the same
/// transaction. The author's <c>RequestedVisibility</c> is kept, so a later approval still honours it. The author may
/// then edit it (back to the queue) or delete it. Returns the recipe.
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

/// <summary>
/// Use case: an admin declines an author's request to switch an approved recipe between private and public, with a note
/// the author sees, and <c>If-Match</c>. 409 <c>no-visibility-request</c> when no request is open. The recipe keeps its
/// visibility and its place in the author's My Kitchen; the request is cleared and the note stored. Audited
/// (<see cref="AuditActions.UserRecipeDeclineVisibility"/>) in the same transaction. Returns the recipe.
/// </summary>
public sealed class DeclineVisibilityChangeHandler(IUserRecipeStore store, IAdminRecipeStore recipes, ICurrentUser caller)
{
    public async Task<AdminRecipeResponse> HandleAsync(DeclineVisibilityChangeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var expected = AdminRecipeWrites.RequireVersion(command.IfMatch);
        var record = await UserSubmissionAccess.RequireSubmissionAsync(recipes, command.RecipeId, cancellationToken);
        if (record.RequestedVisibility is not { } requested || !UserRecipeVisibility.IsApproved(record.Visibility))
        {
            throw new StateConflictException(UserRecipeProblemCodes.NoVisibilityRequest, "The recipe has no open visibility request.");
        }

        var note = command.Body.Note.Trim();
        var details = AdminRecipeWrites.Json(new
        {
            slug = record.Slug,
            authorId = record.AuthorId,
            requested = requested == Visibility.Private ? "private" : "public",
            note,
        });
        await store.DeclineVisibilityRequestAsync(
            new UserRecipeVisibilityDecline(command.RecipeId, expected, note, actor, AuditActions.UserRecipeDeclineVisibility, details),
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

    /// <summary>A pending (or rejected) recipe is a new recipe; an approved one in the queue is a visibility change.</summary>
    public static SubmissionKind KindOf(Visibility visibility) =>
        UserRecipeVisibility.IsApproved(visibility) ? SubmissionKind.VisibilityChange : SubmissionKind.NewRecipe;
}

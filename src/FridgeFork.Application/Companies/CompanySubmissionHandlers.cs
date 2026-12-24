using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.UserRecipes;
using FridgeFork.Application.Admin;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Admin.UserSubmissions;
using FridgeFork.Application.Common;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Saved;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.UserRecipes;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Companies;

/// <summary>
/// The scope and visibility rules of the company admin's decisions on user recipes:
/// <list type="bullet">
/// <item>The recipe must be a user recipe whose author is a (not soft-deleted) member of the caller's organization — the
/// caller included: a company admin may approve their <b>own</b> private recipes (<see cref="ICompanySubmissionReader.IsInOrganizationAsync"/>);
/// otherwise 404.</item>
/// <item>Only decisions that make a recipe <b>private</b> belong to the company admin: the requested visibility must be
/// Private (a missing request counts as Public); otherwise 403 <c>company-public-approval-forbidden</c> and the decision
/// stays with the Admins.</item>
/// </list>
/// </summary>
internal static class CompanySubmissions
{
    public static async Task<AdminRecipeRecord> RequireAsync(
        CompanyActor actor,
        ICompanySubmissionReader submissions,
        IAdminRecipeStore recipes,
        Guid recipeId,
        CancellationToken cancellationToken)
    {
        if (!await submissions.IsInOrganizationAsync(actor.OrganizationId, recipeId, cancellationToken))
        {
            throw new EntityNotFoundException("Recipe", recipeId.ToString());
        }

        return await UserSubmissionAccess.RequireSubmissionAsync(recipes, recipeId, cancellationToken);
    }

    /// <summary>403 <c>company-public-approval-forbidden</c> unless the open request is Private (null counts as Public).</summary>
    public static void RequirePrivateTarget(AdminRecipeRecord record)
    {
        if (record.RequestedVisibility != Visibility.Private)
        {
            throw new ActionForbiddenException(
                CompanyProblemCodes.PublicApprovalForbidden,
                "A company admin decides only on recipes that become private; public requests go to the Admins.");
        }
    }

    public static SubmissionItemDto ToDto(UserSubmissionItem item) => new(
        item.RecipeId,
        item.Slug,
        item.Title,
        item.SourceLanguage,
        item.AuthorId,
        item.AuthorName,
        Utc.From(item.SubmittedAt),
        item.Languages,
        item.TranslationMissing,
        item.Minutes,
        item.Course,
        UserSubmissionAccess.KindOf(item.Visibility),
        item.Visibility,
        item.RequestedVisibility);
}

/// <summary>
/// Use case: the company's queue of private recipes waiting for a decision: new or edited recipes of members (the
/// caller included) that ask to be private, and approved public recipes whose author asks to make them private. Oldest
/// first, paged. Public requests are never here (they stay with the Admins).
/// </summary>
public sealed class ListCompanySubmissionsHandler(ICompanySubmissionReader submissions, ICompanyDirectory directory, ICurrentUser caller)
{
    public async Task<SubmissionListResponse> HandleAsync(SubmissionListRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = await caller.RequireCompanyAdminAsync(directory, cancellationToken);
        var page = await submissions.ListPendingPrivateAsync(
            actor.OrganizationId,
            request.Page ?? 1,
            request.PageSize ?? SubmissionListRequest.DefaultPageSize,
            cancellationToken);
        return new SubmissionListResponse([.. page.Items.Select(CompanySubmissions.ToDto)], page.Page, page.PageSize, page.TotalCount);
    }
}

/// <summary>
/// Use case: one user recipe of a member, in every language, with its <c>etag</c> (send it as <c>If-Match</c> to approve
/// or reject). Any visibility; 404 outside the company.
/// </summary>
public sealed class GetCompanySubmissionHandler(
    ICompanySubmissionReader submissions,
    IAdminRecipeStore recipes,
    ICompanyDirectory directory,
    ICurrentUser caller)
{
    public async Task<AdminRecipeResponse> HandleAsync(CompanySubmissionQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var actor = await caller.RequireCompanyAdminAsync(directory, cancellationToken);
        return AdminRecipeResponse.From(await CompanySubmissions.RequireAsync(actor, submissions, recipes, query.RecipeId, cancellationToken));
    }
}

/// <summary>
/// Use case: a company admin approves a member's recipe that asks to be <b>private</b> (a new or edited recipe, or a
/// Public → Private change), with <c>If-Match</c>; the same write as the Admins' approval (the request and note are
/// cleared, the audit row <c>user-recipes.approve</c> — with <c>scope</c> = <c>company</c> and the organization — is
/// written in the same transaction, a new recipe joins the author's My Kitchen, and the catalogue index is refreshed).
/// The approved private recipe is shared with the whole company. 428 / 412 for a missing or stale <c>If-Match</c>; 404
/// outside the company; 403 <c>company-public-approval-forbidden</c> for a public request; 409 <c>recipe-not-pending</c> /
/// <c>translation-missing</c> as for the Admins. Returns the recipe.
/// </summary>
public sealed class ApproveCompanySubmissionHandler(
    IUserRecipeStore store,
    IAdminRecipeStore recipes,
    ICompanySubmissionReader submissions,
    ICompanyDirectory directory,
    CatalogueIndexUpdater index,
    ICurrentUser caller,
    NutritionRecalcSignal? nutrition = null)
{
    public async Task<AdminRecipeResponse> HandleAsync(ApproveUserRecipeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await caller.RequireCompanyAdminAsync(directory, cancellationToken);
        var expected = AdminRecipeWrites.RequireVersion(command.IfMatch);
        var record = await CompanySubmissions.RequireAsync(actor, submissions, recipes, command.RecipeId, cancellationToken);
        CompanySubmissions.RequirePrivateTarget(record);

        var kind = UserSubmissionAccess.KindOf(record.Visibility);
        var details = AdminRecipeWrites.Json(new
        {
            slug = record.Slug,
            authorId = record.AuthorId,
            kind = kind == SubmissionKind.NewRecipe ? "newRecipe" : "visibilityChange",
            visibility = "private",
            scope = "company",
            organizationId = actor.OrganizationId,
        });
        await store.SetModerationAsync(
            new UserRecipeModeration(command.RecipeId, expected, Visibility.Private, null, actor.Actor, AuditActions.UserRecipeApprove, details),
            cancellationToken);

        // As for the Admins' approval: a recipe without stored nutrition is waiting in the recalculation queue.
        nutrition?.Set();

        // A Public → Private change leaves the index (it lists only public recipes).
        await index.RefreshAsync([command.RecipeId], cancellationToken);

        var updated = await recipes.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        return AdminRecipeResponse.From(updated);
    }
}

/// <summary>
/// Use case: a company admin rejects a member's pending recipe that asks to be private, with a note the author sees and
/// <c>If-Match</c>; the same write as the Admins' rejection (audited <c>user-recipes.reject</c> with <c>scope</c> =
/// <c>company</c>). 403 <c>company-public-approval-forbidden</c> for a public request; 404 outside the company; 409
/// <c>recipe-not-pending</c>. Returns the recipe.
/// </summary>
public sealed class RejectCompanySubmissionHandler(
    IUserRecipeStore store,
    IAdminRecipeStore recipes,
    ICompanySubmissionReader submissions,
    ICompanyDirectory directory,
    ICurrentUser caller)
{
    public async Task<AdminRecipeResponse> HandleAsync(RejectUserRecipeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await caller.RequireCompanyAdminAsync(directory, cancellationToken);
        var expected = AdminRecipeWrites.RequireVersion(command.IfMatch);
        var record = await CompanySubmissions.RequireAsync(actor, submissions, recipes, command.RecipeId, cancellationToken);
        CompanySubmissions.RequirePrivateTarget(record);

        var note = command.Body.Note.Trim();
        var details = AdminRecipeWrites.Json(new
        {
            slug = record.Slug,
            authorId = record.AuthorId,
            note,
            scope = "company",
            organizationId = actor.OrganizationId,
        });
        await store.SetModerationAsync(
            new UserRecipeModeration(command.RecipeId, expected, Visibility.Rejected, note, actor.Actor, AuditActions.UserRecipeReject, details),
            cancellationToken);

        var updated = await recipes.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        return AdminRecipeResponse.From(updated);
    }
}

/// <summary>
/// Use case: a company admin declines a member's request to make an approved public recipe private, with a note and
/// <c>If-Match</c> (the recipe stays public). A Private → Public request stays with the Admins (403
/// <c>company-public-approval-forbidden</c>); 409 <c>no-visibility-request</c> when none is open; 404 outside the
/// company. Audited (<c>user-recipes.decline-visibility</c> with <c>scope</c> = <c>company</c>). Returns the recipe.
/// </summary>
public sealed class DeclineCompanyVisibilityChangeHandler(
    IUserRecipeStore store,
    IAdminRecipeStore recipes,
    ICompanySubmissionReader submissions,
    ICompanyDirectory directory,
    ICurrentUser caller)
{
    public async Task<AdminRecipeResponse> HandleAsync(DeclineVisibilityChangeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await caller.RequireCompanyAdminAsync(directory, cancellationToken);
        var expected = AdminRecipeWrites.RequireVersion(command.IfMatch);
        var record = await CompanySubmissions.RequireAsync(actor, submissions, recipes, command.RecipeId, cancellationToken);
        if (record.RequestedVisibility is null || !UserRecipeVisibility.IsApproved(record.Visibility))
        {
            throw new StateConflictException(UserRecipeProblemCodes.NoVisibilityRequest, "The recipe has no open visibility request.");
        }

        CompanySubmissions.RequirePrivateTarget(record);

        var note = command.Body.Note.Trim();
        var details = AdminRecipeWrites.Json(new
        {
            slug = record.Slug,
            authorId = record.AuthorId,
            requested = "private",
            note,
            scope = "company",
            organizationId = actor.OrganizationId,
        });
        await store.DeclineVisibilityRequestAsync(
            new UserRecipeVisibilityDecline(command.RecipeId, expected, note, actor.Actor, AuditActions.UserRecipeDeclineVisibility, details),
            cancellationToken);

        var updated = await recipes.GetAsync(command.RecipeId, cancellationToken)
            ?? throw new EntityNotFoundException("Recipe", command.RecipeId.ToString());
        return AdminRecipeResponse.From(updated);
    }
}

/// <summary>
/// Use case: the recipes shared in the caller's company — colleagues' approved private recipes (never the caller's own,
/// never Pending or Rejected ones, never a deleted colleague's) — newest first, as cards in the request language. Any
/// signed-in user; an account without a company gets an empty page.
/// </summary>
public sealed class ListCompanyRecipesHandler(ICompanyRecipeReader reader, ICurrentUser caller)
{
    public async Task<CompanyRecipeListResponse> HandleAsync(CompanyRecipeListRequest request, Language language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = caller.RequireSignedIn();
        var page = request.Page ?? 1;
        var pageSize = request.PageSize ?? CompanyRecipeListRequest.DefaultPageSize;
        var result = await reader.ListSharedAsync(userId, page, pageSize, cancellationToken);
        var items = new List<CompanyRecipeDto>(result.Items.Count);
        foreach (var item in result.Items)
        {
            if (RecipeCards.Own(item.Card, language) is { } card)
            {
                items.Add(new CompanyRecipeDto(card, item.AuthorId, item.AuthorName, Utc.From(item.UpdatedAt)));
            }
        }

        return new CompanyRecipeListResponse(items, page, pageSize, result.TotalCount);
    }
}

using FridgeFork.Application.Abstractions.UserRecipes;

namespace FridgeFork.Application.Abstractions.Companies;

/// <summary>
/// A company admin's queue of private recipes to decide on (<c>GET /api/v1/company/submissions</c>), and the scope check
/// for opening, approving and rejecting one. Implemented by domain-data
/// (<c>Infrastructure/Persistence/Stores/CompanySubmissionReader</c>), registered <b>scoped</b> by
/// <c>AddPersistence()</c>. Read-only (<c>AsNoTracking</c>), never EF types.
/// <para>
/// <b>Organization scope</b> (both methods): <c>Origin = User</c>, <c>DeletedAt</c> null, <c>AuthorId</c> not null,
/// and the author's account has <c>OrganizationId</c> = the given organization and is <b>not soft-deleted</b>. The
/// company admin themself is a member like any other, so their <b>own</b> recipes are in scope (a company admin may
/// approve their own private recipes). The organization id always comes from
/// <see cref="ICompanyDirectory.GetCompanyAdminContextAsync"/>, never from the client.
/// </para>
/// <para>
/// The writes (approve, reject, decline a visibility change) go through <see cref="IUserRecipeStore"/>; the handler
/// first checks the scope here and that the target visibility is Private.
/// </para>
/// </summary>
public interface ICompanySubmissionReader
{
    /// <summary>
    /// The organization's private queue: the organization scope above, <b>and</b> the admin queue filter of
    /// <see cref="IUserSubmissionReader"/> (<c>Visibility = Pending</c>, or <c>RequestedVisibility</c> not null with
    /// Visibility Public or Private), <b>and</b> <c>RequestedVisibility = Private</c>. So it holds new or edited recipes
    /// that ask to be private, and approved public recipes whose author asks to make them private. A Pending recipe
    /// that asks for Public, an older Pending row with a null request, and a Private→Public request stay with the
    /// Admins. Rejected recipes are not in the queue (as in the admin queue: they come back as Pending when the author
    /// edits them), but they remain in scope for <see cref="IsInOrganizationAsync"/>.
    /// <para>
    /// Same rows, same order (oldest <see cref="UserSubmissionItem.SubmittedAt"/> first, then id) and same
    /// <see cref="UserSubmissionItem.SubmittedAt"/> rule as <see cref="IUserSubmissionReader.ListPendingAsync"/>, so the
    /// handler can reuse the admin row mapping. <paramref name="page"/> is 1-based, <paramref name="pageSize"/> 1..100.
    /// </para>
    /// </summary>
    /// <param name="organizationId">The company admin's organization.</param>
    /// <param name="page">1-based page.</param>
    /// <param name="pageSize">1..100.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<UserSubmissionPage> ListPendingPrivateAsync(
        Guid organizationId,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>
    /// True when <paramref name="recipeId"/> is a user recipe in the organization scope above, whatever its visibility
    /// (Pending, Rejected, Public or Private) and its request. False for an unknown id, a deleted recipe, a catalogue or
    /// web recipe, or an author who is outside the organization or soft-deleted, so a foreign id and an unknown id look
    /// the same (404). The visibility rules (Private target only) are the handler's job.
    /// </summary>
    /// <param name="organizationId">The company admin's organization.</param>
    /// <param name="recipeId">The recipe (from the URL).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<bool> IsInOrganizationAsync(Guid organizationId, Guid recipeId, CancellationToken cancellationToken);
}

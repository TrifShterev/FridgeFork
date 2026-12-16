namespace FridgeFork.Application.Abstractions.Companies;

/// <summary>
/// Who belongs to which organization, read fresh from the database on every call. Implemented by domain-data
/// (<c>Infrastructure/Persistence/Stores/CompanyDirectory</c>), registered <b>scoped</b> by <c>AddPersistence()</c>.
/// Read-only (<c>AsNoTracking</c>), one round trip per call, never EF types.
/// <para>
/// There is <b>no organization claim in the JWT</b>: every company handler re-resolves the caller's organization here,
/// so a revoked <c>CompanyAdmin</c> role, a moved or deleted account or a deactivated organization takes effect on the
/// next request, not at the next token refresh. User ids passed in come from the access token (the caller) or from the
/// URL (a target, never trusted: <see cref="IsMemberAsync"/> checks it). Organization ids are never taken from the
/// client.
/// </para>
/// </summary>
public interface ICompanyDirectory
{
    /// <summary>
    /// The company-admin context of <paramref name="userId"/>, or null unless <b>all</b> of these hold in the database
    /// now: the account exists, is not soft-deleted (<c>DeletedAt</c> null), has an <c>OrganizationId</c>, and holds the
    /// <c>CompanyAdmin</c> Identity role (<c>AspNetUserRoles</c>, not the token). A deactivated organization still gives
    /// a context, with <see cref="CompanyAdminContext.OrganizationActive"/> = false: the caller answers 403.
    /// </summary>
    /// <param name="userId">The caller (from the access token).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<CompanyAdminContext?> GetCompanyAdminContextAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// The organization <paramref name="userId"/> belongs to (for <c>GET /me</c>, the capability matrix and the
    /// "plan managed by your company" rule), or null when the account does not exist or has no <c>OrganizationId</c>.
    /// Soft-deleted accounts are reported like any other (the caller decides). A deactivated organization is still
    /// returned, with <see cref="CompanyMembership.IsActive"/> = false.
    /// </summary>
    /// <param name="userId">The account.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<CompanyMembership?> OrganizationOfAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// True when <paramref name="viewerId"/> and <paramref name="authorId"/> both have a <b>non-null</b>
    /// <c>OrganizationId</c>, the two are equal, and the <b>author</b> is not soft-deleted (so a deleted colleague's
    /// private recipes stop being shared). The organization's active state does not matter (deactivation never hides
    /// shared recipes). False for an unknown id or when either has no organization (two accounts without an
    /// organization never "share" one). The same id twice gives true when that account has an organization; callers
    /// check ownership first anyway. Used by the recipe page to show a colleague's approved <b>Private</b> recipe.
    /// </summary>
    /// <param name="viewerId">The signed-in viewer (from the access token).</param>
    /// <param name="authorId">The recipe's author.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<bool> ShareOrganizationAsync(Guid viewerId, Guid authorId, CancellationToken cancellationToken);

    /// <summary>
    /// True when the account <paramref name="userId"/> exists and its <c>OrganizationId</c> equals
    /// <paramref name="organizationId"/>, <b>soft-deleted accounts included</b> (the caller answers 409 for a deleted
    /// member and 404 for a non-member, so another company's user and an unknown id look the same).
    /// </summary>
    /// <param name="organizationId">The caller's organization (from <see cref="GetCompanyAdminContextAsync"/>, never from the client).</param>
    /// <param name="userId">The target account (from the URL).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<bool> IsMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken);
}

/// <summary>A company admin's organization (see <see cref="ICompanyDirectory.GetCompanyAdminContextAsync"/>).</summary>
/// <param name="OrganizationId">The organization the company admin manages.</param>
/// <param name="OrganizationName">Its name.</param>
/// <param name="OrganizationActive">False when the organization is deactivated: the company admin tools answer 403.</param>
/// <param name="Plan">The organization's paid plan (<c>Organizations.Plan</c>; None or Business).</param>
/// <param name="BusinessKitchens">The paid kitchens of the Business plan (<c>Organizations.BusinessKitchens</c>), or null.</param>
/// <param name="BusinessExpiresAt">When the Business plan ends (<c>Organizations.BusinessExpiresAt</c>, UTC), or null.</param>
public sealed record CompanyAdminContext(
    Guid OrganizationId,
    string OrganizationName,
    bool OrganizationActive,
    Domain.Organizations.OrganizationPlan Plan = Domain.Organizations.OrganizationPlan.None,
    int? BusinessKitchens = null,
    DateTimeOffset? BusinessExpiresAt = null);

/// <summary>The organization an account belongs to (see <see cref="ICompanyDirectory.OrganizationOfAsync"/>).</summary>
/// <param name="OrganizationId">The organization id.</param>
/// <param name="Name">The organization's name.</param>
/// <param name="IsActive">False when the organization is deactivated.</param>
/// <param name="IsCompanyAdmin">True when the account holds the <c>CompanyAdmin</c> role (in the database, not the token).</param>
/// <param name="Plan">
/// The organization's paid plan (<c>Organizations.Plan</c>). With <c>BusinessExpiresAt</c> it decides the Business tier of
/// every account of the organization (<c>Users.BusinessAccess.IsActive</c>) on every plan-limit check.
/// </param>
/// <param name="BusinessKitchens">The paid kitchens of the Business plan (<c>Organizations.BusinessKitchens</c>), or null.</param>
/// <param name="BusinessExpiresAt">When the Business plan ends (<c>Organizations.BusinessExpiresAt</c>, UTC), or null.</param>
public sealed record CompanyMembership(
    Guid OrganizationId,
    string Name,
    bool IsActive,
    bool IsCompanyAdmin,
    Domain.Organizations.OrganizationPlan Plan = Domain.Organizations.OrganizationPlan.None,
    int? BusinessKitchens = null,
    DateTimeOffset? BusinessExpiresAt = null);

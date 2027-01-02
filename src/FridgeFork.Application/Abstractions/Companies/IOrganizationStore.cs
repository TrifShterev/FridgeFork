namespace FridgeFork.Application.Abstractions.Companies;

/// <summary>
/// Organizations (companies) managed by the SuperAdmin (<c>/api/v1/admin/organizations</c>). Implemented by domain-data
/// (<c>Infrastructure/Persistence/Stores/OrganizationStore</c>), registered <b>scoped</b> by <c>AddPersistence()</c>.
/// Never EF types.
/// <para>
/// <b>Organization fields:</b> <c>Id</c>; <c>Name</c> (1–120 chars, trimmed, may repeat across organizations);
/// <c>RegistryId</c> (1–32 chars, the official id stored as typed); <c>NormalizedRegistryId</c>
/// (<see cref="OrganizationRegistryId.Normalize"/> of <c>RegistryId</c>, <b>unique</b>); <c>CountryCode</c> (ISO 3166-1
/// alpha-2, upper-case, optional); <c>CreatedAt</c> / <c>CreatedBy</c>; <c>UpdatedAt</c>; <c>DeactivatedAt</c> /
/// <c>DeactivatedBy</c> (both null while active).
/// </para>
/// <para>
/// <b>Members</b> are the accounts whose <c>ApplicationUser.OrganizationId</c> is the organization's id; a member that
/// holds the <c>CompanyAdmin</c> Identity role is a company admin. Unless a method says otherwise, counts and lists of
/// members leave soft-deleted accounts (<c>DeletedAt</c> set) out.
/// </para>
/// <para>
/// Authorization (SuperAdmin only) and auditing (<c>IAuditLogWriter</c>, after a successful write) are the caller's job.
/// The store computes <c>NormalizedRegistryId</c> itself with <see cref="OrganizationRegistryId.Normalize"/>; the caller
/// passes trimmed, validated values. Each write is its own unit of work. A unique-key violation on
/// <c>NormalizedRegistryId</c> (a concurrent create or update with the same id) is reported as
/// <see cref="OrganizationWriteOutcome.RegistryIdTaken"/>, never thrown as an EF Core or SqlClient exception.
/// </para>
/// </summary>
public interface IOrganizationStore
{
    /// <summary>
    /// A page of organizations, ordered by <c>Name</c>, then <c>Id</c>. Read-only (<c>AsNoTracking</c>), one query for
    /// the page and the counts (no N+1), plus one for <see cref="OrganizationPage.TotalCount"/>.
    /// </summary>
    /// <param name="query">The filters and the page.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<OrganizationPage> ListAsync(OrganizationQuery query, CancellationToken cancellationToken);

    /// <summary>One organization with its company admins, or null when it does not exist.</summary>
    /// <param name="organizationId">The organization (from the URL; the caller is a SuperAdmin).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<OrganizationDetail?> GetAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>
    /// Inserts an active organization with the id <see cref="NewOrganization.Id"/> (chosen by the caller, so it can
    /// answer 201 with a Location): <c>CreatedAt</c> = <c>UpdatedAt</c> = <see cref="NewOrganization.NowUtc"/>,
    /// <c>CreatedBy</c> = <see cref="NewOrganization.CreatedBy"/>, not deactivated.
    /// <see cref="OrganizationWriteOutcome.RegistryIdTaken"/> when another organization (active or deactivated) has the
    /// same normalized registry id; nothing is written then. Otherwise <see cref="OrganizationWriteOutcome.Done"/>.
    /// Never returns NotFound or NotEmpty.
    /// </summary>
    /// <param name="organization">The new organization.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<OrganizationWriteOutcome> CreateAsync(NewOrganization organization, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces <c>Name</c>, <c>RegistryId</c> (and so <c>NormalizedRegistryId</c>), <c>CountryCode</c> and
    /// <c>VatNumber</c> of an
    /// organization, active or deactivated. <see cref="OrganizationWriteOutcome.NotFound"/> when it does not exist;
    /// <see cref="OrganizationWriteOutcome.RegistryIdTaken"/> when <b>another</b> organization has the same normalized
    /// registry id (keeping its own id, or changing only its formatting, is not a clash); otherwise
    /// <see cref="OrganizationWriteOutcome.Done"/>, also when nothing changed (<c>UpdatedAt</c> = now only when a value
    /// did). Nothing is written unless the outcome is Done. Never returns NotEmpty.
    /// </summary>
    /// <param name="update">The new values.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<OrganizationWriteOutcome> UpdateAsync(OrganizationUpdate update, CancellationToken cancellationToken);

    /// <summary>
    /// Deactivates (<paramref name="active"/> false) or reactivates (true) an organization.
    /// <list type="bullet">
    /// <item>Deactivate: <c>DeactivatedAt</c> = <paramref name="nowUtc"/>, <c>DeactivatedBy</c> =
    /// <paramref name="actorId"/>, <c>UpdatedAt</c> = now. Idempotent: an organization that is already deactivated keeps
    /// its first <c>DeactivatedAt</c> / <c>DeactivatedBy</c>.</item>
    /// <item>Reactivate: <c>DeactivatedAt</c> and <c>DeactivatedBy</c> cleared, <c>UpdatedAt</c> = now. Idempotent.</item>
    /// </list>
    /// Members, their roles and their recipes are never touched (deactivation only blocks the company admin tools,
    /// which re-read the state through <see cref="ICompanyDirectory"/>). <see cref="OrganizationWriteOutcome.NotFound"/>
    /// when it does not exist, otherwise <see cref="OrganizationWriteOutcome.Done"/>.
    /// </summary>
    /// <param name="organizationId">The organization (from the URL).</param>
    /// <param name="active">True to reactivate, false to deactivate.</param>
    /// <param name="actorId">The SuperAdmin (from the access token).</param>
    /// <param name="nowUtc">The request's "now".</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<OrganizationWriteOutcome> SetActiveAsync(
        Guid organizationId,
        bool active,
        Guid actorId,
        DateTime nowUtc,
        CancellationToken cancellationToken);

    /// <summary>
    /// Deletes an organization that has <b>no members at all</b>, in one transaction that checks and deletes (so a
    /// concurrent member insert either blocks the delete or fails on the foreign key, which is reported as
    /// <see cref="OrganizationWriteOutcome.NotEmpty"/>). <see cref="OrganizationWriteOutcome.NotFound"/> when it does not
    /// exist; <see cref="OrganizationWriteOutcome.NotEmpty"/> when any account, <b>soft-deleted ones included</b>, still
    /// has this <c>OrganizationId</c> (409 <c>organization-not-empty</c>); otherwise <see cref="OrganizationWriteOutcome.Done"/>.
    /// </summary>
    /// <param name="organizationId">The organization (from the URL).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<OrganizationWriteOutcome> DeleteIfEmptyAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the organization's Business plan columns (<c>Plan</c>, <c>BusinessKitchens</c>, <c>BusinessExpiresAt</c>) to
    /// exactly the given values and <c>UpdatedAt</c> = <see cref="OrganizationBusinessUpdate.NowUtc"/> when one of them
    /// changed; nothing else. Active and deactivated organizations alike. Called by the billing webhook (the subscription is
    /// the source of truth). <see cref="OrganizationWriteOutcome.NotFound"/> when the organization does not exist, otherwise
    /// <see cref="OrganizationWriteOutcome.Done"/>.
    /// </summary>
    /// <param name="update">The new values.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>
    /// W3c: the default body refuses, so a Business webhook fails (and the provider retries) until domain-data implements it
    /// in <c>OrganizationStore</c> (W3d).
    /// </remarks>
    Task<OrganizationWriteOutcome> SetBusinessPlanAsync(OrganizationBusinessUpdate update, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This organization store cannot change the Business plan yet.");
}

/// <summary>The Business plan columns of an organization (see <see cref="IOrganizationStore.SetBusinessPlanAsync"/>).</summary>
/// <param name="OrganizationId">The organization (from the subscription row, never from a client).</param>
/// <param name="Plan">The plan (<see cref="Domain.Organizations.OrganizationPlan.Business"/> once a Business subscription started).</param>
/// <param name="BusinessKitchens">Paid kitchens (the subscription quantity), or null.</param>
/// <param name="BusinessExpiresAt">When the Business access ends (UTC; trial or period end + grace), or null.</param>
/// <param name="NowUtc">The request's "now".</param>
public sealed record OrganizationBusinessUpdate(
    Guid OrganizationId,
    Domain.Organizations.OrganizationPlan Plan,
    int? BusinessKitchens,
    DateTime? BusinessExpiresAt,
    DateTime NowUtc);

/// <summary>How a write of <see cref="IOrganizationStore"/> ended. Nothing is written unless it is <see cref="Done"/>.</summary>
public enum OrganizationWriteOutcome
{
    /// <summary>The write happened (or there was nothing to change).</summary>
    Done = 0,

    /// <summary>No organization has that id. Maps to 404.</summary>
    NotFound = 1,

    /// <summary>Another organization has the same normalized registry id. Maps to 409 <c>registry-id-taken</c>.</summary>
    RegistryIdTaken = 2,

    /// <summary>The organization still has members (soft-deleted ones included). Maps to 409 <c>organization-not-empty</c>.</summary>
    NotEmpty = 3,
}

/// <summary>The active-state filter of the organization list. On the wire: <c>active</c>, <c>deactivated</c>, <c>all</c>.</summary>
public enum OrganizationStatusFilter
{
    /// <summary>Organizations that are not deactivated (<c>DeactivatedAt</c> null).</summary>
    Active = 0,

    /// <summary>Deactivated organizations only.</summary>
    Deactivated = 1,

    /// <summary>Every organization.</summary>
    All = 2,
}

/// <summary>The organization list query (see <see cref="IOrganizationStore.ListAsync"/>).</summary>
/// <param name="Text">
/// Free text, or null: matched (contains, case-insensitive) against <c>Name</c> and <c>RegistryId</c>, and also against
/// <c>NormalizedRegistryId</c> with <see cref="OrganizationRegistryId.Normalize"/> of the text (so "2757634-1" and
/// "27576341" find the same organization). Parameterized, never SQL built from strings.
/// </param>
/// <param name="Status">Active organizations (the default), deactivated ones, or all.</param>
/// <param name="Page">1-based page.</param>
/// <param name="PageSize">Page size (1..100, checked by the caller).</param>
public sealed record OrganizationQuery(
    string? Text,
    OrganizationStatusFilter Status,
    int Page,
    int PageSize);

/// <summary>A page of organizations.</summary>
/// <param name="Items">The page.</param>
/// <param name="TotalCount">Organizations matching the query.</param>
public sealed record OrganizationPage(IReadOnlyList<OrganizationSummary> Items, int TotalCount);

/// <summary>An organization as the list shows it.</summary>
/// <param name="Id">The organization id.</param>
/// <param name="Name">The name.</param>
/// <param name="RegistryId">The registry id as typed.</param>
/// <param name="CountryCode">The ISO 3166-1 alpha-2 country code, or null.</param>
/// <param name="CreatedAt">When it was created (UTC).</param>
/// <param name="DeactivatedAt">When it was deactivated (UTC), or null while active.</param>
/// <param name="MemberCount">Members that are not soft-deleted (company admins included).</param>
/// <param name="CompanyAdminCount">Members that are not soft-deleted and hold the <c>CompanyAdmin</c> role.</param>
public sealed record OrganizationSummary(
    Guid Id,
    string Name,
    string RegistryId,
    string? CountryCode,
    DateTime CreatedAt,
    DateTime? DeactivatedAt,
    int MemberCount,
    int CompanyAdminCount)
{
    /// <summary>True while the organization is not deactivated.</summary>
    public bool IsActive => DeactivatedAt is null;
}

/// <summary>One organization in full (see <see cref="IOrganizationStore.GetAsync"/>).</summary>
/// <param name="Id">The organization id.</param>
/// <param name="Name">The name.</param>
/// <param name="RegistryId">The registry id as typed.</param>
/// <param name="NormalizedRegistryId">The unique normalized registry id.</param>
/// <param name="CountryCode">The ISO 3166-1 alpha-2 country code, or null.</param>
/// <param name="CreatedAt">When it was created (UTC).</param>
/// <param name="CreatedBy">The SuperAdmin who created it (null when that account was erased).</param>
/// <param name="UpdatedAt">When it last changed (UTC).</param>
/// <param name="DeactivatedAt">When it was deactivated (UTC), or null while active.</param>
/// <param name="DeactivatedBy">Who deactivated it, or null.</param>
/// <param name="MemberCount">Members that are not soft-deleted (company admins included).</param>
/// <param name="DeletedMemberCount">Soft-deleted members (they still block <see cref="IOrganizationStore.DeleteIfEmptyAsync"/>).</param>
/// <param name="CompanyAdmins">
/// Every member that holds the <c>CompanyAdmin</c> role, <b>soft-deleted ones included</b> (flagged), ordered by e-mail.
/// </param>
/// <param name="Plan">The organization's paid plan (<c>Organizations.Plan</c>). domain-data fills it (W3d); defaults to None.</param>
/// <param name="BusinessKitchens">Paid kitchens (<c>Organizations.BusinessKitchens</c>), or null.</param>
/// <param name="BusinessExpiresAt">When the Business plan ends (<c>Organizations.BusinessExpiresAt</c>, UTC), or null.</param>
/// <param name="VatNumber">The EU VAT number (<c>Organizations.VatNumber</c>), or null.</param>
public sealed record OrganizationDetail(
    Guid Id,
    string Name,
    string RegistryId,
    string NormalizedRegistryId,
    string? CountryCode,
    DateTime CreatedAt,
    Guid? CreatedBy,
    DateTime UpdatedAt,
    DateTime? DeactivatedAt,
    Guid? DeactivatedBy,
    int MemberCount,
    int DeletedMemberCount,
    IReadOnlyList<CompanyAdminRecord> CompanyAdmins,
    Domain.Organizations.OrganizationPlan Plan = Domain.Organizations.OrganizationPlan.None,
    int? BusinessKitchens = null,
    DateTime? BusinessExpiresAt = null,
    string? VatNumber = null)
{
    /// <summary>True while the organization is not deactivated.</summary>
    public bool IsActive => DeactivatedAt is null;
}

/// <summary>A company admin of an organization.</summary>
/// <param name="UserId">The account id.</param>
/// <param name="Email">The e-mail.</param>
/// <param name="DisplayName">The display name, or null.</param>
/// <param name="DeletedAt">When the account was soft-deleted (UTC), or null.</param>
public sealed record CompanyAdminRecord(Guid UserId, string Email, string? DisplayName, DateTime? DeletedAt)
{
    /// <summary>True when the account is soft-deleted.</summary>
    public bool IsDeleted => DeletedAt is not null;
}

/// <summary>A new organization (see <see cref="IOrganizationStore.CreateAsync"/>).</summary>
/// <param name="Id">The new id (a fresh <see cref="Guid"/> from the caller).</param>
/// <param name="Name">The name (trimmed, 1–120 chars).</param>
/// <param name="RegistryId">The registry id as typed (trimmed, 1–32 chars, non-empty when normalized).</param>
/// <param name="CountryCode">The upper-case ISO 3166-1 alpha-2 code, or null.</param>
/// <param name="CreatedBy">The SuperAdmin (from the access token).</param>
/// <param name="NowUtc">The request's "now".</param>
/// <param name="VatNumber">The normalized EU VAT number, or null.</param>
public sealed record NewOrganization(
    Guid Id,
    string Name,
    string RegistryId,
    string? CountryCode,
    Guid CreatedBy,
    DateTime NowUtc,
    string? VatNumber = null);

/// <summary>New values for an organization (see <see cref="IOrganizationStore.UpdateAsync"/>).</summary>
/// <param name="OrganizationId">The organization (from the URL).</param>
/// <param name="Name">The name (trimmed, 1–120 chars).</param>
/// <param name="RegistryId">The registry id as typed (trimmed, 1–32 chars, non-empty when normalized).</param>
/// <param name="CountryCode">The upper-case ISO 3166-1 alpha-2 code, or null (clears it).</param>
/// <param name="NowUtc">The request's "now".</param>
/// <param name="VatNumber">The normalized EU VAT number, or null (clears it).</param>
public sealed record OrganizationUpdate(
    Guid OrganizationId,
    string Name,
    string RegistryId,
    string? CountryCode,
    DateTime NowUtc,
    string? VatNumber = null);

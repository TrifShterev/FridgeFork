using FridgeFork.Application.Abstractions.Admin;

namespace FridgeFork.Application.Abstractions.Companies;

/// <summary>
/// The <c>CompanyAdmin</c> Identity role of an account (outside the role ladder) and its company user limit. Implemented
/// by application-api in <c>Infrastructure/Auth</c> (<c>IdentityUserAdministration</c>), registered <b>scoped</b> by
/// <c>AddAuth()</c>. Who may do this (the SuperAdmin) and on which organization is the caller's job; the caller also ends
/// the sessions and audits.
/// </summary>
public interface ICompanyAdminRoles
{
    /// <summary>
    /// Gives (<paramref name="isCompanyAdmin"/> true) or takes away (false) the <c>CompanyAdmin</c> role, in one
    /// transaction, with a new security stamp when it changed. Only that role changes: the ladder roles,
    /// <c>ProExpiresAt</c> and <c>OrganizationId</c> stay as they are. Idempotent. Returns the account after the change,
    /// or null when it does not exist.
    /// </summary>
    /// <param name="userId">The account.</param>
    /// <param name="isCompanyAdmin">True to give the role, false to take it away.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<ManagedUser?> SetCompanyAdminAsync(Guid userId, bool isCompanyAdmin, CancellationToken cancellationToken);

    /// <summary>
    /// Stores how many live accounts the company admin <paramref name="userId"/> may create
    /// (<c>ApplicationUser.CompanyUserLimit</c>). Serialized with <see cref="IUserAdministration.CreateAsync"/>'s seat check
    /// (it locks the same row). No security stamp change: sessions stay. Returns the limit before the change (a stored
    /// null counts as 0), or null when the account does not exist.
    /// </summary>
    /// <param name="userId">The company admin.</param>
    /// <param name="limit">0..<see cref="CompanyUserLimits.Max"/> (the caller validates it).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<int?> SetCompanyUserLimitAsync(Guid userId, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// The seat quota of each account among <paramref name="companyAdminIds"/>, in <b>one</b> query: its stored limit (null
    /// counts as 0) and how many live accounts (<c>DeletedAt</c> null) it created (<c>CreatedBy</c>). Unknown ids are
    /// missing from the result.
    /// </summary>
    /// <param name="companyAdminIds">The accounts (duplicates ignored).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyDictionary<Guid, CompanyUserQuota>> GetCompanyUserQuotasAsync(IEnumerable<Guid> companyAdminIds, CancellationToken cancellationToken);
}

/// <summary>A company admin's seats.</summary>
/// <param name="Limit">How many live accounts it may create (a stored null counts as 0).</param>
/// <param name="Used">Live accounts (not soft-deleted) it created. May exceed <paramref name="Limit"/> after a restore or a lowered limit.</param>
public sealed record CompanyUserQuota(int Limit, int Used)
{
    /// <summary>No quota at all (an unknown account): fail closed.</summary>
    public static CompanyUserQuota None { get; } = new(0, 0);

    /// <summary>True while another account may be created (<see cref="Used"/> &lt; <see cref="Limit"/>).</summary>
    public bool CanCreate => Used < Limit;
}

/// <summary>The bounds of a company admin's user limit (also the database check constraint).</summary>
public static class CompanyUserLimits
{
    /// <summary>The smallest limit (no member may be created).</summary>
    public const int Min = 0;

    /// <summary>The largest limit.</summary>
    public const int Max = 10_000;
}

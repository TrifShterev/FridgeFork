using FridgeFork.Application.Abstractions.Admin;

namespace FridgeFork.Application.Abstractions.Companies;

/// <summary>
/// The <c>CompanyAdmin</c> Identity role of an account (outside the role ladder). Implemented by application-api in
/// <c>Infrastructure/Auth</c> (<c>IdentityUserAdministration</c>), registered <b>scoped</b> by <c>AddAuth()</c>. Who may
/// do this (the SuperAdmin) and on which organization is the caller's job; the caller also ends the sessions and audits.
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
}

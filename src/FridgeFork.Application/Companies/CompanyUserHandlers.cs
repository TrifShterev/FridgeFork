using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Saved;
using FridgeFork.Application.Admin.Organizations;
using FridgeFork.Application.Admin.Users;
using FridgeFork.Application.Billing;
using FridgeFork.Application.Ratings;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Companies;

/// <summary>
/// Use case: the company admin's organization (<c>GET /company</c>), with its member counts and the caller's own seat
/// quota (limit, live accounts created, whether another may be created).
/// </summary>
public sealed class GetMyCompanyHandler(
    IOrganizationStore organizations,
    ICompanyDirectory directory,
    ICompanyAdminRoles companyAdmins,
    ICurrentUser caller)
{
    public async Task<CompanyDto> HandleAsync(CancellationToken cancellationToken)
    {
        var actor = await caller.RequireCompanyAdminAsync(directory, cancellationToken);
        var organization = await organizations.GetAsync(actor.OrganizationId, cancellationToken)
            ?? throw new EntityNotFoundException("Organization", actor.OrganizationId.ToString());
        var quotas = await companyAdmins.GetCompanyUserQuotasAsync([actor.ActorId], cancellationToken);
        var quota = quotas.TryGetValue(actor.ActorId, out var found) ? found : CompanyUserQuota.None;
        return new CompanyDto(
            organization.Id,
            organization.Name,
            organization.RegistryId,
            organization.CountryCode,
            organization.MemberCount,
            organization.CompanyAdmins.Count(a => !a.IsDeleted),
            quota.Limit,
            quota.Used,
            quota.CanCreate);
    }
}

/// <summary>
/// Use case: the members of the caller's company (the caller and other company admins included, flagged), filtered by
/// text and status, ordered by e-mail, paged. Only the caller's organization is ever listed.
/// </summary>
public sealed class ListCompanyUsersHandler(IUserAdministration users, ICompanyDirectory directory, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<CompanyUserListResponse> HandleAsync(CompanyUserListRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = await caller.RequireCompanyAdminAsync(directory, cancellationToken);
        var page = request.Page ?? 1;
        var pageSize = request.PageSize ?? CompanyUserListRequest.DefaultPageSize;
        var text = string.IsNullOrWhiteSpace(request.Q) ? null : request.Q.Trim();
        var result = await users.ListAsync(
            new ManagedUserQuery(text, null, page, pageSize, null, request.Status ?? UserStatusFilter.Active, actor.OrganizationId),
            cancellationToken);
        var now = timeProvider.GetUtcNow();
        return new CompanyUserListResponse(
            [.. result.Items.Where(u => u.OrganizationId == actor.OrganizationId).Select(u => CompanyUserDto.From(u, actor.ActorId, now))],
            page,
            pageSize,
            result.TotalCount);
    }
}

/// <summary>Use case: one member of the caller's company (active or soft-deleted). 404 for anyone else.</summary>
public sealed class GetCompanyUserHandler(IUserAdministration users, ICompanyDirectory directory, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<CompanyUserDto> HandleAsync(CompanyMemberQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var actor = await caller.RequireCompanyAdminAsync(directory, cancellationToken);
        var user = await actor.RequireMemberAccountAsync(directory, users, query.UserId, cancellationToken);
        return CompanyUserDto.From(user, actor.ActorId, timeProvider.GetUtcNow());
    }
}

/// <summary>
/// Use case: a company admin creates an account in their own company: a confirmed e-mail, the chosen plan (User, Pro or
/// Premium) with <b>no expiry</b>, and the organization set. The caller is recorded as its creator, and the creation
/// counts against the caller's user limit atomically (409 <c>company-user-limit-reached</c> with <c>limit</c> and
/// <c>used</c> when all seats are taken; nothing is written). 409 <c>email-taken</c>; 400 on <c>password</c> when the policy
/// rejects it. Existing accounts can never be attached to a company. Audited (<c>company.users.create</c>; never the
/// e-mail or password).
/// </summary>
public sealed class CreateCompanyUserHandler(
    IUserAdministration users,
    ICompanyDirectory directory,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider,
    Users.PlansOptions? plans = null)
{
    public async Task<CompanyUserDto> HandleAsync(CreateCompanyUserRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = await caller.RequireCompanyAdminAsync(directory, cancellationToken);
        var level = request.Plan.ToLevel();
        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? null : request.DisplayName.Trim();
        var result = await users.CreateAsync(
            new NewManagedUser(
                request.Email.Trim(),
                displayName,
                level,
                request.Password,
                null,
                actor.OrganizationId,
                CreatedBy: actor.ActorId,
                EnforceCreatorLimit: true,
                CountryCode: Users.PriceRegions.NormalizeCountry(request.CountryCode),
                PriceRegion: (plans ?? new Users.PlansOptions()).RegionForCountry(Users.PriceRegions.NormalizeCountry(request.CountryCode))),
            cancellationToken);
        var user = CompanyUserCreation.Require(result);

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.CompanyUserCreate,
                "User",
                user.Id.ToString(),
                actor.Ip,
                actor.Details(new(StringComparer.Ordinal) { ["plan"] = level.WireName() })),
            cancellationToken);

        return CompanyUserDto.From(user, actor.ActorId, timeProvider.GetUtcNow());
    }
}

/// <summary>
/// Use case: a company admin changes a member's plan (User, Pro or Premium; no expiry). Not on themself (403
/// <c>cannot-manage-self</c>), another company admin (403 <c>user-not-manageable</c>) or a soft-deleted member (409
/// <c>user-deleted</c>); 404 outside the company. Only the ladder roles change (the <c>CompanyAdmin</c> role of anyone is
/// never touched) and a pending plan request is cleared. Every session of the member ends at once, and their saves,
/// fridges and menus are synced with the new plan right away (a downgrade hides extras, an upgrade restores them).
/// Audited (<c>company.users.plan-changed</c>, levels before and after).
/// </summary>
public sealed class ChangeCompanyUserPlanHandler(
    IUserAdministration users,
    ICompanyDirectory directory,
    ISavedItemsStore savedItems,
    IRefreshTokenStore refreshTokens,
    ISessionActivity sessions,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<CompanyUserDto> HandleAsync(ChangeCompanyUserPlanCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await caller.RequireCompanyAdminAsync(directory, cancellationToken);
        var target = await actor.RequireMemberAccountAsync(directory, users, command.UserId, cancellationToken);
        CompanyAccess.EnsureCanWrite(actor, target);

        var now = timeProvider.GetUtcNow();
        var before = CompanyAccess.EffectiveLevel(target, now.UtcDateTime);
        var level = command.Body.Plan.ToLevel();
        var updated = await users.SetRoleAsync(command.UserId, level, proExpiresAt: null, clearPlanRequest: true, cancellationToken)
            ?? throw new EntityNotFoundException("User", command.UserId.ToString());
        var ended = await ChangeUserRoleHandler.EndAllSessionsAsync(refreshTokens, sessions, command.UserId, now.UtcDateTime, cancellationToken);
        // A Business organization keeps every member on the Business tier, whatever the member's own plan.
        var syncLevel = new Users.EffectivePlan(level, actor.BusinessActiveAt(now)).FeatureLevel;
        await savedItems.SyncPlanAsync(command.UserId, syncLevel, now.UtcDateTime, cancellationToken);

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.CompanyUserPlanChanged,
                "User",
                command.UserId.ToString(),
                actor.Ip,
                actor.Details(new(StringComparer.Ordinal)
                {
                    ["from"] = before.WireName(),
                    ["to"] = level.WireName(),
                    ["sessionsEnded"] = ended,
                })),
            cancellationToken);

        return CompanyUserDto.From(updated, actor.ActorId, now);
    }
}

/// <summary>
/// Use case: a company admin soft-deletes a member: the account keeps its data but can no longer sign in, and every
/// session ends at once. Not on themself (403), another company admin (403) or an already deleted member (409
/// <c>user-deleted</c>); 404 outside the company. Restore and erase stay with the SuperAdmin. Audited
/// (<c>company.users.soft-delete</c>). The member's votes stop counting, so the in-memory rating totals are reloaded. Members
/// cannot buy a personal plan; should one renew all the same, it is stopped first (<see cref="AccountRenewals"/>; when the payment
/// provider fails, nothing is deleted) and the member is told by e-mail.
/// </summary>
public sealed class SoftDeleteCompanyUserHandler(
    IUserAdministration users,
    ICompanyDirectory directory,
    IRefreshTokenStore refreshTokens,
    ISessionActivity sessions,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider,
    AccountRenewals renewals,
    RecipeTotalsReloader? totals = null)
{
    public async Task HandleAsync(CompanyMemberQuery command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = await caller.RequireCompanyAdminAsync(directory, cancellationToken);
        var target = await actor.RequireMemberAccountAsync(directory, users, command.UserId, cancellationToken);
        CompanyAccess.EnsureCanWrite(actor, target);

        var stopped = await renewals.StopAsync(command.UserId, actor.ActorId, actor.Ip, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        _ = await users.SoftDeleteAsync(command.UserId, actor.ActorId, now, cancellationToken)
            ?? throw new EntityNotFoundException("User", command.UserId.ToString());
        var ended = await ChangeUserRoleHandler.EndAllSessionsAsync(refreshTokens, sessions, command.UserId, now, cancellationToken);
        if (totals is not null)
        {
            await totals.ReloadAsync();
        }

        await audit.WriteAsync(
            new AuditEntry(
                actor.ActorId,
                AuditActions.CompanyUserSoftDelete,
                "User",
                command.UserId.ToString(),
                actor.Ip,
                actor.Details(new(StringComparer.Ordinal)
                {
                    ["role"] = target.Level.WireName(),
                    ["sessionsEnded"] = ended,
                })),
            cancellationToken);
        await renewals.NotifyAsync(stopped, cancellationToken);
    }
}

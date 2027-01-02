using FluentValidation;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Admin.Users;
using FridgeFork.Application.Billing;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Admin.Organizations;

/// <summary>The body of <c>PUT /api/v1/admin/organizations/{id}/company-admins/{userId}</c>.</summary>
/// <param name="UserLimit">
/// Required: how many live accounts the Owner may have as users, 0–10000. Users taken over from a former Owner may put the
/// count above it; that only blocks new accounts.
/// </param>
/// <param name="ReplaceUserId">
/// The present Owner this user replaces: they lose the role in the same step and become an ordinary user of the company. Null
/// only adds an Owner.
/// </param>
public sealed record AssignCompanyAdminRequest(
    [property: System.Text.Json.Serialization.JsonRequired] int UserLimit,
    Guid? ReplaceUserId = null);

/// <summary>Rules for <see cref="AssignCompanyAdminRequest"/>.</summary>
public sealed class AssignCompanyAdminRequestValidator : AbstractValidator<AssignCompanyAdminRequest>
{
    public AssignCompanyAdminRequestValidator()
    {
        RuleFor(r => r.UserLimit).InclusiveBetween(CompanyUserLimits.Min, CompanyUserLimits.Max);
        RuleFor(r => r.ReplaceUserId).NotEqual(Guid.Empty).When(r => r.ReplaceUserId is not null);
    }
}

/// <summary>A member who becomes an Owner: the route's ids and the body.</summary>
/// <param name="OrganizationId">The organization (route).</param>
/// <param name="UserId">The member (route; never trusted).</param>
/// <param name="Body">The user limit and whom they replace.</param>
public sealed record AssignCompanyAdminCommand(Guid OrganizationId, Guid UserId, AssignCompanyAdminRequest Body);

/// <summary>Rules for <see cref="AssignCompanyAdminCommand"/> (the body is validated on its own).</summary>
public sealed class AssignCompanyAdminCommandValidator : AbstractValidator<AssignCompanyAdminCommand>
{
    public AssignCompanyAdminCommandValidator()
    {
        RuleFor(c => c.OrganizationId).NotEmpty();
        RuleFor(c => c.UserId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.ReplaceUserId).NotEqual(c => c.UserId)
            .WithMessage("An Owner cannot replace themselves.")
            .OverridePropertyName("replaceUserId").When(c => c.Body is not null);
    }
}

/// <summary>
/// Use case (SuperAdmin): make a live member of the organization an Owner, also a former one, and with <c>replaceUserId</c>
/// take the role from the Owner they replace. Everything about the accounts, the users they have and the Business subscription
/// rows is one transaction (<see cref="ICompanyAdminRoles.ChangeOwnersAsync"/>); then both people's sessions end and the
/// payment provider gets the holder's e-mail (<see cref="BusinessHolderSync"/>; a failure there is only logged).
/// <para>
/// Repeatable: the same call again finds nothing to change, sends the e-mail to the provider once more and answers 200.
/// Called for somebody who is an Owner already it sets the user limit. 404 unless the accounts are members of this
/// organization; 409 <c>user-deleted</c>. Audited (<c>company-admins.assign</c>, <c>company-admins.revoke</c> for the replaced
/// one; <c>company-admins.user-limit-changed</c> when only the limit changed).
/// </para>
/// </summary>
public sealed class AssignCompanyAdminHandler(
    IOrganizationStore organizations,
    ICompanyAdminRoles companyAdmins,
    BusinessHolderSync holders,
    ISessionActivity sessions,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<OrganizationDetailDto> HandleAsync(AssignCompanyAdminCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireSuperAdmin();
        await OwnerChanges.ApplyAsync(
            companyAdmins,
            holders,
            sessions,
            timeProvider,
            new OwnerChange(
                command.OrganizationId,
                actor.ActorId,
                facts => OwnerChanges.Audit(actor, command.OrganizationId, facts, command.UserId, command.Body.UserLimit, command.Body.ReplaceUserId),
                command.UserId,
                command.Body.UserLimit,
                command.Body.ReplaceUserId),
            cancellationToken);
        return await OrganizationWrites.ReadAsync(organizations, companyAdmins, command.OrganizationId, cancellationToken);
    }
}

/// <summary>
/// Use case (SuperAdmin): take the Owner role away. The account stays a member of the organization with its plan, and the
/// SuperAdmin can then give it any user plan; its user limit is cleared and every session ends at once, so the company tools
/// close (they also re-check the role on every request). While another live Owner remains, the longest-serving one takes over
/// the users and, when the revoked one held it, the Business subscription. 404 unless the account is an Owner of this
/// organization; 409 <c>last-owner-with-subscription</c> when nobody would be left while a Business subscription runs.
/// Audited (<c>company-admins.revoke</c>).
/// </summary>
public sealed class RevokeCompanyAdminHandler(
    ICompanyAdminRoles companyAdmins,
    BusinessHolderSync holders,
    ISessionActivity sessions,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task HandleAsync(RevokeCompanyAdminCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireSuperAdmin();
        await OwnerChanges.ApplyAsync(
            companyAdmins,
            holders,
            sessions,
            timeProvider,
            new OwnerChange(
                command.OrganizationId,
                actor.ActorId,
                facts => OwnerChanges.Audit(actor, command.OrganizationId, facts, named: null, userLimit: 0, command.UserId),
                RevokeUserId: command.UserId),
            cancellationToken);
    }
}

/// <summary>The steps and audit rows shared by naming and revoking an Owner.</summary>
internal static class OwnerChanges
{
    /// <summary>
    /// The account change, the end of the sessions, and the subscription's holder, while the webhooks of the company's provider
    /// customer wait. Once the accounts are saved nothing may stop the rest, so the client's cancellation no longer applies.
    /// </summary>
    public static Task ApplyAsync(
        ICompanyAdminRoles companyAdmins,
        BusinessHolderSync holders,
        ISessionActivity sessions,
        TimeProvider timeProvider,
        OwnerChange change,
        CancellationToken cancellationToken) =>
        holders.RunExclusiveAsync(
            change.OrganizationId,
            async ct =>
            {
                var result = await companyAdmins.ChangeOwnersAsync(change, ct);
                var now = timeProvider.GetUtcNow().UtcDateTime;
                foreach (var session in result.EndedSessions)
                {
                    sessions.End(session, now);
                }

                return await holders.EnsureAsync(
                    change.OrganizationId, CancellationToken.None, change.NameUserId, alreadyMoved: result.SubscriptionsMoved > 0);
            },
            cancellationToken);

    /// <summary>The audit rows of a change (ids and counts only).</summary>
    public static IReadOnlyList<AuditEntry> Audit(
        ActorContext actor, Guid organizationId, OwnerChangeFacts facts, Guid? named, int userLimit, Guid? replaced)
    {
        List<AuditEntry> rows = [];
        if (named is { } namedId)
        {
            // Nobody new, but the subscription came back to a live Owner (a repair): that belongs to the named one too.
            if (facts.Named || facts.SubscriptionsMoved > 0)
            {
                rows.Add(Row(AuditActions.CompanyAdminAssign, namedId, new(StringComparer.Ordinal)
                {
                    ["organizationId"] = organizationId,
                    ["planBefore"] = facts.LevelBefore?.WireName(),
                    ["userLimitBefore"] = facts.UserLimitBefore,
                    ["userLimit"] = userLimit,
                    ["replacedUserId"] = facts.Revoked ? replaced : null,
                    ["accountsMoved"] = facts.AccountsMoved,
                    ["subscriptionsMoved"] = facts.SubscriptionsMoved,
                    ["sessionsEnded"] = facts.NamedSessionsEnded,
                }));
            }
            else if ((facts.UserLimitBefore ?? 0) != userLimit)
            {
                rows.Add(Row(AuditActions.CompanyAdminUserLimitChanged, namedId, new(StringComparer.Ordinal)
                {
                    ["organizationId"] = organizationId,
                    ["from"] = facts.UserLimitBefore ?? 0,
                    ["to"] = userLimit,
                }));
            }
        }

        if (facts.Revoked && replaced is { } revokedId)
        {
            rows.Add(Row(AuditActions.CompanyAdminRevoke, revokedId, new(StringComparer.Ordinal)
            {
                ["organizationId"] = organizationId,
                ["successorId"] = facts.SuccessorId,
                ["accountsMoved"] = facts.AccountsMoved,
                ["subscriptionsMoved"] = facts.SubscriptionsMoved,
                ["sessionsEnded"] = facts.RevokedSessionsEnded,
            }));
        }

        return rows;

        AuditEntry Row(string action, Guid userId, Dictionary<string, object?> details) =>
            new(actor.ActorId, action, "User", userId.ToString(), actor.Ip, OrganizationWrites.Json(details));
    }
}

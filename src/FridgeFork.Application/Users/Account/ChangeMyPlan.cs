using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Billing;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users.Security;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users.Account;

/// <summary>The plan a Pro or Premium account can move down to by itself. On the wire: <c>free</c>, <c>pro</c>.</summary>
public enum DowngradePlan
{
    /// <summary>Cancel the paid plan: back to a free account.</summary>
    Free = 0,

    /// <summary>From Premium down to Pro (the plan end date stays).</summary>
    Pro = 1,
}

/// <summary>A self-service downgrade (<c>PUT /api/v1/me/plan</c>).</summary>
/// <param name="Plan"><c>free</c> (cancel Pro or Premium) or <c>pro</c> (Premium → Pro).</param>
public sealed record ChangeMyPlanRequest(DowngradePlan Plan);

/// <summary>Rules for <see cref="ChangeMyPlanRequest"/>.</summary>
public sealed class ChangeMyPlanRequestValidator : AbstractValidator<ChangeMyPlanRequest>
{
    public ChangeMyPlanRequestValidator()
    {
        RuleFor(r => r.Plan).IsInEnum();
    }
}

/// <summary>
/// Use case: a Pro or Premium account cancels its plan (<c>free</c>) or moves from Premium down to Pro (<c>pro</c>), at
/// once. No payment is refunded here. When the plan comes from a running Stripe / fake subscription, the change goes
/// through <see cref="SubscriptionPlanChanges"/> instead: free stops the renewal (the plan stays to the period end),
/// Premium → Pro applies from the next renewal (409 <c>subscription-canceled</c> when the subscription is already
/// cancelled), a prepaid year answers 409 <c>subscription-not-renewing</c>.
/// <list type="bullet">
/// <item>A company member's plan is managed by its company admin: 403 <c>plan-managed-by-company</c>.</item>
/// <item>Only an account whose <b>effective</b> plan is Pro or Premium may do this: anyone else (free, an expired plan,
/// Admin and above) gets 403 <c>plan-not-applicable</c>.</item>
/// <item>The target must be below the current plan: <c>pro</c> from Pro is 400 on <c>plan</c> (there is no self-service
/// upgrade).</item>
/// <item>Premium → Pro keeps <c>ProExpiresAt</c>; → free clears it. A pending plan request stays.</item>
/// <item>The account's other sessions end (refresh tokens revoked, access tokens rejected at once); the current one
/// continues, and the web app refreshes it so the new token carries the new level.</item>
/// <item>Saved recipes and menus over the new plan are not touched here: the next saved-items call hides them lazily
/// (<c>SavedItemsPlanSync</c>), and they come back on a later upgrade.</item>
/// <item>Audited as <c>account.plan-downgraded</c> with the levels before and after.</item>
/// </list>
/// </summary>
public sealed class ChangeMyPlanHandler(
    IUserAdministration users,
    IRefreshTokenStore refreshTokens,
    ISessionActivity sessions,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider,
    SubscriptionPlanChanges? subscriptions = null)
{
    public async Task HandleAsync(ChangeMyPlanRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = caller.RequireSignedIn();
        var account = await users.FindAsync(userId, cancellationToken) ?? throw new AccessDeniedException(isAuthenticated: false);
        if (account.IsOrganizationMember)
        {
            throw new ActionForbiddenException(ForbiddenCodes.PlanManagedByCompany, "The company admin manages this account's plan.");
        }

        var current = caller.Level();
        if (current is not (RoleLevel.Pro or RoleLevel.Premium))
        {
            throw new ActionForbiddenException(ForbiddenCodes.PlanNotApplicable, "Only a Pro or Premium plan can be changed here.");
        }

        var target = request.Plan == DowngradePlan.Pro ? RoleLevel.Pro : RoleLevel.User;
        if (target >= current)
        {
            throw new ValidationException([new ValidationFailure("plan", "'plan' must be below the current plan.")]);
        }

        // A plan paid through a running subscription changes at the provider: free = renewal stops (access to the period
        // end), Premium → Pro = from the next renewal. Manually granted plans continue below.
        if (subscriptions is not null && await subscriptions.TryDowngradeAsync(userId, target, caller.IpAddress, cancellationToken))
        {
            return;
        }

        var proExpiresAt = target == RoleLevel.Pro ? account.ProExpiresAt : null;
        _ = await users.SetRoleAsync(userId, target, proExpiresAt, clearPlanRequest: false, cancellationToken)
            ?? throw new AccessDeniedException(isAuthenticated: false);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var ended = await SecuritySteps.EndOtherSessionsAsync(refreshTokens, sessions, caller, userId, now, cancellationToken);

        await audit.WriteAsync(
            new AuditEntry(
                userId,
                AuditActions.PlanDowngraded,
                "User",
                userId.ToString(),
                caller.IpAddress,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["from"] = JsonNamingPolicy.CamelCase.ConvertName(current.ToString()),
                    ["to"] = JsonNamingPolicy.CamelCase.ConvertName(target.ToString()),
                    ["proExpiresAt"] = Utc.From(proExpiresAt),
                    ["sessionsEnded"] = ended,
                })),
            cancellationToken);
    }
}

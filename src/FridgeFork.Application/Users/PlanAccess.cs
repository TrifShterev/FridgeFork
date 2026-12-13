using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Organizations;

namespace FridgeFork.Application.Users;

/// <summary>
/// The plan an account effectively has: its place on the role ladder plus, for an account of an organization with an
/// active <b>Business</b> plan, the Business tier (plan §5.2). Business is a property of the organization, not a role:
/// every member account (kitchen) and the company admin of a Business organization get the Business limits
/// (<see cref="PlanLimitsOptions.Business"/>) and Premium's features (print any recipe, unlimited SnapMyFridge, the Smart
/// Shopping Basket by the usual switch). Every plan-limit check goes through this record, never through the bare level.
/// </summary>
/// <param name="Level">The ladder level (from the token or the account's effective roles).</param>
/// <param name="Business">The account belongs to an active Business organization now (<see cref="BusinessAccess.IsActive(OrganizationPlan, bool, DateTimeOffset?, DateTimeOffset)"/>).</param>
public sealed record EffectivePlan(RoleLevel Level, bool Business = false)
{
    /// <summary>True when the Business tier applies: a signed-in account of an active Business organization.</summary>
    public bool IsBusiness => Business && Level >= RoleLevel.User;

    /// <summary>
    /// The level the <b>features</b> follow (printing, SnapMyFridge, the Smart Shopping Basket, the saved-items plan sync):
    /// at least Premium for a Business account, else <see cref="Level"/>.
    /// </summary>
    public RoleLevel FeatureLevel => IsBusiness && Level < RoleLevel.Premium ? RoleLevel.Premium : Level;

    /// <summary>A plan from the ladder level only (no organization plan).</summary>
    public static EffectivePlan Of(RoleLevel level) => new(level);

    /// <summary>The plan of a loaded account (<see cref="UserAccount.BusinessPlanActive"/> was computed when it was read).</summary>
    public static EffectivePlan For(UserAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return new EffectivePlan(account.Level, account.BusinessPlanActive);
    }
}

/// <summary>The Business plan rule of an organization.</summary>
public static class BusinessAccess
{
    /// <summary>
    /// True when an organization's Business plan gives access now: <c>Plan</c> = Business, the organization is active (not
    /// deactivated) and <c>BusinessExpiresAt</c> is set and later than <paramref name="now"/>.
    /// </summary>
    public static bool IsActive(OrganizationPlan plan, bool organizationActive, DateTimeOffset? businessExpiresAt, DateTimeOffset now) =>
        plan == OrganizationPlan.Business && organizationActive && businessExpiresAt is { } expires && expires > now;

    /// <summary><see cref="IsActive(OrganizationPlan, bool, DateTimeOffset?, DateTimeOffset)"/> for a membership read from the directory.</summary>
    public static bool IsActive(CompanyMembership? membership, DateTimeOffset now) =>
        membership is not null && IsActive(membership.Plan, membership.IsActive, membership.BusinessExpiresAt, now);

    /// <summary><see cref="IsActive(OrganizationPlan, bool, DateTimeOffset?, DateTimeOffset)"/> for a company admin's organization.</summary>
    public static bool IsActive(CompanyAdminContext? context, DateTimeOffset now) =>
        context is not null && IsActive(context.Plan, context.OrganizationActive, context.BusinessExpiresAt, now);
}

/// <summary>
/// The signed-in caller's <see cref="EffectivePlan"/>, resolved once per request (scoped). The level comes from the access
/// token (an expired Pro or Premium has no paid claim); the Business part is read fresh from the database through
/// <see cref="ICompanyDirectory.OrganizationOfAsync"/> (there is no organization claim in the token), so a Business plan
/// that ends or an organization that is deactivated takes effect on the next request. Admin and above, and guests, skip
/// the lookup (Admin is unlimited anyway; a guest has no plan).
/// </summary>
public sealed class PlanAccessResolver(ICurrentUser caller, ICompanyDirectory directory, TimeProvider timeProvider)
{
    private EffectivePlan? _resolved;

    /// <summary>The caller's plan (guests: <see cref="RoleLevel.None"/>, no Business).</summary>
    public async Task<EffectivePlan> ResolveAsync(CancellationToken cancellationToken)
    {
        if (_resolved is { } done)
        {
            return done;
        }

        var level = caller.Level();
        var business = false;
        if (level is >= RoleLevel.User and < RoleLevel.Admin && caller.IsAuthenticated && caller.UserId is { } userId)
        {
            var membership = await directory.OrganizationOfAsync(userId, cancellationToken);
            business = BusinessAccess.IsActive(membership, timeProvider.GetUtcNow());
        }

        _resolved = new EffectivePlan(level, business);
        return _resolved;
    }
}

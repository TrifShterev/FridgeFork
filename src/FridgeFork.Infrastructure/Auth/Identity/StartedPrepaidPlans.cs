using FridgeFork.Application.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Auth.Identity;

/// <summary>
/// Reads the paid prepaid years that have started by the clock but were not recorded by the billing job yet, for the account
/// mappers. The rule itself is <see cref="PrepaidYears"/>; the SQL only narrows the rows down (index on <c>UserId</c>).
/// </summary>
internal static class StartedPrepaidPlans
{
    /// <summary>
    /// The plan per account. An account the billing job would not grant a plan is absent: soft-deleted, in an organization,
    /// or Admin and above (<paramref name="storedLevel"/>).
    /// </summary>
    public static async Task<Dictionary<Guid, PrepaidPlan>> ReadAsync(
        FridgeForkDbContext db,
        IEnumerable<ApplicationUser> accounts,
        Func<ApplicationUser, RoleLevel> storedLevel,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var ids = accounts
            .Where(u => u.DeletedAt is null && u.OrganizationId is null && storedLevel(u) < RoleLevel.Admin)
            .Select(u => u.Id)
            .ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var rows = await db.Subscriptions.AsNoTracking()
            .Where(s => ids.Contains(s.UserId)
                && s.Status == SubscriptionStatus.PendingStart
                && s.RenewalMode == RenewalMode.Prepaid
                && s.OrganizationId == null
                && s.ServiceStartsAt != null && s.ServiceStartsAt <= nowUtc)
            .Select(s => new
            {
                Subscription = s,
                Initial = db.SubscriptionPayments.FirstOrDefault(p => p.SubscriptionId == s.Id && p.IsInitial),
            })
            .ToListAsync(cancellationToken);

        var plans = new Dictionary<Guid, PrepaidPlan>();
        foreach (var group in rows.GroupBy(r => r.Subscription.UserId))
        {
            if (PrepaidYears.StartedPlan(group.Select(r => (r.Subscription, r.Initial)), nowUtc) is { } plan)
            {
                plans[group.Key] = plan;
            }
        }

        return plans;
    }
}

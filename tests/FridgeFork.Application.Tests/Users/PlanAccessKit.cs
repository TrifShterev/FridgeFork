using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Tests.Companies;
using FridgeFork.Application.Tests.Spins;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Organizations;

namespace FridgeFork.Application.Tests.Users;

/// <summary>Builds the <see cref="PlanAccessResolver"/> the plan-aware handlers take, over the in-memory company directory.</summary>
internal static class PlanAccessKit
{
    public static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A resolver for <paramref name="caller"/>: no organization, unless <paramref name="membership"/> is given.</summary>
    public static PlanAccessResolver For(ICurrentUser caller, CompanyMembership? membership = null, DateTimeOffset? now = null)
    {
        var directory = new FakeCompanyDirectory();
        if (membership is not null && caller.UserId is { } id)
        {
            directory.Memberships[id] = membership;
        }

        return new PlanAccessResolver(caller, directory, new FixedUtcClock(now ?? Now));
    }

    /// <summary>A membership of an organization with a Business plan that ends at <paramref name="expiresAt"/>.</summary>
    public static CompanyMembership Business(DateTimeOffset? expiresAt, bool active = true, bool companyAdmin = false, OrganizationPlan plan = OrganizationPlan.Business) =>
        new(Guid.Parse("c0c0c0c0-0000-4000-8000-000000000001"), "Kitchens", active, companyAdmin, plan, 3, expiresAt);
}

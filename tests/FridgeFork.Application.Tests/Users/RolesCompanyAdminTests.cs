using FridgeFork.Application.Tests.Companies;
using FridgeFork.Domain.Common;
using static FridgeFork.Application.Tests.Companies.CompanyTestData;

namespace FridgeFork.Application.Tests.Users;

/// <summary>CompanyAdmin sits outside the ladder: it is never a level, and no plan or role operation drops or raises it.</summary>
public sealed class RolesCompanyAdminTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void TheRoleName_IsCompanyAdmin() => Roles.CompanyAdmin.ShouldBe("CompanyAdmin");

    [Fact]
    public void CompanyAdminAlone_IsNoLadderLevel() =>
        Roles.LevelOf([Roles.CompanyAdmin]).ShouldBe(RoleLevel.None);

    [Theory]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    public void ACompanyAdminRoleNextToALadderRole_DoesNotChangeTheLevel(RoleLevel level) =>
        Roles.LevelOf([.. Roles.StoredRolesFor(level), Roles.CompanyAdmin]).ShouldBe(level);

    [Fact]
    public void ACompanyAdmin_StoredAtPremium_IsNeverAtAdminLevel()
    {
        string[] roles = [.. Roles.StoredRolesFor(RoleLevel.Premium), Roles.CompanyAdmin];

        Roles.AtLeast(roles, RoleLevel.Premium).ShouldBeTrue();
        Roles.AtLeast(roles, RoleLevel.Admin).ShouldBeFalse();
        Roles.AtLeast(roles, RoleLevel.SuperAdmin).ShouldBeFalse();
    }

    [Theory]
    [InlineData("CompanyAdmin", true)]
    [InlineData("companyadmin", true)]
    [InlineData("COMPANYADMIN", true)]
    [InlineData("Admin", false)]
    [InlineData("SuperAdmin", false)]
    [InlineData("Premium", false)]
    public void IsCompanyAdmin_IsCaseInsensitive_AndNeverTrueForAdmin(string role, bool expected) =>
        Roles.IsCompanyAdmin([role]).ShouldBe(expected);

    [Fact]
    public void NoLadderLevel_StoresTheCompanyAdminRole()
    {
        foreach (var level in Enum.GetValues<RoleLevel>())
        {
            Roles.StoredRolesFor(level).ShouldNotContain(Roles.CompanyAdmin);
        }
    }

    [Fact]
    public void TheManagedUser_ReportsTheBadge_AndTheLadderLevelIgnoresIt()
    {
        var admin = User(CompanyAdminId, RoleLevel.Premium, companyAdmin: true, organizationId: OrgId);

        admin.IsCompanyAdmin.ShouldBeTrue();
        admin.Level.ShouldBe(RoleLevel.Premium);
        admin.IsOrganizationMember.ShouldBeTrue();
        User(MemberId).IsCompanyAdmin.ShouldBeFalse();
    }

    [Theory]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    public async Task ASetRole_KeepsTheCompanyAdminRole_AndOnlyChangesTheLadder(RoleLevel to)
    {
        // The store contract as the handler fakes model it; the real Identity store is covered by the integration test
        // CompanyAdminProvisioningTests.
        var users = new FakeUserDirectory(User(CompanyAdminId, RoleLevel.Premium, companyAdmin: true, organizationId: OrgId));

        var updated = await users.SetRoleAsync(CompanyAdminId, to, null, clearPlanRequest: true, Token);

        updated.ShouldNotBeNull();
        updated.IsCompanyAdmin.ShouldBeTrue();
        updated.Level.ShouldBe(to);
    }

    [Fact]
    public void AnExpiredPlan_LeavesTheCompanyAdminRole_AndTheLevelFallsBackToUser()
    {
        string[] roles = [Roles.User, Roles.CompanyAdmin];

        Roles.LevelOf(roles).ShouldBe(RoleLevel.User);
        Roles.IsCompanyAdmin(roles).ShouldBeTrue();
    }
}

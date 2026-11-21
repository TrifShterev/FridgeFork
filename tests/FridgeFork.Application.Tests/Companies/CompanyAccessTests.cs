using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Companies;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Domain.Common;
using static FridgeFork.Application.Tests.Companies.CompanyTestData;

namespace FridgeFork.Application.Tests.Companies;

/// <summary>
/// The guards every company handler runs (<see cref="CompanyAccess"/>): the caller is a company admin in the database now
/// (never from the token alone), the organization is active, the target belongs to the caller's organization (else 404), and
/// the write guards (self, another company admin, Admin level, soft-deleted). Pure: fakes only.
/// </summary>
public sealed class CompanyAccessTests
{
    private static readonly CompanyActor Actor = new(CompanyAdminId, null, OrgId, "E2E Company");

    private static readonly DateTime Now = new(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ---------------------------------------------------------------- RequireCompanyAdminAsync

    [Fact]
    public async Task AGuest_Is401()
    {
        var ex = await Should.ThrowAsync<AccessDeniedException>(
            () => TestCaller.Guest.RequireCompanyAdminAsync(FakeCompanyDirectory.ForActiveCompany(), Token));

        ex.IsAuthenticated.ShouldBeFalse();
    }

    [Fact]
    public async Task ACompanyAdminInAnActiveCompany_GetsTheirOrganization_FromTheDatabase()
    {
        var actor = await CompanyAdminCaller().RequireCompanyAdminAsync(FakeCompanyDirectory.ForActiveCompany(), Token);

        actor.ActorId.ShouldBe(CompanyAdminId);
        actor.OrganizationId.ShouldBe(OrgId);
        actor.OrganizationName.ShouldBe("E2E Company");
    }

    [Fact]
    public async Task TheRoleRevokedInTheDatabase_WhileTheTokenStillHasIt_Is403()
    {
        // The JWT still lists CompanyAdmin, but the directory (the database) has no context for the account any more.
        var directory = FakeCompanyDirectory.ForActiveCompany();
        directory.Contexts.Remove(CompanyAdminId);

        var ex = await Should.ThrowAsync<AccessDeniedException>(
            () => CompanyAdminCaller().RequireCompanyAdminAsync(directory, Token));

        ex.IsAuthenticated.ShouldBeTrue();
    }

    [Fact]
    public async Task ATokenWithoutTheRole_ButACompanyAdminInTheDatabase_IsStillServed()
    {
        // The database is the authority: a promotion takes effect before the next token refresh.
        var actor = await TestCaller.At(RoleLevel.Premium, CompanyAdminId)
            .RequireCompanyAdminAsync(FakeCompanyDirectory.ForActiveCompany(), Token);

        actor.OrganizationId.ShouldBe(OrgId);
    }

    [Theory]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public async Task EveryLevel_WithNoCompanyContext_Is403(RoleLevel level)
    {
        // An Admin or SuperAdmin is not a company admin: the company tools are not part of the ladder.
        var ex = await Should.ThrowAsync<AccessDeniedException>(
            () => TestCaller.At(level).RequireCompanyAdminAsync(new FakeCompanyDirectory(), Token));

        ex.IsAuthenticated.ShouldBeTrue();
    }

    [Fact]
    public async Task ADeactivatedOrganization_Is403_CompanyInactive()
    {
        var directory = FakeCompanyDirectory.ForActiveCompany();
        directory.Contexts[CompanyAdminId] = new CompanyAdminContext(OrgId, "E2E Company", OrganizationActive: false);

        var ex = await Should.ThrowAsync<ActionForbiddenException>(
            () => CompanyAdminCaller().RequireCompanyAdminAsync(directory, Token));

        ex.Code.ShouldBe("company-inactive");
        ex.Code.ShouldBe(CompanyProblemCodes.CompanyInactive);
    }

    // ---------------------------------------------------------------- RequireMemberAsync / RequireMemberAccountAsync

    [Fact]
    public async Task AMemberOfTheOrganization_PassesTheMembershipCheck()
    {
        await Should.NotThrowAsync(() => Actor.RequireMemberAsync(FakeCompanyDirectory.ForActiveCompany(), MemberId, Token));
    }

    [Fact]
    public async Task AUserOfAnotherOrganization_Is404()
    {
        var directory = FakeCompanyDirectory.ForActiveCompany();
        directory.Members.Add((OtherOrgId, OutsiderId));

        await Should.ThrowAsync<EntityNotFoundException>(() => Actor.RequireMemberAsync(directory, OutsiderId, Token));
    }

    [Fact]
    public async Task AnUnknownIdAndAnEmptyId_Are404_LikeAForeignUser()
    {
        var directory = FakeCompanyDirectory.ForActiveCompany();

        await Should.ThrowAsync<EntityNotFoundException>(() => Actor.RequireMemberAsync(directory, Guid.NewGuid(), Token));
        await Should.ThrowAsync<EntityNotFoundException>(() => Actor.RequireMemberAsync(directory, Guid.Empty, Token));
    }

    [Fact]
    public async Task TheAccountRead_ChecksTheOrganizationAgain()
    {
        // The directory says "member", but the account row has been moved to another organization meanwhile.
        var users = new FakeUserDirectory(User(MemberId, organizationId: OtherOrgId));

        await Should.ThrowAsync<EntityNotFoundException>(
            () => Actor.RequireMemberAccountAsync(FakeCompanyDirectory.ForActiveCompany(), users, MemberId, Token));
    }

    [Fact]
    public async Task TheAccountRead_ReturnsTheMember()
    {
        var users = new FakeUserDirectory(User(MemberId, RoleLevel.Pro, organizationId: OrgId));

        var account = await Actor.RequireMemberAccountAsync(FakeCompanyDirectory.ForActiveCompany(), users, MemberId, Token);

        account.Id.ShouldBe(MemberId);
    }

    // ---------------------------------------------------------------- EnsureCanWrite

    [Fact]
    public void Self_Is403_CannotManageSelf()
    {
        var self = User(CompanyAdminId, RoleLevel.Premium, companyAdmin: true, organizationId: OrgId);

        Should.Throw<ActionForbiddenException>(() => CompanyAccess.EnsureCanWrite(Actor, self)).Code.ShouldBe("cannot-manage-self");
    }

    [Fact]
    public void AnotherCompanyAdmin_Is403_UserNotManageable()
    {
        var other = User(Guid.NewGuid(), RoleLevel.Premium, companyAdmin: true, organizationId: OrgId);

        Should.Throw<ActionForbiddenException>(() => CompanyAccess.EnsureCanWrite(Actor, other)).Code.ShouldBe("user-not-manageable");
    }

    [Theory]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public void AnAccountAtAdminLevel_Is403_UserNotManageable(RoleLevel level)
    {
        Should.Throw<ActionForbiddenException>(() => CompanyAccess.EnsureCanWrite(Actor, User(Guid.NewGuid(), level, organizationId: OrgId)))
            .Code.ShouldBe("user-not-manageable");
    }

    [Fact]
    public void ASoftDeletedMember_Is409_UserDeleted()
    {
        var deleted = User(MemberId, organizationId: OrgId, deletedAt: new DateTime(2026, 11, 10, 0, 0, 0, DateTimeKind.Utc));

        Should.Throw<StateConflictException>(() => CompanyAccess.EnsureCanWrite(Actor, deleted)).Code.ShouldBe("user-deleted");
    }

    [Theory]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    public void AnOrdinaryMember_MayBeWrittenTo(RoleLevel level)
    {
        Should.NotThrow(() => CompanyAccess.EnsureCanWrite(Actor, User(MemberId, level, organizationId: OrgId)));
    }

    // ---------------------------------------------------------------- EffectiveLevel

    [Theory]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    public void ANoExpiryPlan_KeepsItsLevel(RoleLevel level) =>
        CompanyAccess.EffectiveLevel(User(MemberId, level, organizationId: OrgId), Now).ShouldBe(level);

    [Theory]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    public void AnExpiredPlan_FallsBackToUser(RoleLevel level) =>
        CompanyAccess.EffectiveLevel(User(MemberId, level, proExpiresAt: Now.AddDays(-1)), Now).ShouldBe(RoleLevel.User);

    [Fact]
    public void AFuturePlanEnd_KeepsTheLevel() =>
        CompanyAccess.EffectiveLevel(User(MemberId, RoleLevel.Premium, proExpiresAt: Now.AddDays(1)), Now).ShouldBe(RoleLevel.Premium);

    [Fact]
    public void TheCompanyAdminRole_NeverRaisesTheLevel()
    {
        var admin = User(CompanyAdminId, RoleLevel.Premium, companyAdmin: true, proExpiresAt: Now.AddDays(-1));

        CompanyAccess.EffectiveLevel(admin, Now).ShouldBe(RoleLevel.User);
    }
}

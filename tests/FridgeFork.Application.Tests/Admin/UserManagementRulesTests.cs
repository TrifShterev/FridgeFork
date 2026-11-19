using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Admin;
using FridgeFork.Application.Admin.Users;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Admin;

/// <summary>
/// Who may manage whom (<see cref="UserManagementRules"/>): an Admin acts on accounts below Admin and gives User, Pro or
/// Premium; the SuperAdmin also acts on Admins and gives Admin; nobody acts on a SuperAdmin or on themselves. Also the
/// problem codes and the caller guards of user management.
/// </summary>
public sealed class UserManagementRulesTests
{
    private static readonly Guid ActorId = Guid.Parse("dddddddd-0000-0000-0000-000000000001");

    private static readonly ActorContext Actor = new(ActorId, null);

    private static ManagedUser Target(RoleLevel level, Guid? id = null) => new(
        id ?? Guid.Parse("dddddddd-0000-0000-0000-000000000002"),
        "target@example.test",
        "Target",
        Roles.StoredRolesFor(level),
        ProExpiresAt: null,
        TwoFactorEnabled: false,
        CreatedAt: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        LockoutEnd: null);

    [Theory]
    [InlineData(RoleLevel.User, true)]
    [InlineData(RoleLevel.Pro, true)]
    [InlineData(RoleLevel.Premium, true)]
    [InlineData(RoleLevel.Admin, false)]
    [InlineData(RoleLevel.SuperAdmin, false)]
    public void AnAdmin_ManagesOnlyAccountsBelowAdmin(RoleLevel target, bool expected) =>
        UserManagementRules.CanManage(RoleLevel.Admin, target).ShouldBe(expected);

    [Theory]
    [InlineData(RoleLevel.User, true)]
    [InlineData(RoleLevel.Pro, true)]
    [InlineData(RoleLevel.Premium, true)]
    [InlineData(RoleLevel.Admin, true)]
    [InlineData(RoleLevel.SuperAdmin, false)]
    public void ASuperAdmin_ManagesAdminsButNeverASuperAdmin(RoleLevel target, bool expected) =>
        UserManagementRules.CanManage(RoleLevel.SuperAdmin, target).ShouldBe(expected);

    [Theory]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    public void ThoseBelowAdmin_ManageNobody(RoleLevel actor)
    {
        foreach (var target in new[] { RoleLevel.User, RoleLevel.Pro, RoleLevel.Premium, RoleLevel.Admin, RoleLevel.SuperAdmin })
        {
            UserManagementRules.CanManage(actor, target).ShouldBeFalse();
        }
    }

    [Theory]
    [InlineData(RoleLevel.User, true)]
    [InlineData(RoleLevel.Pro, true)]
    [InlineData(RoleLevel.Premium, true)]
    [InlineData(RoleLevel.Admin, false)]
    [InlineData(RoleLevel.SuperAdmin, false)]
    public void AnAdmin_GivesUserProAndPremiumOnly(RoleLevel role, bool expected) =>
        UserManagementRules.CanAssign(RoleLevel.Admin, role).ShouldBe(expected);

    [Theory]
    [InlineData(RoleLevel.User, true)]
    [InlineData(RoleLevel.Pro, true)]
    [InlineData(RoleLevel.Premium, true)]
    [InlineData(RoleLevel.Admin, true)]
    [InlineData(RoleLevel.SuperAdmin, false)]
    public void ASuperAdmin_GivesAdminToo_ButNeverSuperAdmin(RoleLevel role, bool expected) =>
        UserManagementRules.CanAssign(RoleLevel.SuperAdmin, role).ShouldBe(expected);

    [Theory]
    [InlineData(RoleLevel.Premium)]
    [InlineData(RoleLevel.Pro)]
    public void ThoseBelowAdmin_GiveNoRole(RoleLevel actor)
    {
        foreach (var role in new[] { RoleLevel.User, RoleLevel.Pro, RoleLevel.Premium, RoleLevel.Admin })
        {
            UserManagementRules.CanAssign(actor, role).ShouldBeFalse();
        }
    }

    [Fact]
    public void Self_IsForbiddenWith_CannotManageSelf()
    {
        var self = Target(RoleLevel.Admin, ActorId);

        var ex = Should.Throw<ActionForbiddenException>(() => UserManagementRules.EnsureCanManage(Actor, RoleLevel.SuperAdmin, self));

        ex.Code.ShouldBe("cannot-manage-self");
    }

    [Fact]
    public void AnAdmin_OnAnAdminAccount_IsForbiddenWith_UserNotManageable()
    {
        var ex = Should.Throw<ActionForbiddenException>(() =>
            UserManagementRules.EnsureCanManage(Actor, RoleLevel.Admin, Target(RoleLevel.Admin)));

        ex.Code.ShouldBe("user-not-manageable");
    }

    [Fact]
    public void ASuperAdmin_OnASuperAdminAccount_IsForbiddenWith_UserNotManageable()
    {
        var ex = Should.Throw<ActionForbiddenException>(() =>
            UserManagementRules.EnsureCanManage(Actor, RoleLevel.SuperAdmin, Target(RoleLevel.SuperAdmin)));

        ex.Code.ShouldBe("user-not-manageable");
    }

    [Fact]
    public void AnAdmin_OnAPremiumAccount_IsAllowed()
    {
        Should.NotThrow(() => UserManagementRules.EnsureCanManage(Actor, RoleLevel.Admin, Target(RoleLevel.Premium)));
    }

    [Fact]
    public void AnAdmin_GivingAdmin_IsForbiddenWith_RoleNotAssignable()
    {
        var ex = Should.Throw<ActionForbiddenException>(() => UserManagementRules.EnsureCanAssign(RoleLevel.Admin, RoleLevel.Admin));

        ex.Code.ShouldBe("role-not-assignable");
    }

    // ---------------------------------------------------------------- company admins and members (CompanyAdmin round)

    private static ManagedUser CompanyAdminTarget() => Target(RoleLevel.Premium) with
    {
        StoredRoles = [.. Roles.StoredRolesFor(RoleLevel.Premium), Roles.CompanyAdmin],
        OrganizationId = Guid.Parse("c0c0c0c0-0000-4000-8000-000000000001"),
    };

    [Fact]
    public void AnAdmin_OnACompanyAdmin_IsForbiddenWith_UserNotManageable()
    {
        var ex = Should.Throw<ActionForbiddenException>(() =>
            UserManagementRules.EnsureCanManage(Actor, RoleLevel.Admin, CompanyAdminTarget()));

        ex.Code.ShouldBe("user-not-manageable");
    }

    [Fact]
    public void ASuperAdmin_OnACompanyAdmin_IsAllowed()
    {
        Should.NotThrow(() => UserManagementRules.EnsureCanManage(Actor, RoleLevel.SuperAdmin, CompanyAdminTarget()));
    }

    [Fact]
    public void AnAdmin_OnAnOrdinaryCompanyMember_IsAllowed()
    {
        var member = Target(RoleLevel.Pro) with { OrganizationId = Guid.NewGuid() };

        Should.NotThrow(() => UserManagementRules.EnsureCanManage(Actor, RoleLevel.Admin, member));
    }

    private static ChangeUserRoleHandler RoleHandler(ManagedUser target, RoleLevel actorLevel) => new(
        new Companies.FakeUserDirectory(target),
        new Users.FakeRefreshForPlan(),
        new Users.FakeSessionForPlan(),
        new Users.FakeAuditForPlan(),
        new TestAdmin(actorLevel, multiFactor: true),
        TimeProvider.System);

    [Theory]
    [InlineData(RoleLevel.SuperAdmin)]
    public async Task PromotingACompanyMemberToAdmin_Is409_CompanyMemberNotPromotable(RoleLevel actorLevel)
    {
        var member = Target(RoleLevel.Pro) with { OrganizationId = Guid.NewGuid() };

        var ex = await Should.ThrowAsync<StateConflictException>(() =>
            RoleHandler(member, actorLevel).HandleAsync(
                new ChangeUserRoleCommand(member.Id, new ChangeUserRoleRequest(ManagedRole.Admin, null)),
                TestContext.Current.CancellationToken));

        ex.Code.ShouldBe("company-member-not-promotable");
        UserProblemCodes.CompanyMemberNotPromotable.ShouldBe("company-member-not-promotable");
    }

    [Fact]
    public async Task GivingACompanyMemberAnExpiry_Is400()
    {
        var member = Target(RoleLevel.Pro) with { OrganizationId = Guid.NewGuid() };

        var ex = await Should.ThrowAsync<FluentValidation.ValidationException>(() =>
            RoleHandler(member, RoleLevel.Admin).HandleAsync(
                new ChangeUserRoleCommand(member.Id, new ChangeUserRoleRequest(ManagedRole.Premium, DateTimeOffset.UtcNow.AddMonths(1))),
                TestContext.Current.CancellationToken));

        ex.Errors.ShouldContain(e => e.PropertyName == "proExpiresAt");
    }

    [Fact]
    public async Task AnAdminChangingACompanyAdminsRole_Is403_BeforeAnythingIsWritten()
    {
        var admin = CompanyAdminTarget();
        var users = new Companies.FakeUserDirectory(admin);
        var handler = new ChangeUserRoleHandler(
            users,
            new Users.FakeRefreshForPlan(),
            new Users.FakeSessionForPlan(),
            new Users.FakeAuditForPlan(),
            new TestAdmin(RoleLevel.Admin, multiFactor: true),
            TimeProvider.System);

        var ex = await Should.ThrowAsync<ActionForbiddenException>(() =>
            handler.HandleAsync(new ChangeUserRoleCommand(admin.Id, new ChangeUserRoleRequest(ManagedRole.Pro, null)), TestContext.Current.CancellationToken));

        ex.Code.ShouldBe("user-not-manageable");
        users.LastRole.ShouldBeNull();
    }

    [Fact]
    public void TheProblemCodes_AreTheWireCodes()
    {
        UserProblemCodes.EmailTaken.ShouldBe("email-taken");
        UserProblemCodes.CannotManageSelf.ShouldBe("cannot-manage-self");
        UserProblemCodes.UserNotManageable.ShouldBe("user-not-manageable");
        UserProblemCodes.RoleNotAssignable.ShouldBe("role-not-assignable");
        UserProblemCodes.UserDeleted.ShouldBe("user-deleted");
        UserProblemCodes.UserNotDeleted.ShouldBe("user-not-deleted");
        UserProblemCodes.UserHasAdminHistory.ShouldBe("user-has-admin-history");
    }

    [Fact]
    public void AManagedUser_IsDeleted_OnlyWhenItHasADeletionDate()
    {
        Target(RoleLevel.User).IsDeleted.ShouldBeFalse();
        (Target(RoleLevel.User) with { DeletedAt = new DateTime(2026, 2, 2, 0, 0, 0, DateTimeKind.Utc) }).IsDeleted.ShouldBeTrue();
    }

    [Fact]
    public void RequireUserManager_ForAGuest_Is401()
    {
        Should.Throw<AccessDeniedException>(() => TestAdmin.Guest.RequireUserManager())
            .IsAuthenticated.ShouldBeFalse();
    }

    [Fact]
    public void RequireUserManager_WithoutMultiFactor_Is403()
    {
        var caller = new TestAdmin(RoleLevel.Admin, multiFactor: false);

        Should.Throw<AccessDeniedException>(() => caller.RequireUserManager()).IsAuthenticated.ShouldBeTrue();
    }

    [Fact]
    public void RequireUserManager_ForAnAdminWithMultiFactor_ReturnsTheActor()
    {
        var (actor, level) = new TestAdmin(RoleLevel.Admin, multiFactor: true).RequireUserManager();

        actor.ActorId.ShouldBe(TestAdmin.Id);
        level.ShouldBe(RoleLevel.Admin);
    }

    [Fact]
    public void RequireUserManager_ForAPremium_Is403()
    {
        Should.Throw<AccessDeniedException>(() => new TestAdmin(RoleLevel.Premium, multiFactor: true).RequireUserManager());
    }

    [Fact]
    public void RequireSuperAdmin_ForAnAdmin_Is403()
    {
        Should.Throw<AccessDeniedException>(() => new TestAdmin(RoleLevel.Admin, multiFactor: true).RequireSuperAdmin());
    }

    [Fact]
    public void RequireSuperAdmin_ForASuperAdminWithMultiFactor_ReturnsTheActor()
    {
        new TestAdmin(RoleLevel.SuperAdmin, multiFactor: true).RequireSuperAdmin().ActorId.ShouldBe(TestAdmin.Id);
    }

    [Fact]
    public void CreateUser_ProExpiry_IsOnlyForProAndPremium()
    {
        var validator = new CreateUserRequestValidator();
        var future = DateTimeOffset.UtcNow.AddMonths(1);

        validator.Validate(new CreateUserRequest("a@example.test", null, ManagedRole.Premium, "Long-Enough-Password-1", future)).IsValid.ShouldBeTrue();
        validator.Validate(new CreateUserRequest("a@example.test", null, ManagedRole.Admin, "Long-Enough-Password-1", future)).IsValid.ShouldBeFalse();
        validator.Validate(new CreateUserRequest("a@example.test", null, ManagedRole.User, "Long-Enough-Password-1", future)).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void ListStatus_DefaultsToActive_AndHasThreeValues()
    {
        ((int)UserStatusFilter.Active).ShouldBe(0);
        ((int)UserStatusFilter.Deleted).ShouldBe(1);
        ((int)UserStatusFilter.All).ShouldBe(2);
    }

    [Fact]
    public void EraseOutcomes_AreDistinct()
    {
        Enum.GetValues<EraseUserOutcome>().Length.ShouldBe(4);
    }
}

/// <summary>A signed-in caller with a chosen level and multi-factor state, for the user-management guards.</summary>
internal sealed class TestAdmin(RoleLevel level, bool multiFactor) : ICurrentUser
{
    public static readonly Guid Id = Guid.Parse("dddddddd-0000-0000-0000-000000000001");

    public static TestAdmin Guest { get; } = new(RoleLevel.None, multiFactor: false);

    public bool IsAuthenticated => level != RoleLevel.None;

    public Guid? UserId => level == RoleLevel.None ? null : Id;

    public Guid? SessionId => null;

    public bool IsInRole(string role) => Roles.StoredRolesFor(level).Contains(role, StringComparer.Ordinal);

    public bool HasMultiFactor => multiFactor;

    public bool HasOpsKey => false;

    public string? IpAddress => null;
}

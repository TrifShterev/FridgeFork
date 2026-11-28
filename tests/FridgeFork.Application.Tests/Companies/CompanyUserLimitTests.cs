using System.Text.Json;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Admin.Organizations;
using FridgeFork.Application.Common;
using FridgeFork.Application.Companies;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Domain.Common;
using static FridgeFork.Application.Tests.Companies.CompanyTestData;

namespace FridgeFork.Application.Tests.Companies;

/// <summary>
/// The company admin's user limit (a SuperAdmin sets how many live accounts one company admin may create): the 0..10000
/// validator bounds, the set-limit handler's guards and its audit rule (a row only when the value changed), what the create
/// handlers pass to the user store (creator, limit, enforcement), the 409 the store's refusal becomes, and the quota fields of
/// <c>GET /company</c>. Pure: fakes only.
/// </summary>
public sealed class CompanyUserLimitTests
{
    private static readonly Guid SuperAdminId = Guid.Parse("c0c0c0c0-0000-4000-8000-0000000000e1");

    private static readonly Guid TargetId = Guid.Parse("c0c0c0c0-0000-4000-8000-0000000000d1");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly TimeProvider Clock = new FixedClock(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    // ---------------------------------------------------------------- validators

    public static TheoryData<int, bool> Bounds => new()
    {
        { -1, false },
        { 0, true },
        { 1, true },
        { 10_000, true },
        { 10_001, false },
        { int.MinValue, false },
        { int.MaxValue, false },
    };

    [Theory]
    [MemberData(nameof(Bounds))]
    public void CreateCompanyAdminRequest_UserLimit_IsBetween0And10000(int limit, bool valid)
    {
        var request = new CreateCompanyAdminRequest("boss@example.test", "Boss", "Long-Enough-Passw0rd!", limit);

        var result = new CreateCompanyAdminRequestValidator().Validate(request);

        result.IsValid.ShouldBe(valid);
        if (!valid)
        {
            result.Errors.ShouldHaveSingleItem().PropertyName.ShouldBe("UserLimit");
        }
    }

    [Theory]
    [MemberData(nameof(Bounds))]
    public void SetCompanyUserLimitRequest_UserLimit_IsBetween0And10000(int limit, bool valid)
    {
        var result = new SetCompanyUserLimitRequestValidator().Validate(new SetCompanyUserLimitRequest(limit));

        result.IsValid.ShouldBe(valid);
    }

    [Theory]
    [MemberData(nameof(Bounds))]
    public void SetCompanyUserLimitCommand_UserLimit_IsBetween0And10000_AndReportsTheWireName(int limit, bool valid)
    {
        var command = new SetCompanyUserLimitCommand(OrgId, TargetId, new SetCompanyUserLimitRequest(limit));

        var result = new SetCompanyUserLimitCommandValidator().Validate(command);

        result.IsValid.ShouldBe(valid);
        if (!valid)
        {
            result.Errors.ShouldHaveSingleItem().PropertyName.ShouldBe("userLimit");
        }
    }

    [Fact]
    public void SetCompanyUserLimitCommand_EmptyIds_AreInvalid()
    {
        new SetCompanyUserLimitCommandValidator().Validate(new SetCompanyUserLimitCommand(Guid.Empty, TargetId, new(1))).IsValid.ShouldBeFalse();
        new SetCompanyUserLimitCommandValidator().Validate(new SetCompanyUserLimitCommand(OrgId, Guid.Empty, new(1))).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void TheBoundsConstants_MatchTheContract()
    {
        CompanyUserLimits.Min.ShouldBe(0);
        CompanyUserLimits.Max.ShouldBe(10_000);
    }

    // ---------------------------------------------------------------- quota

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(2, 0, true)]
    [InlineData(2, 1, true)]
    [InlineData(2, 2, false)]
    [InlineData(2, 3, false)]
    public void CanCreate_IsTrueOnlyWhileUsedIsBelowTheLimit(int limit, int used, bool expected) =>
        new CompanyUserQuota(limit, used).CanCreate.ShouldBe(expected);

    [Fact]
    public void NoQuota_FailsClosed() => CompanyUserQuota.None.CanCreate.ShouldBeFalse();

    // ---------------------------------------------------------------- SetCompanyUserLimitHandler

    private sealed class SetLimitFixture
    {
        public SetLimitFixture(bool deleted = false, bool companyAdmin = true, Guid? targetOrganization = null)
        {
            Directory.Members.Add((OrgId, TargetId));
            Users = new FakeUserDirectory(User(TargetId, RoleLevel.Premium, companyAdmin, targetOrganization ?? OrgId, deletedAt: deleted ? new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc) : null));
            Roles.Quotas[TargetId] = new CompanyUserQuota(5, 2);
        }

        public FakeCompanyDirectory Directory { get; } = new();

        public FakeUserDirectory Users { get; }

        public FakeCompanyAdminRoles Roles { get; } = new();

        public RecordingAuditLog Audit { get; } = new();

        public SetCompanyUserLimitHandler Handler(ICurrentUser caller) => new(Directory, Users, Roles, Audit, caller);
    }

    private static SetCompanyUserLimitCommand Set(int limit, Guid? organization = null, Guid? user = null) =>
        new(organization ?? OrgId, user ?? TargetId, new SetCompanyUserLimitRequest(limit));

    [Fact]
    public async Task AGuest_Is401_AndNothingIsRead()
    {
        var fixture = new SetLimitFixture();

        var ex = await Should.ThrowAsync<AccessDeniedException>(() => fixture.Handler(TestCaller.Guest).HandleAsync(Set(9), Token));

        ex.IsAuthenticated.ShouldBeFalse();
        fixture.Roles.SetLimitCalls.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    public async Task AnOrdinaryAccount_Is403(RoleLevel level)
    {
        var fixture = new SetLimitFixture();

        var ex = await Should.ThrowAsync<AccessDeniedException>(() => fixture.Handler(TestCaller.At(level)).HandleAsync(Set(9), Token));

        ex.IsAuthenticated.ShouldBeTrue();
        fixture.Roles.SetLimitCalls.ShouldBeEmpty();
        fixture.Audit.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task ACompanyAdmin_CannotRaiseTheirOwnLimit_403()
    {
        var fixture = new SetLimitFixture();

        await Should.ThrowAsync<AccessDeniedException>(() => fixture.Handler(CompanyAdminCaller(TargetId)).HandleAsync(Set(9999), Token));

        fixture.Roles.SetLimitCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnAdmin_WithTotp_Is403_OnlyTheSuperAdminMaySetALimit()
    {
        var fixture = new SetLimitFixture();
        var admin = new TestCaller(SuperAdminId, [.. FridgeFork.Domain.Common.Roles.StoredRolesFor(RoleLevel.Admin)], multiFactor: true);

        var ex = await Should.ThrowAsync<AccessDeniedException>(() => fixture.Handler(admin).HandleAsync(Set(9), Token));

        ex.IsAuthenticated.ShouldBeTrue();
        fixture.Roles.SetLimitCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task ASuperAdminWithoutTotp_Is403()
    {
        var fixture = new SetLimitFixture();
        var caller = new TestCaller(SuperAdminId, [.. FridgeFork.Domain.Common.Roles.StoredRolesFor(RoleLevel.SuperAdmin)]);

        await Should.ThrowAsync<AccessDeniedException>(() => fixture.Handler(caller).HandleAsync(Set(9), Token));

        fixture.Roles.SetLimitCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnUnknownUser_Is404()
    {
        var fixture = new SetLimitFixture();
        var stranger = Guid.NewGuid();
        fixture.Directory.Members.Add((OrgId, stranger));

        await Should.ThrowAsync<EntityNotFoundException>(() => fixture.Handler(TestCaller.SuperAdmin(SuperAdminId)).HandleAsync(Set(9, user: stranger), Token));

        fixture.Roles.SetLimitCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task AUserOutsideTheOrganization_Is404_EvenWhenTheyAreACompanyAdminElsewhere()
    {
        // The route says OtherOrg, the account is a member of OrgId only.
        var fixture = new SetLimitFixture();

        await Should.ThrowAsync<EntityNotFoundException>(() => fixture.Handler(TestCaller.SuperAdmin(SuperAdminId)).HandleAsync(Set(9, organization: OtherOrgId), Token));

        fixture.Roles.SetLimitCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task AMemberWhoIsNotACompanyAdmin_Is404()
    {
        var fixture = new SetLimitFixture(companyAdmin: false);

        await Should.ThrowAsync<EntityNotFoundException>(() => fixture.Handler(TestCaller.SuperAdmin(SuperAdminId)).HandleAsync(Set(9), Token));

        fixture.Roles.SetLimitCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task ACompanyAdminOfAnotherOrganizationRecord_Is404()
    {
        // The directory says member, but the account row belongs to another organization (a stale or forged route).
        var fixture = new SetLimitFixture(targetOrganization: OtherOrgId);

        await Should.ThrowAsync<EntityNotFoundException>(() => fixture.Handler(TestCaller.SuperAdmin(SuperAdminId)).HandleAsync(Set(9), Token));

        fixture.Roles.SetLimitCalls.ShouldBeEmpty();
    }

    [Fact]
    public async Task ASoftDeletedCompanyAdmin_Is409UserDeleted_WithoutCallingThePort()
    {
        var fixture = new SetLimitFixture(deleted: true);

        var ex = await Should.ThrowAsync<StateConflictException>(() => fixture.Handler(TestCaller.SuperAdmin(SuperAdminId)).HandleAsync(Set(9), Token));

        ex.Code.ShouldBe("user-deleted");
        fixture.Roles.SetLimitCalls.ShouldBeEmpty();
        fixture.Audit.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task AChangedLimit_IsStored_Audited_WithFromAndTo_AndReturnedWithTheQuota()
    {
        var fixture = new SetLimitFixture();

        var dto = await fixture.Handler(TestCaller.SuperAdmin(SuperAdminId)).HandleAsync(Set(8), Token);

        fixture.Roles.SetLimitCalls.ShouldBe([(TargetId, 8)]);
        dto.UserId.ShouldBe(TargetId);
        dto.UserLimit.ShouldBe(8);
        dto.UsersCreated.ShouldBe(2);
        var entry = fixture.Audit.Entries.ShouldHaveSingleItem();
        entry.Action.ShouldBe("company-admins.user-limit-changed");
        entry.ActorId.ShouldBe(SuperAdminId);
        entry.TargetId.ShouldBe(TargetId.ToString());
        var details = JsonDocument.Parse(entry.DetailsJson!).RootElement;
        details.GetProperty("organizationId").GetGuid().ShouldBe(OrgId);
        details.GetProperty("from").GetInt32().ShouldBe(5);
        details.GetProperty("to").GetInt32().ShouldBe(8);
    }

    [Fact]
    public async Task ASameValueLimit_IsAccepted_ButWritesNoAuditRow()
    {
        var fixture = new SetLimitFixture();

        var dto = await fixture.Handler(TestCaller.SuperAdmin(SuperAdminId)).HandleAsync(Set(5), Token);

        dto.UserLimit.ShouldBe(5);
        fixture.Audit.Entries.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(10_000)]
    public async Task AnyValueInRange_IsAllowed_AlsoBelowTheUsedCount(int limit)
    {
        var fixture = new SetLimitFixture();

        var dto = await fixture.Handler(TestCaller.SuperAdmin(SuperAdminId)).HandleAsync(Set(limit), Token);

        dto.UserLimit.ShouldBe(limit);
        dto.UsersCreated.ShouldBe(2, "the used count is never touched; a lower limit only blocks new creations");
    }

    // ---------------------------------------------------------------- CreateCompanyAdminHandler

    [Fact]
    public async Task CreatingACompanyAdmin_PassesTheCreator_TheLimit_AndNoEnforcement()
    {
        var users = new FakeUserDirectory();
        var audit = new RecordingAuditLog();
        var handler = new CreateCompanyAdminHandler(new FakeOrganizationStore(FakeOrganizationStore.Detail(OrgId)), users, audit, TestCaller.SuperAdmin(SuperAdminId), Clock);

        await handler.HandleAsync(new CreateCompanyAdminCommand(OrgId, new CreateCompanyAdminRequest(" Boss@Example.test ", " Boss ", "Long-Enough-Passw0rd!", 7)), Token);

        var call = users.CreateCalls.ShouldHaveSingleItem();
        call.Email.ShouldBe("Boss@Example.test");
        call.CompanyAdmin.ShouldBeTrue();
        call.OrganizationId.ShouldBe(OrgId);
        call.Level.ShouldBe(RoleLevel.Premium);
        call.CreatedBy.ShouldBe(SuperAdminId);
        call.CompanyUserLimit.ShouldBe(7);
        call.EnforceCreatorLimit.ShouldBeFalse("the SuperAdmin has no limit of their own");
        var entry = audit.Entries.ShouldHaveSingleItem();
        entry.Action.ShouldBe("company-admins.create");
        entry.DetailsJson.ShouldNotBeNull();
        JsonDocument.Parse(entry.DetailsJson).RootElement.GetProperty("userLimit").GetInt32().ShouldBe(7);
        entry.DetailsJson.ShouldNotContain("Long-Enough");
        entry.DetailsJson.ShouldNotContain("example.test");
    }

    [Fact]
    public async Task CreatingACompanyAdmin_InAnUnknownOrganization_Is404_AndCreatesNothing()
    {
        var users = new FakeUserDirectory();
        var handler = new CreateCompanyAdminHandler(new FakeOrganizationStore(), users, new RecordingAuditLog(), TestCaller.SuperAdmin(SuperAdminId), Clock);

        await Should.ThrowAsync<EntityNotFoundException>(
            () => handler.HandleAsync(new CreateCompanyAdminCommand(OrgId, new CreateCompanyAdminRequest("b@example.test", null, "Long-Enough-Passw0rd!", 1)), Token));

        users.CreateCalls.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- CreateCompanyUserHandler (CompanyUserCreation.Require)

    private static CreateCompanyUserRequest NewMember() => new("m@example.test", "Member", CompanyPlan.Pro, "Member-Passw0rd-Long!");

    private static CreateCompanyUserHandler CreateHandler(FakeUserDirectory users, RecordingAuditLog audit) =>
        new(users, FakeCompanyDirectory.ForActiveCompany(), audit, CompanyAdminCaller(), Clock);

    [Fact]
    public async Task CreatingACompanyUser_RecordsTheCreator_AndAsksTheStoreToEnforceTheirLimit()
    {
        var users = new FakeUserDirectory();
        var audit = new RecordingAuditLog();

        await CreateHandler(users, audit).HandleAsync(NewMember(), Token);

        var call = users.CreateCalls.ShouldHaveSingleItem();
        call.CreatedBy.ShouldBe(CompanyAdminId);
        call.EnforceCreatorLimit.ShouldBeTrue();
        call.CompanyUserLimit.ShouldBeNull("a member gets no limit of its own");
        call.CompanyAdmin.ShouldBeFalse();
        call.OrganizationId.ShouldBe(OrgId);
        call.Level.ShouldBe(RoleLevel.Pro);
        audit.Entries.ShouldHaveSingleItem().Action.ShouldBe("company.users.create");
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(0, 0)]
    [InlineData(2, 5)]
    public async Task WhenTheStoreRefusesForTheLimit_TheHandlerThrowsLimitReached_WithLimitAndUsed_AndWritesNoAudit(int limit, int used)
    {
        var users = new FakeUserDirectory { CreateResult = CreateUserResult.LimitReached(new CompanyUserQuota(limit, used)) };
        var audit = new RecordingAuditLog();

        var ex = await Should.ThrowAsync<CompanyUserLimitReachedException>(() => CreateHandler(users, audit).HandleAsync(NewMember(), Token));

        ex.Limit.ShouldBe(limit);
        ex.Used.ShouldBe(used);
        audit.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task ALimitRefusalWithoutAQuota_FailsClosed_AsLimitZero()
    {
        var users = new FakeUserDirectory { CreateResult = new CreateUserResult(null, CreateUserFailure.CompanyUserLimitReached, []) };

        var ex = await Should.ThrowAsync<CompanyUserLimitReachedException>(() => CreateHandler(users, new RecordingAuditLog()).HandleAsync(NewMember(), Token));

        ex.Limit.ShouldBe(0);
        ex.Used.ShouldBe(0);
    }

    [Fact]
    public async Task ATakenEmail_StaysA409EmailTaken()
    {
        var users = new FakeUserDirectory { CreateResult = CreateUserResult.Failed(CreateUserFailure.EmailTaken, []) };

        var ex = await Should.ThrowAsync<StateConflictException>(() => CreateHandler(users, new RecordingAuditLog()).HandleAsync(NewMember(), Token));

        ex.Code.ShouldBe("email-taken");
    }

    // ---------------------------------------------------------------- GetMyCompanyHandler

    private static GetMyCompanyHandler MyCompany(FakeCompanyAdminRoles roles) =>
        new(new FakeOrganizationStore(FakeOrganizationStore.Detail(OrgId, new CompanyAdminRecord(CompanyAdminId, "boss@example.test", "Boss", null))),
            FakeCompanyDirectory.ForActiveCompany(),
            roles,
            CompanyAdminCaller());

    [Theory]
    [InlineData(25, 0, true)]
    [InlineData(25, 24, true)]
    [InlineData(25, 25, false)]
    [InlineData(25, 30, false)]
    [InlineData(0, 0, false)]
    public async Task CanCreateUsers_IsTrueOnlyBelowTheLimit(int limit, int used, bool canCreate)
    {
        var roles = new FakeCompanyAdminRoles();
        roles.Quotas[CompanyAdminId] = new CompanyUserQuota(limit, used);

        var company = await MyCompany(roles).HandleAsync(Token);

        company.UserLimit.ShouldBe(limit);
        company.UsersCreated.ShouldBe(used);
        company.CanCreateUsers.ShouldBe(canCreate);
        company.OrganizationId.ShouldBe(OrgId);
    }

    [Fact]
    public async Task AMissingQuota_ReadsAsZeroOfZero_AndCannotCreate()
    {
        var company = await MyCompany(new FakeCompanyAdminRoles()).HandleAsync(Token);

        company.UserLimit.ShouldBe(0);
        company.UsersCreated.ShouldBe(0);
        company.CanCreateUsers.ShouldBeFalse();
    }
}

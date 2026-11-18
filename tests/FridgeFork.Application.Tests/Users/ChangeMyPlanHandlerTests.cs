using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Common;
using FluentValidation;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Tests.Spins;
using FridgeFork.Application.Users;
using FridgeFork.Application.Users.Account;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Users;

/// <summary>
/// The self-service downgrade (<c>PUT /me/plan</c>, <see cref="ChangeMyPlanHandler"/>): only an effective Pro or Premium
/// account may change, Premium may go to Pro, the paid period stays with Pro, the other sessions end, and the change is
/// audited. Fakes record what the handler does; the SQL side is covered by the integration tests.
/// </summary>
public sealed class ChangeMyPlanHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static ChangeMyPlanHandler Handler(FakeAccountForPlan users, TestCaller caller, FakeAuditForPlan audit, FakeRefreshForPlan refresh) =>
        new(users, refresh, new FakeSessionForPlan(), audit, caller, new FixedUtcClock(Now));

    private static FakeAccountForPlan Account(RoleLevel level, DateTime? proExpiresAt = null) =>
        new(TestCaller.DefaultUserId, level, proExpiresAt);

    [Fact]
    public async Task APremium_MovesDownToPro_KeepingThePeriodEnd()
    {
        var expiry = Now.UtcDateTime.AddMonths(2);
        var users = Account(RoleLevel.Premium, expiry);
        var audit = new FakeAuditForPlan();

        await Handler(users, TestCaller.At(RoleLevel.Premium), audit, new FakeRefreshForPlan())
            .HandleAsync(new ChangeMyPlanRequest(DowngradePlan.Pro), Token);

        users.LastRole.ShouldBe((RoleLevel.Pro, expiry));
    }

    [Fact]
    public async Task APro_CancelsToFree_ClearingTheExpiry()
    {
        var users = Account(RoleLevel.Pro, Now.UtcDateTime.AddMonths(1));

        await Handler(users, TestCaller.At(RoleLevel.Pro), new FakeAuditForPlan(), new FakeRefreshForPlan())
            .HandleAsync(new ChangeMyPlanRequest(DowngradePlan.Free), Token);

        users.LastRole.ShouldBe((RoleLevel.User, null));
    }

    [Fact]
    public async Task APremium_CancelsToFree_ClearingTheExpiry()
    {
        var users = Account(RoleLevel.Premium, Now.UtcDateTime.AddMonths(1));

        await Handler(users, TestCaller.At(RoleLevel.Premium), new FakeAuditForPlan(), new FakeRefreshForPlan())
            .HandleAsync(new ChangeMyPlanRequest(DowngradePlan.Free), Token);

        users.LastRole.ShouldBe((RoleLevel.User, null));
    }

    [Fact]
    public async Task TheOtherSessions_End_AndTheCurrentOneIsKept()
    {
        var users = Account(RoleLevel.Premium);
        var refresh = new FakeRefreshForPlan { Ended = [Guid.NewGuid(), Guid.NewGuid()] };
        var audit = new FakeAuditForPlan();

        await Handler(users, TestCaller.At(RoleLevel.Premium), audit, refresh).HandleAsync(new ChangeMyPlanRequest(DowngradePlan.Pro), Token);

        refresh.OtherSessionsRevokedFor.ShouldBe(TestCaller.DefaultUserId);
        audit.Entries.ShouldHaveSingleItem().DetailsJson!.ShouldContain("\"sessionsEnded\":2");
    }

    [Fact]
    public async Task TheChange_IsAudited_WithTheLevelsBeforeAndAfter()
    {
        var users = Account(RoleLevel.Premium);
        var audit = new FakeAuditForPlan();

        await Handler(users, TestCaller.At(RoleLevel.Premium), audit, new FakeRefreshForPlan())
            .HandleAsync(new ChangeMyPlanRequest(DowngradePlan.Pro), Token);

        var entry = audit.Entries.ShouldHaveSingleItem();
        entry.Action.ShouldBe(AuditActions.PlanDowngraded);
        entry.Action.ShouldBe("account.plan-downgraded");
        entry.ActorId.ShouldBe(TestCaller.DefaultUserId);
        entry.TargetType.ShouldBe("User");
        entry.DetailsJson!.ShouldContain("\"from\":\"premium\"");
        entry.DetailsJson!.ShouldContain("\"to\":\"pro\"");
    }

    [Theory]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public async Task AnyoneElse_IsRefusedWith403PlanNotApplicable(RoleLevel level)
    {
        var users = Account(level);

        var ex = await Should.ThrowAsync<ActionForbiddenException>(() =>
            Handler(users, TestCaller.At(level), new FakeAuditForPlan(), new FakeRefreshForPlan())
                .HandleAsync(new ChangeMyPlanRequest(DowngradePlan.Free), Token));

        ex.Code.ShouldBe(ForbiddenCodes.PlanNotApplicable);
        ex.Code.ShouldBe("plan-not-applicable");
        users.LastRole.ShouldBeNull();
    }

    [Fact]
    public async Task AnExpiredPro_IsRefusedWith403_BecauseItsEffectiveLevelIsUser()
    {
        // The roles of an expired account read as User (the level is the effective one).
        var users = Account(RoleLevel.User, proExpiresAt: null);

        await Should.ThrowAsync<ActionForbiddenException>(() =>
            Handler(users, TestCaller.At(RoleLevel.User), new FakeAuditForPlan(), new FakeRefreshForPlan())
                .HandleAsync(new ChangeMyPlanRequest(DowngradePlan.Free), Token));
    }

    [Fact]
    public async Task AGuest_IsRefusedWith401()
    {
        await Should.ThrowAsync<AccessDeniedException>(() =>
            Handler(Account(RoleLevel.Pro), TestCaller.Guest, new FakeAuditForPlan(), new FakeRefreshForPlan())
                .HandleAsync(new ChangeMyPlanRequest(DowngradePlan.Free), Token));
    }

    [Fact]
    public async Task AProToPro_IsA400_OnPlan()
    {
        var users = Account(RoleLevel.Pro);

        var ex = await Should.ThrowAsync<ValidationException>(() =>
            Handler(users, TestCaller.At(RoleLevel.Pro), new FakeAuditForPlan(), new FakeRefreshForPlan())
                .HandleAsync(new ChangeMyPlanRequest(DowngradePlan.Pro), Token));

        ex.Errors.ShouldHaveSingleItem().PropertyName.ShouldBe("plan");
        users.LastRole.ShouldBeNull();
    }

    [Fact]
    public void TheValidator_RejectsAnUnknownPlanValue()
    {
        new ChangeMyPlanRequestValidator().Validate(new ChangeMyPlanRequest((DowngradePlan)9)).IsValid.ShouldBeFalse();
        new ChangeMyPlanRequestValidator().Validate(new ChangeMyPlanRequest(DowngradePlan.Pro)).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void TheWireValues_AreFreeAndPro()
    {
        ((int)DowngradePlan.Free).ShouldBe(0);
        ((int)DowngradePlan.Pro).ShouldBe(1);
    }
}

/// <summary>A user port that remembers the role the handler set. Only the members the handler uses do anything.</summary>
internal sealed class FakeAccountForPlan(Guid id, RoleLevel level, DateTime? proExpiresAt) : IUserAdministration
{
    public (RoleLevel Level, DateTime? ProExpiresAt)? LastRole { get; private set; }

    private ManagedUser Current => new(
        id,
        "cook@example.test",
        "Cook",
        Roles.StoredRolesFor(level),
        proExpiresAt,
        TwoFactorEnabled: false,
        CreatedAt: Now.UtcDateTime,
        LockoutEnd: null);

    public Task<ManagedUser?> FindAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult<ManagedUser?>(userId == id ? Current : null);

    public Task<ManagedUser?> SetRoleAsync(Guid userId, RoleLevel newLevel, DateTime? expiresAt, bool clearPlanRequest, CancellationToken cancellationToken)
    {
        LastRole = (newLevel, expiresAt);
        return Task.FromResult<ManagedUser?>(new ManagedUser(id, "cook@example.test", "Cook", Roles.StoredRolesFor(newLevel), expiresAt, false, Now.UtcDateTime, null));
    }

    private static DateTimeOffset Now => new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);

    public Task<ManagedUserPage> ListAsync(ManagedUserQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<CreateUserResult> CreateAsync(NewManagedUser user, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ManagedUser?> SoftDeleteAsync(Guid userId, Guid deletedBy, DateTime nowUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ManagedUser?> RestoreAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<EraseUserResult> EraseAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>The refresh-token port: records the owner whose other sessions were revoked and returns the families it ended.</summary>
internal sealed class FakeRefreshForPlan : IRefreshTokenStore
{
    public IReadOnlyList<Guid> Ended { get; init; } = [];

    public Guid? OtherSessionsRevokedFor { get; private set; }

    public Task<IReadOnlyList<Guid>> RevokeOtherSessionsAsync(Guid userId, Guid? keepFamilyId, CancellationToken cancellationToken)
    {
        OtherSessionsRevokedFor = userId;
        return Task.FromResult(Ended);
    }

    public Task<IssuedRefreshToken> StartFamilyAsync(Guid userId, DateTime expiresAtUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<RefreshTokenRecord?> FindAsync(string token, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IssuedRefreshToken?> RotateAsync(RefreshTokenRecord current, DateTime expiresAtUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task RevokeFamilyAsync(Guid familyId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<Guid>> RevokeAllForUserAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<DateTime?> GetSessionStartAsync(Guid familyId, CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>The session activity port: nothing to record here.</summary>
internal sealed class FakeSessionForPlan : ISessionActivity
{
    public void Touch(Guid sessionId, DateTime nowUtc)
    {
    }

    public DateTime? LastActivity(Guid sessionId) => null;

    public void End(Guid sessionId, DateTime nowUtc)
    {
    }

    public bool IsEnded(Guid sessionId) => false;
}

/// <summary>The audit port: keeps every entry written.</summary>
internal sealed class FakeAuditForPlan : IAuditLogWriter
{
    public List<AuditEntry> Entries { get; } = [];

    public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }
}

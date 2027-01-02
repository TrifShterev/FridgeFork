using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Application.Common;
using FridgeFork.Application.Tests.Companies;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Tests.Spins;
using FridgeFork.Application.Users;
using FridgeFork.Application.Users.Account;
using FridgeFork.Application.Users.Logins;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
using Microsoft.Extensions.Logging.Abstractions;
using static FridgeFork.Application.Tests.Companies.CompanyTestData;

namespace FridgeFork.Application.Tests.Users;

/// <summary>
/// The self-service plan rules once accounts can belong to a company: an organization member's plan is chosen by the
/// company admin (403 <c>plan-managed-by-company</c> for a downgrade or a plan request; withdrawing a request stays possible),
/// and a company admin cannot delete their own account (403 <c>account-not-deletable</c>).
/// </summary>
public sealed class SelfServicePlanTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ---------------------------------------------------------------- fakes

    /// <summary>No provider tokens: nothing to revoke when an account is deleted.</summary>
    private sealed class NoStoredGrants : IExternalRefreshTokens, IExternalTokenRevocation
    {
        public Task StoreAsync(ExternalRefreshToken token, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<ExternalRefreshToken>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ExternalRefreshToken>>([]);

        public Task RemoveAsync(ExternalRefreshToken token, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> RevokeAsync(ExternalProvider provider, string refreshToken, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class FakeAccounts(UserAccount account) : IUserAccounts
    {
        public Task<UserAccount?> FindByIdAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<UserAccount?>(userId == account.Id ? account : null);

        public void SimulatePasswordCheck(string password)
        {
        }

        public Task<UserAccount?> FindByEmailAsync(string email, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CredentialCheck> CheckPasswordAsync(Guid userId, string password, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CredentialCheck> CheckAuthenticatorCodeAsync(Guid userId, string code, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ResetFailedAttemptsAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AuthenticatorSetup> GetOrCreateAuthenticatorKeyAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task EnableTwoFactorAsync(Guid userId, TwoFactorMethod method, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DisableTwoFactorAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>> GenerateRecoveryCodesAsync(Guid userId, int count, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CredentialCheck> RedeemRecoveryCodeAsync(Guid userId, string code, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<SmsCode?> GenerateSmsCodeAsync(Guid userId, SmsCodePurpose purpose, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CredentialCheck> CheckSmsCodeAsync(Guid userId, SmsCodePurpose purpose, string code, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<UserAccount?> FindByExternalLoginAsync(string provider, string providerKey, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeProfiles : IUserProfiles
    {
        public (RequestedPlan Plan, DateTime? At)? LastRequest { get; private set; }

        public Task SetRequestedPlanAsync(Guid userId, RequestedPlan plan, DateTime? requestedAtUtc, CancellationToken cancellationToken)
        {
            LastRequest = (plan, requestedAtUtc);
            return Task.CompletedTask;
        }

        public Task<ProfileRecord?> GetAsync(Guid userId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> UpdateAsync(Guid userId, ProfileFields profile, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<string?> SetAvatarAsync(Guid userId, AvatarKind kind, string? presetId, string? imageKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private static UserAccount Account(RoleLevel level, Guid? organizationId = null, bool companyAdmin = false) => new(
        MemberId,
        "member@example.test",
        "Member",
        companyAdmin ? [.. Roles.StoredRolesFor(level), Roles.CompanyAdmin] : Roles.StoredRolesFor(level),
        TwoFactorEnabled: false,
        HasAuthenticatorKey: false,
        LockoutEnd: null,
        EmailConfirmed: true,
        OrganizationId: organizationId,
        OrganizationName: organizationId is null ? null : "E2E Company",
        OrganizationActive: organizationId is not null);

    private static RequestPlanHandler RequestHandler(UserAccount account, FakeProfiles profiles, RoleLevel level) =>
        new(profiles, new FakeAccounts(account), TestCaller.At(level, MemberId), new PlanLimitsOptions(), new FixedUtcClock(Now));

    private static ChangeMyPlanHandler DowngradeHandler(UserAccount account, RoleLevel level, FakeAuditForPlan audit) =>
        new(new FakeUserDirectory(User(MemberId, level, organizationId: account.OrganizationId)), new FakeRefreshForPlan(), new FakeSessionForPlan(), audit,
            TestCaller.At(level, MemberId), new FixedUtcClock(Now));

    // ---------------------------------------------------------------- plan requests

    [Theory]
    [InlineData(PlanChoice.ProMonthly)]
    [InlineData(PlanChoice.ProYearly)]
    [InlineData(PlanChoice.PremiumMonthly)]
    [InlineData(PlanChoice.PremiumYearly)]
    public async Task AnOrganizationMember_AskingForAPlan_Is403_PlanManagedByCompany(PlanChoice plan)
    {
        var profiles = new FakeProfiles();

        var ex = await Should.ThrowAsync<ActionForbiddenException>(
            () => RequestHandler(Account(RoleLevel.User, OrgId), profiles, RoleLevel.User).HandleAsync(new PlanRequestRequest(plan), Token));

        ex.Code.ShouldBe("plan-managed-by-company");
        profiles.LastRequest.ShouldBeNull();
    }

    [Fact]
    public async Task AnOrganizationMember_WithdrawingARequest_IsStillAllowed()
    {
        var profiles = new FakeProfiles();

        await RequestHandler(Account(RoleLevel.User, OrgId), profiles, RoleLevel.User).HandleAsync(new PlanRequestRequest(PlanChoice.Free), Token);

        profiles.LastRequest.ShouldBe((RequestedPlan.None, null));
    }

    [Fact]
    public async Task AnAccountWithoutACompany_StillAsksForAPlan()
    {
        var profiles = new FakeProfiles();

        await RequestHandler(Account(RoleLevel.User), profiles, RoleLevel.User).HandleAsync(new PlanRequestRequest(PlanChoice.ProMonthly), Token);

        profiles.LastRequest.ShouldNotBeNull().Plan.ShouldBe(RequestedPlan.ProMonthly);
    }

    // ---------------------------------------------------------------- downgrades

    [Theory]
    [InlineData(RoleLevel.Pro, DowngradePlan.Free)]
    [InlineData(RoleLevel.Premium, DowngradePlan.Free)]
    [InlineData(RoleLevel.Premium, DowngradePlan.Pro)]
    public async Task AnOrganizationMember_Downgrading_Is403_PlanManagedByCompany(RoleLevel level, DowngradePlan plan)
    {
        var audit = new FakeAuditForPlan();

        var ex = await Should.ThrowAsync<ActionForbiddenException>(
            () => DowngradeHandler(Account(level, OrgId), level, audit).HandleAsync(new ChangeMyPlanRequest(plan), Token));

        ex.Code.ShouldBe("plan-managed-by-company");
        audit.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnOrganizationMemberAtUser_Downgrading_IsAlsoThePlanManagedRefusal_NotPlanNotApplicable()
    {
        var ex = await Should.ThrowAsync<ActionForbiddenException>(
            () => DowngradeHandler(Account(RoleLevel.User, OrgId), RoleLevel.User, new FakeAuditForPlan())
                .HandleAsync(new ChangeMyPlanRequest(DowngradePlan.Free), Token));

        ex.Code.ShouldBe("plan-managed-by-company");
    }

    [Fact]
    public async Task AProMemberWithoutACompany_StillDowngrades()
    {
        var users = new FakeUserDirectory(User(MemberId, RoleLevel.Pro));
        var handler = new ChangeMyPlanHandler(
            users, new FakeRefreshForPlan(), new FakeSessionForPlan(), new FakeAuditForPlan(), TestCaller.At(RoleLevel.Pro, MemberId), new FixedUtcClock(Now));

        await handler.HandleAsync(new ChangeMyPlanRequest(DowngradePlan.Free), Token);

        users.LastRole.ShouldNotBeNull().Level.ShouldBe(RoleLevel.User);
    }

    // ---------------------------------------------------------------- deleting one's own account

    private static DeleteMyAccountHandler DeleteHandler(UserAccount account, FakeAuditForPlan audit) => new(
        new FakeAccounts(account),
        new FakeUserDirectory(),
        new FakeRefreshForPlan(),
        new FakeSessionForPlan(),
        audit,
        TestCaller.At(account.Level, MemberId),
        new AuthSettings(),
        new FixedUtcClock(Now),
        new ExternalGrants(new NoStoredGrants(), new NoStoredGrants(), NullLogger<ExternalGrants>.Instance),
        renewals: null!); // every test here is refused before a plan is touched

    [Fact]
    public async Task ACompanyAdmin_DeletingTheirOwnAccount_Is403_AccountNotDeletable()
    {
        var audit = new FakeAuditForPlan();

        var ex = await Should.ThrowAsync<ActionForbiddenException>(
            () => DeleteHandler(Account(RoleLevel.Premium, OrgId, companyAdmin: true), audit).HandleAsync(new DeleteMyAccountRequest("x"), Token));

        ex.Code.ShouldBe("account-not-deletable");
        audit.Entries.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public async Task AnAdmin_DeletingTheirOwnAccount_StaysRefused(RoleLevel level)
    {
        var ex = await Should.ThrowAsync<ActionForbiddenException>(
            () => DeleteHandler(Account(level), new FakeAuditForPlan()).HandleAsync(new DeleteMyAccountRequest("x"), Token));

        ex.Code.ShouldBe("account-not-deletable");
    }
}

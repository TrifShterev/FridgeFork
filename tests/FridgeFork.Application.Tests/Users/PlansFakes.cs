using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Features;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Tests.Users;

/// <summary>An <see cref="IUserAccounts"/> that only answers <see cref="FindByIdAsync"/> (all the plans handler reads).</summary>
internal sealed class FindOnlyAccounts(params UserAccount[] accounts) : IUserAccounts
{
    public Task<UserAccount?> FindByIdAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(accounts.FirstOrDefault(a => a.Id == userId));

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

    public static UserAccount Account(Guid id, Domain.Billing.PriceRegion region, RoleLevel level = RoleLevel.User) => new(
        id, "member@example.test", "Member", Roles.StoredRolesFor(level), TwoFactorEnabled: false, HasAuthenticatorKey: false, LockoutEnd: null,
        PriceRegion: region);
}

/// <summary>A switch-board <see cref="IFeatureAvailability"/>: a global value and an optional company override.</summary>
internal sealed class FakeFeatureAvailability(bool global, bool? companyOverride = null) : IFeatureAvailability
{
    public Task<FeatureGlobalState> GetGlobalAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult(new FeatureGlobalState(global, FeatureSource.Configuration, null));

    public Task<bool> IsEnabledForAsync(string key, Guid? organizationId, bool organizationActive, CancellationToken cancellationToken) =>
        Task.FromResult(organizationId is not null && organizationActive && companyOverride is { } value ? value : global);

    public bool ConfigurationDefault(string key) => global;
}

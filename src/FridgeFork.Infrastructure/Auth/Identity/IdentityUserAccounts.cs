using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Auth.Identity;

/// <summary>
/// <see cref="IUserAccounts"/> over ASP.NET Core Identity's <see cref="UserManager{TUser}"/>. Lockout uses Identity's
/// counters (<c>AccessFailedCount</c>, <c>LockoutEnd</c>; 5 failures → 15 minutes, see <c>AddAuth()</c>). The
/// authenticator key lives where Identity keeps it (<c>AspNetUserTokens</c>), so the importer's
/// <c>create-admin</c> / e2e seed and the API agree.
/// </summary>
public sealed class IdentityUserAccounts(
    UserManager<ApplicationUser> users,
    IPasswordHasher<ApplicationUser> hasher,
    TotpReplayGuard replayGuard,
    TimeProvider timeProvider,
    IOptions<AuthOptions> options) : IUserAccounts
{
    private static string? s_dummyHash;

    public async Task<UserAccount?> FindByEmailAsync(string email, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        var user = await users.FindByEmailAsync(email);
        return user is null ? null : await MapAsync(user);
    }

    public async Task<UserAccount?> FindByIdAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        return user is null ? null : await MapAsync(user);
    }

    public async Task<CredentialCheck> CheckPasswordAsync(Guid userId, string password, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            SimulatePasswordCheck(password);
            return new CredentialCheck(CredentialCheckStatus.Failed);
        }

        if (await users.IsLockedOutAsync(user))
        {
            return new CredentialCheck(CredentialCheckStatus.LockedOut, LockoutEnd: user.LockoutEnd);
        }

        return await users.CheckPasswordAsync(user, password)
            ? CredentialCheck.Success
            : await FailAsync(user);
    }

    public void SimulatePasswordCheck(string password)
    {
        var dummy = new ApplicationUser();
        var hash = s_dummyHash ??= hasher.HashPassword(dummy, Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)));
        _ = hasher.VerifyHashedPassword(dummy, hash, password ?? string.Empty);
    }

    public async Task<CredentialCheck> CheckAuthenticatorCodeAsync(Guid userId, string code, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return new CredentialCheck(CredentialCheckStatus.Failed);
        }

        if (await users.IsLockedOutAsync(user))
        {
            return new CredentialCheck(CredentialCheckStatus.LockedOut, LockoutEnd: user.LockoutEnd);
        }

        var normalized = (code ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        var valid = !string.IsNullOrEmpty(await users.GetAuthenticatorKeyAsync(user))
            && await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, normalized);

        // A valid code is accepted once: a replay (e.g. a shoulder-surfed or intercepted code) counts as a failure.
        return valid && replayGuard.TryUse(user.Id, normalized)
            ? CredentialCheck.Success
            : await FailAsync(user);
    }

    public async Task ResetFailedAttemptsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is not null)
        {
            await users.ResetAccessFailedCountAsync(user);
        }
    }

    public async Task<AuthenticatorSetup> GetOrCreateAuthenticatorKeyAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString())
            ?? throw new InvalidOperationException("The account does not exist.");

        var key = await users.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
        {
            Throw(await users.ResetAuthenticatorKeyAsync(user));
            key = await users.GetAuthenticatorKeyAsync(user)
                ?? throw new InvalidOperationException("The authenticator key could not be created.");
        }

        var issuer = options.Value.AuthenticatorIssuer;
        var label = Uri.EscapeDataString(issuer) + ":" + Uri.EscapeDataString(user.Email ?? user.UserName ?? user.Id.ToString());
        var uri = $"otpauth://totp/{label}?secret={key}&issuer={Uri.EscapeDataString(issuer)}&digits=6&period=30";
        return new AuthenticatorSetup(Group(key), uri);
    }

    public async Task EnableTwoFactorAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString())
            ?? throw new InvalidOperationException("The account does not exist.");
        Throw(await users.SetTwoFactorEnabledAsync(user, true));
    }

    private async Task<CredentialCheck> FailAsync(ApplicationUser user)
    {
        // Counts the failure; the MaxFailedAccessAttempts-th one sets LockoutEnd (and resets the counter).
        await users.AccessFailedAsync(user);
        return await users.IsLockedOutAsync(user)
            ? new CredentialCheck(CredentialCheckStatus.LockedOut, LockedOutNow: true, LockoutEnd: user.LockoutEnd)
            : new CredentialCheck(CredentialCheckStatus.Failed);
    }

    private async Task<UserAccount> MapAsync(ApplicationUser user)
    {
        var roles = await users.GetRolesAsync(user);
        var key = await users.GetAuthenticatorKeyAsync(user);
        return new UserAccount(
            user.Id,
            user.Email ?? user.UserName ?? string.Empty,
            user.DisplayName,
            EffectiveRoles(roles, user.ProExpiresAt, timeProvider.GetUtcNow().UtcDateTime),
            user.TwoFactorEnabled,
            !string.IsNullOrEmpty(key),
            user.LockoutEnd,
            user.ProExpiresAt is { } expires ? new DateTimeOffset(DateTime.SpecifyKind(expires, DateTimeKind.Utc)) : null,
            user.PreferredLanguage,
            user.CommentEmails);
    }

    /// <summary>
    /// The roles that go into the access token: the stored roles, ordered, without <c>Pro</c> once
    /// <paramref name="proExpiresAt"/> has passed. Only the Pro role is affected: Admin and SuperAdmin keep every Pro
    /// feature through the ladder, whatever the expiry says.
    /// </summary>
    public static IReadOnlyList<string> EffectiveRoles(IEnumerable<string> storedRoles, DateTime? proExpiresAt, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(storedRoles);
        var expired = proExpiresAt is { } expires && DateTime.SpecifyKind(expires, DateTimeKind.Utc) <= nowUtc;
        return [.. storedRoles
            .Where(role => !(expired && string.Equals(role, Roles.Pro, StringComparison.OrdinalIgnoreCase)))
            .Order(StringComparer.Ordinal)];
    }

    private static string Group(string key)
    {
        var builder = new StringBuilder(key.Length + (key.Length / 4));
        for (var i = 0; i < key.Length; i += 4)
        {
            if (i > 0)
            {
                builder.Append(' ');
            }

            builder.Append(key.AsSpan(i, Math.Min(4, key.Length - i)));
        }

        return builder.ToString().ToLowerInvariant();
    }

    private static void Throw(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException("Identity update failed: " + string.Join(", ", result.Errors.Select(e => e.Code)));
        }
    }
}

/// <summary>
/// Remembers accepted TOTP codes per account for 2 minutes (longer than the ±1 step window Identity accepts), so a
/// code works once. In memory: the deployment runs one replica.
/// </summary>
public sealed class TotpReplayGuard(TimeProvider timeProvider)
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(2);
    private readonly ConcurrentDictionary<(Guid UserId, string Code), DateTimeOffset> _used = new();

    /// <summary>Marks the code used; false when it was already used within the window.</summary>
    public bool TryUse(Guid userId, string code)
    {
        var now = timeProvider.GetUtcNow();
        foreach (var (key, at) in _used)
        {
            if (now - at > Window)
            {
                _used.TryRemove(key, out _);
            }
        }

        return _used.TryAdd((userId, code), now);
    }
}

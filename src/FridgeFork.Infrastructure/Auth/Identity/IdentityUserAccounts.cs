using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Auth.Identity;

/// <summary>
/// <see cref="IUserAccounts"/> over ASP.NET Core Identity's <see cref="UserManager{TUser}"/>. Failed passwords and codes
/// are throttled progressively (<see cref="LoginThrottlePolicy"/>) on Identity's columns plus one of our own:
/// <c>AccessFailedCount</c> counts the failures of the current window, <c>FailedLoginWindowStartedAt</c> is when that
/// window opened (its first failure; it lasts <see cref="AuthSettings.FailureWindow"/>), and <c>LockoutEnd</c> is when the
/// current throttle delay ends. Identity's own <c>AccessFailedAsync</c> (fixed N failures → fixed lockout) is not used.
/// Lockout is judged on the injected <see cref="TimeProvider"/>, not Identity's wall clock. The authenticator key lives
/// where Identity keeps it (<c>AspNetUserTokens</c>), so the importer's <c>create-admin</c> / e2e seed and the API agree.
/// </summary>
public sealed class IdentityUserAccounts(
    UserManager<ApplicationUser> users,
    IPasswordHasher<ApplicationUser> hasher,
    TotpReplayGuard replayGuard,
    FridgeForkDbContext db,
    TimeProvider timeProvider,
    AuthSettings settings,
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

        if (IsLockedOut(user))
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

        if (IsLockedOut(user))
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
        for (var attempt = 1; user is not null; attempt++)
        {
            var result = await ResetThrottleAsync(users, user);
            if (result.Succeeded)
            {
                return;
            }

            // A concurrent failed check (e.g. a second redeem of the same recovery code) bumped the row: reload and retry.
            if (!IsConcurrencyFailure(result) || attempt >= MaxConcurrencyRetries)
            {
                Throw(result);
            }

            await DiscardPendingChangesAsync();
            if (db.Entry(user).State == EntityState.Detached)
            {
                return;
            }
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

    public async Task EnableTwoFactorAsync(Guid userId, TwoFactorMethod method, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString())
            ?? throw new InvalidOperationException("The account does not exist.");
        user.TwoFactorMethod = method;
        if (method == TwoFactorMethod.Sms)
        {
            user.PhoneNumberConfirmed = true;
        }

        // Saves the method (and the confirmed phone) together with the flag; also changes the security stamp.
        Throw(await users.SetTwoFactorEnabledAsync(user, true));
    }

    public async Task DisableTwoFactorAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString())
            ?? throw new InvalidOperationException("The account does not exist.");
        user.TwoFactorMethod = null;
        Throw(await users.SetTwoFactorEnabledAsync(user, false));
        // A new key (the old authenticator entry stops working) and no recovery codes; both also change the security stamp.
        Throw(await users.ResetAuthenticatorKeyAsync(user));
        Throw(await users.RemoveAuthenticationTokenAsync(user, RecoveryCodes.TokenProvider, RecoveryCodes.TokenName));
        // Any SMS code still waiting stops working too.
        foreach (var purpose in Enum.GetValues<SmsCodePurpose>())
        {
            if (await users.GetAuthenticationTokenAsync(user, SmsCodes.TokenProvider, SmsCodes.TokenName(purpose)) is not null)
            {
                Throw(await users.RemoveAuthenticationTokenAsync(user, SmsCodes.TokenProvider, SmsCodes.TokenName(purpose)));
            }
        }
    }

    public async Task<IReadOnlyList<string>> GenerateRecoveryCodesAsync(Guid userId, int count, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        var user = await users.FindByIdAsync(userId.ToString())
            ?? throw new InvalidOperationException("The account does not exist.");
        var codes = RecoveryCodes.Create(count);
        Throw(await users.SetAuthenticationTokenAsync(
            user, RecoveryCodes.TokenProvider, RecoveryCodes.TokenName, string.Join(';', codes.Select(RecoveryCodes.Hash))));
        return codes;
    }

    public async Task<CredentialCheck> RedeemRecoveryCodeAsync(Guid userId, string code, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return new CredentialCheck(CredentialCheckStatus.Failed);
        }

        if (IsLockedOut(user))
        {
            return new CredentialCheck(CredentialCheckStatus.LockedOut, LockoutEnd: user.LockoutEnd);
        }

        // Only SHA-256 hashes are stored. The matching hash is removed, so a code works once; when two requests redeem the
        // same code at once, the user row's concurrency stamp lets only one save win.
        var stored = await users.GetAuthenticationTokenAsync(user, RecoveryCodes.TokenProvider, RecoveryCodes.TokenName);
        if (RecoveryCodes.Redeem(stored, code) is not { } remaining)
        {
            return await FailAsync(user);
        }

        var saved = await users.SetAuthenticationTokenAsync(user, RecoveryCodes.TokenProvider, RecoveryCodes.TokenName, remaining);
        if (saved.Succeeded)
        {
            return CredentialCheck.Success;
        }

        if (!IsConcurrencyFailure(saved))
        {
            Throw(saved);
        }

        // A concurrent request used this code first (or changed the account): a plain failed check, never a 500.
        await DiscardPendingChangesAsync();
        return new CredentialCheck(CredentialCheckStatus.Failed);
    }

    public async Task<SmsCode?> GenerateSmsCodeAsync(Guid userId, SmsCodePurpose purpose, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null || string.IsNullOrWhiteSpace(user.PhoneNumber))
        {
            return null;
        }

        // A fresh random code per send (never Identity's time-step phone token: two sends in the same step would carry the
        // same code, and the second would look like a replay). Stored hashed and bound to the purpose, the number and the
        // security stamp; it replaces the previous code of this purpose.
        var code = SmsCodes.NewCode();
        var stored = SmsCodes.Protect(purpose, user.PhoneNumber, user.SecurityStamp, code, timeProvider.GetUtcNow() + SmsTwoFactorPolicy.CodeLifetime);
        var saved = await users.SetAuthenticationTokenAsync(user, SmsCodes.TokenProvider, SmsCodes.TokenName(purpose), stored);
        if (!saved.Succeeded)
        {
            if (!IsConcurrencyFailure(saved))
            {
                Throw(saved);
            }

            // Another request changed the account meanwhile: retry once on fresh values.
            await DiscardPendingChangesAsync();
            if (db.Entry(user).State == EntityState.Detached || string.IsNullOrWhiteSpace(user.PhoneNumber))
            {
                return null;
            }

            stored = SmsCodes.Protect(purpose, user.PhoneNumber, user.SecurityStamp, code, timeProvider.GetUtcNow() + SmsTwoFactorPolicy.CodeLifetime);
            Throw(await users.SetAuthenticationTokenAsync(user, SmsCodes.TokenProvider, SmsCodes.TokenName(purpose), stored));
        }

        return new SmsCode(user.PhoneNumber, code);
    }

    public async Task<CredentialCheck> CheckSmsCodeAsync(Guid userId, SmsCodePurpose purpose, string code, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return new CredentialCheck(CredentialCheckStatus.Failed);
        }

        if (IsLockedOut(user))
        {
            return new CredentialCheck(CredentialCheckStatus.LockedOut, LockoutEnd: user.LockoutEnd);
        }

        var normalized = (code ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        var name = SmsCodes.TokenName(purpose);
        var entry = SmsCodes.Parse(await users.GetAuthenticationTokenAsync(user, SmsCodes.TokenProvider, name));
        var usable = entry is not null
            && !string.IsNullOrWhiteSpace(user.PhoneNumber)
            && entry.ExpiresAtUnixSeconds > timeProvider.GetUtcNow().ToUnixTimeSeconds()
            && entry.Attempts < SmsTwoFactorPolicy.MaxCodeAttempts;

        if (usable && SmsCodes.Matches(entry!, purpose, user.PhoneNumber!, user.SecurityStamp, normalized))
        {
            // Consumed on use, so it works once. When two requests present the same code at once, the user row's
            // concurrency stamp lets only one removal win; the other is a plain failed check.
            var removed = await users.RemoveAuthenticationTokenAsync(user, SmsCodes.TokenProvider, name);
            if (removed.Succeeded)
            {
                return CredentialCheck.Success;
            }

            if (!IsConcurrencyFailure(removed))
            {
                Throw(removed);
            }

            await DiscardPendingChangesAsync();
            return new CredentialCheck(CredentialCheckStatus.Failed);
        }

        if (entry is not null)
        {
            // A wrong guess uses up one of the code's attempts; a spent or expired code is discarded. Losing this write to
            // a concurrent request is harmless: the failure below still counts toward the login throttle.
            var attempts = entry.Attempts + 1;
            var spent = !usable || attempts >= SmsTwoFactorPolicy.MaxCodeAttempts;
            var result = spent
                ? await users.RemoveAuthenticationTokenAsync(user, SmsCodes.TokenProvider, name)
                : await users.SetAuthenticationTokenAsync(user, SmsCodes.TokenProvider, name, SmsCodes.Format(entry with { Attempts = attempts }));
            if (!result.Succeeded)
            {
                if (!IsConcurrencyFailure(result))
                {
                    Throw(result);
                }

                await DiscardPendingChangesAsync();
                if (db.Entry(user).State == EntityState.Detached)
                {
                    return new CredentialCheck(CredentialCheckStatus.Failed);
                }
            }
        }

        return await FailAsync(user);
    }

    public async Task<UserAccount?> FindByExternalLoginAsync(string provider, string providerKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(providerKey))
        {
            return null;
        }

        var user = await users.FindByLoginAsync(provider, providerKey);
        return user is null ? null : await MapAsync(user);
    }

    /// <summary>
    /// Zeroes the failure count and closes the window (a complete sign-in, a password reset). Writes only when something
    /// changes. Does not touch <c>LockoutEnd</c>: callers that must lift a lockout clear it themselves.
    /// </summary>
    internal static Task<IdentityResult> ResetThrottleAsync(UserManager<ApplicationUser> users, ApplicationUser user)
    {
        if (user.AccessFailedCount == 0 && user.FailedLoginWindowStartedAt is null)
        {
            return Task.FromResult(IdentityResult.Success);
        }

        user.AccessFailedCount = 0;
        user.FailedLoginWindowStartedAt = null;
        return users.UpdateAsync(user);
    }

    private bool IsLockedOut(ApplicationUser user) =>
        user.LockoutEnabled && user.LockoutEnd is { } end && end > timeProvider.GetUtcNow();

    private async Task<CredentialCheck> FailAsync(ApplicationUser user)
    {
        for (var attempt = 1; ; attempt++)
        {
            var now = timeProvider.GetUtcNow();

            // A window opens at the first failure and lasts FailureWindow; after that the count starts again from zero,
            // even while failures continue. Attempts made while locked out never get here, so they don't count.
            if (user.AccessFailedCount <= 0
                || user.FailedLoginWindowStartedAt is not { } started
                || now - new DateTimeOffset(DateTime.SpecifyKind(started, DateTimeKind.Utc)) >= settings.FailureWindow)
            {
                user.AccessFailedCount = 0;
                user.FailedLoginWindowStartedAt = now.UtcDateTime;
            }

            user.AccessFailedCount++;
            var delay = LoginThrottlePolicy.DelayAfter(user.AccessFailedCount, settings);
            var lockedNow = delay > TimeSpan.Zero && user.LockoutEnabled;
            if (lockedNow)
            {
                user.LockoutEnd = now + delay;
            }

            var result = await users.UpdateAsync(user);
            if (result.Succeeded)
            {
                return lockedNow
                    ? new CredentialCheck(CredentialCheckStatus.LockedOut, LockedOutNow: true, LockoutEnd: user.LockoutEnd)
                    : new CredentialCheck(CredentialCheckStatus.Failed);
            }

            if (!IsConcurrencyFailure(result))
            {
                Throw(result);
            }

            // A concurrent request (another failed or successful check) changed the row first. Reload and count this
            // failure on the fresh values, so concurrent guesses still pay into the throttle; never a 500.
            await DiscardPendingChangesAsync();
            if (db.Entry(user).State == EntityState.Detached || attempt >= MaxConcurrencyRetries)
            {
                return new CredentialCheck(CredentialCheckStatus.Failed);
            }

            if (IsLockedOut(user))
            {
                return new CredentialCheck(CredentialCheckStatus.LockedOut, LockoutEnd: user.LockoutEnd);
            }
        }
    }

    private const int MaxConcurrencyRetries = 3;

    private static bool IsConcurrencyFailure(IdentityResult result) =>
        result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure));

    /// <summary>
    /// After a save lost to a concurrent request, drops this scope's unsaved account changes (the user row and its tokens)
    /// and reloads them from the database, so later saves in the request neither retry nor trip over them.
    /// </summary>
    private async Task DiscardPendingChangesAsync()
    {
        var pending = db.ChangeTracker.Entries()
            .Where(e => e.Entity is ApplicationUser or IdentityUserToken<Guid>)
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();
        foreach (var entry in pending)
        {
            if (entry.State == EntityState.Added)
            {
                entry.State = EntityState.Detached;
            }
            else
            {
                await entry.ReloadAsync(); // detaches the entry when the row is gone
            }
        }

        // The user row may be Unchanged but stale (another request saved it); refresh it too.
        foreach (var entry in db.ChangeTracker.Entries<ApplicationUser>().Where(e => e.State == EntityState.Unchanged).ToList())
        {
            await entry.ReloadAsync();
        }
    }

    private async Task<UserAccount> MapAsync(ApplicationUser user)
    {
        var roles = await users.GetRolesAsync(user);
        var key = await users.GetAuthenticatorKeyAsync(user);
        var logins = await users.GetLoginsAsync(user);
        var acceptedLegalVersion = await db.UserConsents
            .AsNoTracking()
            .Where(c => c.UserId == user.Id)
            .OrderByDescending(c => c.AcceptedAt)
            .Select(c => c.DocumentVersion)
            .FirstOrDefaultAsync();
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
            user.CommentEmails,
            user.EmailConfirmed,
            HasPassword: !string.IsNullOrEmpty(user.PasswordHash),
            user.AvatarKind,
            user.AvatarPresetId,
            user.AvatarImageKey,
            user.RequestedPlan,
            user.PlanRequestedAt is { } requested ? new DateTimeOffset(DateTime.SpecifyKind(requested, DateTimeKind.Utc)) : null,
            [.. logins.Select(l => l.LoginProvider).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            acceptedLegalVersion,
            user.TwoFactorEnabled ? user.TwoFactorMethod : null);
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

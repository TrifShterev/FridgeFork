using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Organizations;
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
/// Counting a failure and resetting the count are atomic SQL updates (never a read-modify-write of a loaded user), so
/// concurrent guesses are each counted and a racing success or reset never fails with a 500. Because those updates
/// change the user row's concurrency stamp, single-use codes (recovery and SMS codes) are consumed by a compare-and-swap
/// on their own token row rather than through the user row, and other saves through <see cref="UserManager{TUser}"/>
/// are redone on reloaded values when they lose to a concurrent request.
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
        // One atomic UPDATE: it cannot lose a race (and so never 500s) however many failed checks run beside it. It
        // writes only when something changes, and leaves LockoutEnd alone (callers that must lift a lockout clear it).
        // A new concurrency stamp makes any stale copy of the row (held by a concurrent request) fail its next save
        // instead of writing an old count back.
        var stamp = Guid.NewGuid().ToString();
        var changed = await db.Users
            .Where(u => u.Id == userId && (u.AccessFailedCount != 0 || u.FailedLoginWindowStartedAt != null))
            .ExecuteUpdateAsync(set => set
                .SetProperty(u => u.AccessFailedCount, 0)
                .SetProperty(u => u.FailedLoginWindowStartedAt, (DateTime?)null)
                .SetProperty(u => u.ConcurrencyStamp, stamp),
                cancellationToken);
        if (changed > 0)
        {
            await ReloadTrackedUserAsync(db, userId);
        }
    }

    public async Task<AuthenticatorSetup> GetOrCreateAuthenticatorKeyAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await SaveUserAsync(userId, async u =>
                string.IsNullOrEmpty(await users.GetAuthenticatorKeyAsync(u))
                    ? await users.ResetAuthenticatorKeyAsync(u)
                    : IdentityResult.Success)
            ?? throw new InvalidOperationException("The account does not exist.");
        var key = await users.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
        {
            throw new InvalidOperationException("The authenticator key could not be created.");
        }

        var issuer = options.Value.AuthenticatorIssuer;
        var label = Uri.EscapeDataString(issuer) + ":" + Uri.EscapeDataString(user.Email ?? user.UserName ?? user.Id.ToString());
        var uri = $"otpauth://totp/{label}?secret={key}&issuer={Uri.EscapeDataString(issuer)}&digits=6&period=30";
        return new AuthenticatorSetup(Group(key), uri);
    }

    public async Task EnableTwoFactorAsync(Guid userId, TwoFactorMethod method, CancellationToken cancellationToken)
    {
        // Saves the method (and the confirmed phone) together with the flag; also changes the security stamp.
        _ = await SaveUserAsync(userId, u =>
            {
                u.TwoFactorMethod = method;
                if (method == TwoFactorMethod.Sms)
                {
                    u.PhoneNumberConfirmed = true;
                }

                return users.SetTwoFactorEnabledAsync(u, true);
            })
            ?? throw new InvalidOperationException("The account does not exist.");
    }

    public async Task DisableTwoFactorAsync(Guid userId, CancellationToken cancellationToken)
    {
        _ = await SaveUserAsync(userId, u =>
            {
                u.TwoFactorMethod = null;
                return users.SetTwoFactorEnabledAsync(u, false);
            })
            ?? throw new InvalidOperationException("The account does not exist.");

        // A new key (the old authenticator entry stops working) and no recovery codes; both also change the security stamp.
        await SaveUserAsync(userId, users.ResetAuthenticatorKeyAsync);
        await SaveUserAsync(userId, u => users.RemoveAuthenticationTokenAsync(u, RecoveryCodes.TokenProvider, RecoveryCodes.TokenName));

        // Any SMS code still waiting stops working too.
        foreach (var purpose in Enum.GetValues<SmsCodePurpose>())
        {
            var name = SmsCodes.TokenName(purpose);
            if (await ReadTokenAsync(userId, name) is not null)
            {
                await SaveUserAsync(userId, u => users.RemoveAuthenticationTokenAsync(u, SmsCodes.TokenProvider, name));
            }
        }
    }

    public async Task<IReadOnlyList<string>> GenerateRecoveryCodesAsync(Guid userId, int count, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        var codes = RecoveryCodes.Create(count);
        var hashes = string.Join(';', codes.Select(RecoveryCodes.Hash));
        _ = await SaveUserAsync(userId, u => users.SetAuthenticationTokenAsync(u, RecoveryCodes.TokenProvider, RecoveryCodes.TokenName, hashes))
            ?? throw new InvalidOperationException("The account does not exist.");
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

        // Only SHA-256 hashes are stored. The matching hash is removed with a compare-and-swap on the token row itself (not
        // on the user row's concurrency stamp, which every concurrent failed check changes): the swap succeeds only while
        // the row still holds the list this request read, and only while the account is not locked out. So a code works
        // once even when two requests redeem it together, and wrong guesses running beside a correct code cannot make it
        // fail. A lost swap means the list changed (another code was redeemed, or new codes were issued): read it again.
        for (var attempt = 1; attempt <= MaxTokenSwapAttempts; attempt++)
        {
            var stored = await ReadTokenAsync(user.Id, RecoveryCodes.TokenName);
            if (stored is null || RecoveryCodes.Redeem(stored, code) is not { } remaining)
            {
                // Not in the list on the first read: a wrong (or already used) code, counted. Gone on a later read: a
                // concurrent request used this very code, or replaced the list; refused, but that race is not a guess.
                return attempt == 1 ? await FailAsync(user) : new CredentialCheck(CredentialCheckStatus.Failed);
            }

            if (await SwapTokenAsync(user.Id, RecoveryCodes.TokenName, stored, remaining, requireUnlocked: true))
            {
                return CredentialCheck.Success;
            }

            if (await ActiveLockoutEndAsync(user.Id) is { } lockoutEnd)
            {
                return new CredentialCheck(CredentialCheckStatus.LockedOut, LockoutEnd: lockoutEnd);
            }
        }

        // The list kept changing under us (only possible with many codes redeemed at once): refused, not counted.
        return new CredentialCheck(CredentialCheckStatus.Failed);
    }

    public async Task<SmsCode?> GenerateSmsCodeAsync(Guid userId, SmsCodePurpose purpose, CancellationToken cancellationToken)
    {
        // A fresh random code per send (never Identity's time-step phone token: two sends in the same step would carry the
        // same code, and the second would look like a replay). Stored hashed and bound to the purpose, the number and the
        // security stamp; it replaces the previous code of this purpose. A save lost to a concurrent request (e.g. a
        // failed sign-in check) is redone on fresh values.
        var code = SmsCodes.NewCode();
        string? phone = null;
        var user = await SaveUserAsync(userId, u =>
        {
            phone = u.PhoneNumber;
            if (string.IsNullOrWhiteSpace(phone))
            {
                return Task.FromResult(IdentityResult.Success);
            }

            var stored = SmsCodes.Protect(purpose, phone, u.SecurityStamp, code, timeProvider.GetUtcNow() + SmsTwoFactorPolicy.CodeLifetime);
            return users.SetAuthenticationTokenAsync(u, SmsCodes.TokenProvider, SmsCodes.TokenName(purpose), stored);
        });

        return user is null || string.IsNullOrWhiteSpace(phone) ? null : new SmsCode(phone, code);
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

        bool Usable(SmsCodes.Entry? e) =>
            e is not null
            && !string.IsNullOrWhiteSpace(user.PhoneNumber)
            && e.ExpiresAtUnixSeconds > timeProvider.GetUtcNow().ToUnixTimeSeconds()
            && e.Attempts < SmsTwoFactorPolicy.MaxCodeAttempts;

        // The code row is changed only by compare-and-swap on its own value (not on the user row's concurrency stamp,
        // which every concurrent failed check changes), so wrong guesses racing a correct code cannot make it fail, and
        // each wrong guess uses up exactly one of the code's attempts.
        var raw = await ReadTokenAsync(user.Id, name);
        var entry = SmsCodes.Parse(raw);
        if (Usable(entry) && SmsCodes.Matches(entry!, purpose, user.PhoneNumber!, user.SecurityStamp, normalized))
        {
            for (var attempt = 1; attempt <= MaxTokenSwapAttempts; attempt++)
            {
                // Consumed on use (deleted only while it still holds what we read and the account is not locked out), so
                // it works once even when two requests present it together.
                if (await SwapTokenAsync(user.Id, name, raw!, replacement: null, requireUnlocked: true))
                {
                    return CredentialCheck.Success;
                }

                if (await ActiveLockoutEndAsync(user.Id) is { } lockoutEnd)
                {
                    return new CredentialCheck(CredentialCheckStatus.LockedOut, LockoutEnd: lockoutEnd);
                }

                // The row changed: usually a concurrent wrong guess used one attempt. Look again; if the code is gone,
                // spent or replaced, this request lost a race, which is refused but not counted as a guess.
                raw = await ReadTokenAsync(user.Id, name);
                entry = SmsCodes.Parse(raw);
                if (!Usable(entry) || !SmsCodes.Matches(entry!, purpose, user.PhoneNumber!, user.SecurityStamp, normalized))
                {
                    return new CredentialCheck(CredentialCheckStatus.Failed);
                }
            }

            return new CredentialCheck(CredentialCheckStatus.Failed);
        }

        // A wrong guess uses up one of the code's attempts; a spent or expired code is discarded.
        for (var attempt = 1; entry is not null && attempt <= MaxTokenSwapAttempts; attempt++)
        {
            var attempts = entry.Attempts + 1;
            var spent = !Usable(entry) || attempts >= SmsTwoFactorPolicy.MaxCodeAttempts;
            var replacement = spent ? null : SmsCodes.Format(entry with { Attempts = attempts });
            if (await SwapTokenAsync(user.Id, name, raw!, replacement, requireUnlocked: false))
            {
                break;
            }

            raw = await ReadTokenAsync(user.Id, name);
            entry = SmsCodes.Parse(raw);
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
    /// After a password reset: zeroes the failure count, closes the window and lifts any lockout, in one atomic UPDATE
    /// (so a concurrent failed check can neither make it fail nor be half-overwritten). A new concurrency stamp makes
    /// stale copies of the row fail their next save. The tracked user, if any, is reloaded.
    /// </summary>
    internal static async Task ClearThrottleAndLockoutAsync(FridgeForkDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var stamp = Guid.NewGuid().ToString();
        await db.Users
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(u => u.AccessFailedCount, 0)
                .SetProperty(u => u.FailedLoginWindowStartedAt, (DateTime?)null)
                .SetProperty(u => u.LockoutEnd, (DateTimeOffset?)null)
                .SetProperty(u => u.ConcurrencyStamp, stamp),
                cancellationToken);
        await ReloadTrackedUserAsync(db, userId);
    }

    /// <summary>
    /// Refreshes this scope's tracked copy of the user after an <c>ExecuteUpdate</c> changed the row behind the change
    /// tracker, so later <see cref="UserManager{TUser}"/> saves in the request carry the new concurrency stamp. Detaches
    /// it when the row is gone.
    /// </summary>
    internal static async Task ReloadTrackedUserAsync(FridgeForkDbContext db, Guid userId)
    {
        var entry = db.ChangeTracker.Entries<ApplicationUser>().FirstOrDefault(e => e.Entity.Id == userId);
        if (entry is not null)
        {
            await entry.ReloadAsync();
        }
    }

    private bool IsLockedOut(ApplicationUser user) =>
        user.LockoutEnabled && user.LockoutEnd is { } end && end > timeProvider.GetUtcNow();

    /// <summary>
    /// Counts one failed check toward the progressive throttle, atomically, so concurrent failures are never lost.
    /// The increment is a single conditional SQL <c>UPDATE</c> (<c>AccessFailedCount = AccessFailedCount + 1</c>, or a
    /// fresh window) inside a transaction; its row lock serialises concurrent failures, so the count read back right
    /// after is exactly this failure's number, and the lockout it earns is written before the lock is released.
    /// </summary>
    private async Task<CredentialCheck> FailAsync(ApplicationUser user)
    {
        var userId = user.Id;

        // Never cancelled: a client that hangs up after a wrong guess must not dodge the count.
        var outcome = db.Database.CurrentTransaction is not null
            ? await CountFailureAsync(userId, CancellationToken.None)
            : await db.Database.CreateExecutionStrategy().ExecuteAsync(
                async ct =>
                {
                    // A retried attempt starts clean: the failed attempt's transaction was rolled back.
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);
                    var counted = await CountFailureAsync(userId, ct);
                    await transaction.CommitAsync(ct);
                    return counted;
                },
                CancellationToken.None);

        await ReloadTrackedUserAsync(db, userId);
        return outcome;
    }

    private async Task<CredentialCheck> CountFailureAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var nowUtc = (DateTime?)now.UtcDateTime;
        var windowOpenedBefore = (now - settings.FailureWindow).UtcDateTime;
        var stamp = Guid.NewGuid().ToString();

        // A window opens at the first failure and lasts FailureWindow; after that the count starts again from one, even
        // while failures continue. Both SET expressions read the row as it was before this UPDATE. Attempts made while
        // the account is locked out don't count: the WHERE re-checks the lockout on the current row, not a stale copy.
        // The new concurrency stamp makes any stale copy (another request's) fail its next save rather than write an
        // old count back.
        var counted = await db.Users
            .Where(u => u.Id == userId && !(u.LockoutEnabled && u.LockoutEnd != null && u.LockoutEnd > now))
            .ExecuteUpdateAsync(set => set
                .SetProperty(
                    u => u.AccessFailedCount,
                    u => u.AccessFailedCount <= 0 || u.FailedLoginWindowStartedAt == null || u.FailedLoginWindowStartedAt <= windowOpenedBefore
                        ? 1
                        : u.AccessFailedCount + 1)
                .SetProperty(
                    u => u.FailedLoginWindowStartedAt,
                    u => u.AccessFailedCount <= 0 || u.FailedLoginWindowStartedAt == null || u.FailedLoginWindowStartedAt <= windowOpenedBefore
                        ? nowUtc
                        : u.FailedLoginWindowStartedAt)
                .SetProperty(u => u.ConcurrencyStamp, stamp),
                cancellationToken);

        if (counted == 0)
        {
            // Locked out meanwhile (e.g. by a concurrent failure), or the account is gone.
            var current = await db.Users
                .AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new { u.LockoutEnd })
                .FirstOrDefaultAsync(cancellationToken);
            return current is null
                ? new CredentialCheck(CredentialCheckStatus.Failed)
                : new CredentialCheck(CredentialCheckStatus.LockedOut, LockoutEnd: current.LockoutEnd);
        }

        // Our UPDATE holds the row's lock until commit, so this reads our own count, not a later one.
        var row = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.AccessFailedCount, u.LockoutEnabled })
            .SingleAsync(cancellationToken);
        var delay = LoginThrottlePolicy.DelayAfter(row.AccessFailedCount, settings);
        if (delay <= TimeSpan.Zero || !row.LockoutEnabled)
        {
            return new CredentialCheck(CredentialCheckStatus.Failed);
        }

        var lockoutEnd = (DateTimeOffset?)(now + delay);
        await db.Users
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.LockoutEnd, lockoutEnd), cancellationToken);
        return new CredentialCheck(CredentialCheckStatus.LockedOut, LockedOutNow: true, LockoutEnd: lockoutEnd);
    }

    /// <summary>How often a user save lost to a concurrent request is redone on reloaded values before giving up.</summary>
    private const int MaxConcurrencyRetries = 5;

    /// <summary>
    /// How often a token compare-and-swap is retried. Each lost swap means the row really changed (a code redeemed, an
    /// attempt used, new codes issued), and an SMS code survives at most <see cref="SmsTwoFactorPolicy.MaxCodeAttempts"/>
    /// changes, so a small bound is enough.
    /// </summary>
    private const int MaxTokenSwapAttempts = 10;

    /// <summary>
    /// Loads the user, applies <paramref name="change"/> (which saves through <see cref="UserManager{TUser}"/>) and, when a
    /// concurrent request saved the row first (a failed sign-in check changes the concurrency stamp), drops the lost
    /// changes, reloads and applies the change again. Null when the account does not exist; throws on other errors.
    /// </summary>
    private async Task<ApplicationUser?> SaveUserAsync(Guid userId, Func<ApplicationUser, Task<IdentityResult>> change)
    {
        for (var attempt = 1; ; attempt++)
        {
            var user = await users.FindByIdAsync(userId.ToString());
            if (user is null)
            {
                return null;
            }

            var result = await change(user);
            if (result.Succeeded)
            {
                return user;
            }

            if (!IsConcurrencyFailure(result) || attempt >= MaxConcurrencyRetries)
            {
                Throw(result);
            }

            await DiscardPendingChangesAsync();
        }
    }

    private IQueryable<IdentityUserToken<Guid>> TokenRow(Guid userId, string name) =>
        db.UserTokens.Where(t => t.UserId == userId && t.LoginProvider == RecoveryCodes.TokenProvider && t.Name == name);

    /// <summary>The token's current value, read from the database (never a tracked, possibly stale copy).</summary>
    private Task<string?> ReadTokenAsync(Guid userId, string name) =>
        TokenRow(userId, name).AsNoTracking().Select(t => t.Value).FirstOrDefaultAsync(CancellationToken.None);

    /// <summary>
    /// Compare-and-swap on one token row: replaces its value with <paramref name="replacement"/> (or deletes the row when
    /// it is null) only while it still holds exactly <paramref name="expected"/> and, with <paramref name="requireUnlocked"/>,
    /// only while the account is not locked out. One atomic statement; false when the row changed or the lock holds.
    /// </summary>
    private async Task<bool> SwapTokenAsync(Guid userId, string name, string expected, string? replacement, bool requireUnlocked)
    {
        var now = timeProvider.GetUtcNow();
        var row = TokenRow(userId, name)
            .Where(t => EF.Functions.Collate(t.Value, FridgeForkDbContext.BinaryCollation) == expected);
        if (requireUnlocked)
        {
            row = row.Where(t => db.Users.Any(u => u.Id == userId && !(u.LockoutEnabled && u.LockoutEnd != null && u.LockoutEnd > now)));
        }

        var changed = replacement is null
            ? await row.ExecuteDeleteAsync(CancellationToken.None)
            : await row.ExecuteUpdateAsync(set => set.SetProperty(t => t.Value, replacement), CancellationToken.None);
        if (changed == 0)
        {
            return false;
        }

        // A tracked copy of the token (loaded earlier in this request) is now stale: refresh it, or detach it if gone.
        var tracked = db.ChangeTracker.Entries<IdentityUserToken<Guid>>()
            .FirstOrDefault(e => e.Entity.UserId == userId && e.Entity.LoginProvider == RecoveryCodes.TokenProvider && e.Entity.Name == name);
        if (tracked is not null)
        {
            await tracked.ReloadAsync();
        }

        return true;
    }

    /// <summary>When the account is locked out right now (read from the database), the end of that lockout; else null.</summary>
    private async Task<DateTimeOffset?> ActiveLockoutEndAsync(Guid userId)
    {
        var now = timeProvider.GetUtcNow();
        var row = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.LockoutEnabled, u.LockoutEnd })
            .FirstOrDefaultAsync(CancellationToken.None);
        return row is { LockoutEnabled: true, LockoutEnd: { } end } && end > now ? end : null;
    }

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
        var acceptedConsents = await IdentityUserConsents.ReadAcceptedAsync(db, user.Id, CancellationToken.None);
        var acceptedLegalVersion = acceptedConsents
            .OrderByDescending(c => c.AcceptedAtUtc)
            .Select(c => c.Version)
            .FirstOrDefault();
        var organization = user.OrganizationId is { } organizationId
            ? await db.Organizations.AsNoTracking()
                .Where(o => o.Id == organizationId)
                .Select(o => new { o.Name, o.DeactivatedAt, o.Plan, o.BusinessKitchens, o.BusinessExpiresAt })
                .FirstOrDefaultAsync()
            : null;
        var now = timeProvider.GetUtcNow();

        // A paid prepaid year that has started by the clock counts at once, exactly as the billing job will grant it: the
        // year's tier replaces the stored plan (usually the old year's, expired at the same moment) until the year's end.
        IReadOnlyList<string> effectiveRoles;
        DateTime? planEnd;
        var startedPlans = await StartedPrepaidPlans.ReadAsync(db, [user], _ => Roles.LevelOf(roles), now.UtcDateTime, CancellationToken.None);
        if (startedPlans.TryGetValue(user.Id, out var startedPlan))
        {
            effectiveRoles = EffectiveRoles(
                roles.Where(role => !IsPaidRole(role)).Union(Roles.StoredRolesFor(startedPlan.Level), StringComparer.OrdinalIgnoreCase),
                startedPlan.Until,
                now.UtcDateTime);
            planEnd = startedPlan.Until;
        }
        else
        {
            effectiveRoles = EffectiveRoles(roles, user.ProExpiresAt, now.UtcDateTime);
            planEnd = user.ProExpiresAt;
        }

        DateTimeOffset? businessExpiresAt = organization?.BusinessExpiresAt is { } businessEnd
            ? new DateTimeOffset(DateTime.SpecifyKind(businessEnd, DateTimeKind.Utc))
            : null;

        // A failed charge the provider is retrying: the account's running personal subscription, or for a company admin the
        // organization's running Business subscription (GET /me's app-wide banner). Indexed by UserId / OrganizationId.
        var companyAdminOrganizationId = organization is not null && Roles.IsCompanyAdmin(roles) ? user.OrganizationId : null;
        var paymentFailedAt = await db.Subscriptions.AsNoTracking()
            .Where(s => s.PaymentFailedAt != null
                && (s.Status == SubscriptionStatus.PendingStart || s.Status == SubscriptionStatus.Trialing
                    || s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.CancelAtPeriodEnd)
                && ((s.OrganizationId == null && s.UserId == user.Id)
                    || (companyAdminOrganizationId != null && s.OrganizationId == companyAdminOrganizationId)))
            .MinAsync(s => s.PaymentFailedAt);
        return new UserAccount(
            user.Id,
            user.Email ?? user.UserName ?? string.Empty,
            user.DisplayName,
            effectiveRoles,
            user.TwoFactorEnabled,
            !string.IsNullOrEmpty(key),
            user.LockoutEnd,
            planEnd is { } expires ? new DateTimeOffset(DateTime.SpecifyKind(expires, DateTimeKind.Utc)) : null,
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
            user.TwoFactorEnabled ? user.TwoFactorMethod : null,
            acceptedConsents,
            organization is null ? null : user.OrganizationId,
            organization?.Name,
            organization is { DeactivatedAt: null },
            user.CreatedAt == default ? null : new DateTimeOffset(DateTime.SpecifyKind(user.CreatedAt, DateTimeKind.Utc)),
            user.PriceRegion,
            user.TrialUsedAt is { } trialUsed ? new DateTimeOffset(DateTime.SpecifyKind(trialUsed, DateTimeKind.Utc)) : null,
            organization?.Plan ?? OrganizationPlan.None,
            organization?.BusinessKitchens,
            businessExpiresAt,
            organization is not null
                && FridgeFork.Application.Users.BusinessAccess.IsActive(organization.Plan, organization.DeactivatedAt is null, businessExpiresAt, now),
            paymentFailedAt is { } failedAt ? new DateTimeOffset(DateTime.SpecifyKind(failedAt, DateTimeKind.Utc)) : null);
    }

    /// <summary>
    /// The roles that go into the access token: the stored roles, ordered, without the paid roles (<c>Premium</c> and
    /// <c>Pro</c>) once <paramref name="proExpiresAt"/> has passed, so an expired Pro or Premium account falls back to
    /// User. Only the paid roles are affected: Admin and SuperAdmin keep every paid feature through the ladder, whatever
    /// the expiry says.
    /// </summary>
    public static IReadOnlyList<string> EffectiveRoles(IEnumerable<string> storedRoles, DateTime? proExpiresAt, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(storedRoles);
        var expired = proExpiresAt is { } expires && DateTime.SpecifyKind(expires, DateTimeKind.Utc) <= nowUtc;
        return [.. storedRoles
            .Where(role => !(expired && IsPaidRole(role)))
            .Order(StringComparer.Ordinal)];
    }

    private static bool IsPaidRole(string role) =>
        string.Equals(role, Roles.Pro, StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, Roles.Premium, StringComparison.OrdinalIgnoreCase);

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

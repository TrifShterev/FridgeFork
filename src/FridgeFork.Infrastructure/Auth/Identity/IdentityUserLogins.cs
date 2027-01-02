using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Auth.Identity;

/// <summary>
/// <see cref="IUserLogins"/> over <see cref="UserManager{TUser}"/> and the request's <see cref="FridgeForkDbContext"/>. Each
/// change is one transaction (inside the context's execution strategy) that first takes an update lock on the account's
/// row, so everything it checks (password, other logins) still holds when it commits.
/// </summary>
public sealed class IdentityUserLogins(
    UserManager<ApplicationUser> users,
    FridgeForkDbContext db,
    AuthSettings settings,
    TimeProvider timeProvider) : IUserLogins
{
    public async Task<LinkLoginOutcome> LinkAsync(LoginToLink login, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(login);
        var scheme = login.Provider.SchemeName();
        var strategy = db.Database.CreateExecutionStrategy();
        try
        {
            return await strategy.ExecuteAsync(
                async ct =>
                {
                    db.ChangeTracker.Clear();
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);
                    if (await LockAndFindAsync(login.UserId, ct) is not { } account
                        || account.DeletedAt is not null
                        || account.LockoutEnd > timeProvider.GetUtcNow() + settings.MaxLockoutDuration)
                    {
                        return LinkLoginOutcome.AccountUnavailable;
                    }

                    if (!account.EmailConfirmed)
                    {
                        return LinkLoginOutcome.EmailNotConfirmed;
                    }

                    // Sign-out, reuse detection and "end my other sessions" revoke every token of the session.
                    var now = timeProvider.GetUtcNow().UtcDateTime;
                    if (!await db.RefreshTokens.AnyAsync(
                            t => t.UserId == login.UserId && t.FamilyId == login.SessionId && t.RevokedAt == null && t.ExpiresAt > now, ct))
                    {
                        return LinkLoginOutcome.SessionEnded;
                    }

                    if (await OwnerOfAsync(scheme, login.ProviderKey, ct) is { } owner)
                    {
                        return owner == login.UserId ? LinkLoginOutcome.AlreadyLinked : LinkLoginOutcome.LoginTaken;
                    }

                    if ((await users.GetLoginsAsync(account)).Any(l => l.LoginProvider == scheme))
                    {
                        return LinkLoginOutcome.ProviderAlreadyLinked;
                    }

                    Throw(await users.AddLoginAsync(account, new UserLoginInfo(scheme, login.ProviderKey, scheme)));
                    await transaction.CommitAsync(ct);
                    return LinkLoginOutcome.Linked;
                },
                cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Lost a race on the login's unique key: another account linked (or signed up with) it at the same moment.
            db.ChangeTracker.Clear();
            if (await OwnerOfAsync(scheme, login.ProviderKey, CancellationToken.None) is not { } owner)
            {
                throw;
            }

            return owner == login.UserId ? LinkLoginOutcome.AlreadyLinked : LinkLoginOutcome.LoginTaken;
        }
    }

    public async Task<UnlinkLoginOutcome> UnlinkAsync(
        Guid userId,
        ExternalProvider provider,
        IReadOnlyList<ExternalProvider> switchedOn,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(switchedOn);
        var scheme = provider.SchemeName();
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                if (await LockAndFindAsync(userId, ct) is not { } account)
                {
                    return UnlinkLoginOutcome.NotLinked;
                }

                var logins = await users.GetLoginsAsync(account);
                var removed = logins.Where(l => l.LoginProvider == scheme).ToList();
                if (removed.Count == 0)
                {
                    return UnlinkLoginOutcome.NotLinked;
                }

                if (string.IsNullOrEmpty(account.PasswordHash)
                    && !logins.Any(l => l.LoginProvider != scheme && ExternalProviders.TryParse(l.LoginProvider, out var other) && switchedOn.Contains(other)))
                {
                    return UnlinkLoginOutcome.LastMethod;
                }

                foreach (var login in removed)
                {
                    // Also gives the account a new security stamp.
                    Throw(await users.RemoveLoginAsync(account, login.LoginProvider, login.ProviderKey));
                }

                await transaction.CommitAsync(ct);
                return UnlinkLoginOutcome.Unlinked;
            },
            cancellationToken);
    }

    /// <summary>
    /// Locks the account's row (UPDLOCK, ROWLOCK, HOLDLOCK) until the transaction ends, then loads it, so the copy is the
    /// current one. Null when it does not exist. Parameterized SQL.
    /// </summary>
    private async Task<ApplicationUser?> LockAndFindAsync(Guid userId, CancellationToken cancellationToken)
    {
        var found = await db.Database
            .SqlQuery<int>($"SELECT 1 AS [Value] FROM [AspNetUsers] WITH (UPDLOCK, ROWLOCK, HOLDLOCK) WHERE [Id] = {userId}")
            .ToListAsync(cancellationToken);
        return found.Count == 0 ? null : await users.FindByIdAsync(userId.ToString());
    }

    private Task<Guid?> OwnerOfAsync(string scheme, string providerKey, CancellationToken cancellationToken) =>
        db.UserLogins.AsNoTracking()
            .Where(l => l.LoginProvider == scheme && l.ProviderKey == providerKey)
            .Select(l => (Guid?)l.UserId)
            .FirstOrDefaultAsync(cancellationToken);

    private static void Throw(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException("Identity update failed: " + string.Join(", ", result.Errors.Select(e => e.Code)));
        }
    }
}

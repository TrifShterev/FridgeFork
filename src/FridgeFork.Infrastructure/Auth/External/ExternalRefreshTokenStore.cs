using System.Security.Cryptography;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Infrastructure.Auth.External;

/// <summary>
/// <see cref="IExternalRefreshTokens"/> in Identity's <c>AspNetUserTokens</c> (<c>LoginProvider</c> = the scheme name,
/// <c>Name</c> = <c>refresh_token</c>), encrypted with Data Protection under its own purpose. The rows go with the account
/// (cascade). Each operation uses its own short-lived context, like the session store, so it never saves (or is disturbed by)
/// other changes of the request.
/// </summary>
public sealed partial class ExternalRefreshTokenStore(
    DbContextOptions<FridgeForkDbContext> options,
    IDataProtectionProvider dataProtection,
    ILogger<ExternalRefreshTokenStore> logger) : IExternalRefreshTokens
{
    public const string TokenName = "refresh_token";

    private const string Purpose = "FridgeFork.Auth.ExternalRefreshToken.v1";

    public async Task StoreAsync(ExternalRefreshToken token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        var value = Protector().Protect(token.Token);
        await using var db = new FridgeForkDbContext(options);
        if (await ReplaceAsync(db, token, value, cancellationToken))
        {
            return;
        }

        db.UserTokens.Add(new IdentityUserToken<Guid>
        {
            UserId = token.UserId,
            LoginProvider = token.Provider.SchemeName(),
            Name = TokenName,
            Value = value,
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // A parallel sign-in inserted the row first: the newer token replaces it. Anything else is a real error.
            db.ChangeTracker.Clear();
            if (!await ReplaceAsync(db, token, value, cancellationToken))
            {
                throw;
            }
        }
    }

    public async Task<IReadOnlyList<ExternalRefreshToken>> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        var rows = await db.UserTokens.AsNoTracking()
            .Where(t => t.UserId == userId && t.Name == TokenName)
            .ToListAsync(cancellationToken);
        var tokens = new List<ExternalRefreshToken>(rows.Count);
        foreach (var row in rows)
        {
            if (ExternalProviders.TryParse(row.LoginProvider, out var provider) && Unprotect(row.Value) is { } token)
            {
                tokens.Add(new ExternalRefreshToken(userId, provider, token));
            }
        }

        return tokens;
    }

    public async Task RemoveAsync(ExternalRefreshToken token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        await using var db = new FridgeForkDbContext(options);
        var stored = await Row(db, token).AsNoTracking().Select(t => t.Value).FirstOrDefaultAsync(cancellationToken);
        if (stored is null || Unprotect(stored) != token.Token)
        {
            return;
        }

        // Only while the row still holds what was compared: a token stored meanwhile stays.
        await Row(db, token)
            .Where(t => EF.Functions.Collate(t.Value, FridgeForkDbContext.BinaryCollation) == stored)
            .ExecuteDeleteAsync(cancellationToken);
    }

    private static async Task<bool> ReplaceAsync(FridgeForkDbContext db, ExternalRefreshToken token, string value, CancellationToken cancellationToken) =>
        await Row(db, token).ExecuteUpdateAsync(set => set.SetProperty(t => t.Value, value), cancellationToken) > 0;

    private static IQueryable<IdentityUserToken<Guid>> Row(FridgeForkDbContext db, ExternalRefreshToken token)
    {
        var scheme = token.Provider.SchemeName();
        return db.UserTokens.Where(t => t.UserId == token.UserId && t.LoginProvider == scheme && t.Name == TokenName);
    }

    private string? Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        try
        {
            return Protector().Unprotect(value);
        }
        catch (CryptographicException)
        {
            LogUnreadable(logger);
            return null;
        }
    }

    private IDataProtector Protector() => dataProtection.CreateProtector(Purpose);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A stored external refresh token could not be decrypted; it cannot be revoked at the provider")]
    private static partial void LogUnreadable(ILogger logger);
}

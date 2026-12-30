using FridgeFork.Application.Abstractions.Auth;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Users.Logins;

/// <summary>
/// The steps every use case shares for a provider's refresh token (Apple): keep the newest one, and revoke it at the
/// provider when the account is deleted, erased or disconnected. Neither step ever fails the use case: problems are logged
/// (never with a token, a key or an e-mail).
/// </summary>
public sealed partial class ExternalGrants(
    IExternalRefreshTokens tokens,
    IExternalTokenRevocation revocation,
    ILogger<ExternalGrants> logger)
{
    /// <summary>Stores the refresh token of a completed round-trip, when there is one, in place of the account's previous one.</summary>
    public async Task KeepAsync(Guid userId, ExternalIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (string.IsNullOrEmpty(identity.RefreshToken))
        {
            return;
        }

        try
        {
            await tokens.StoreAsync(new ExternalRefreshToken(userId, identity.Provider, identity.RefreshToken), CancellationToken.None);
        }
        catch (Exception ex)
        {
            // The sign-in itself is fine; the next one brings a new token.
            LogStoreFailed(logger, identity.Provider, ex.GetType().Name);
        }
    }

    /// <summary>
    /// The account's stored tokens, of one provider or all. Read them <b>before</b> a change that deletes them (erasing the
    /// account), then call <see cref="RevokeAsync"/> after the commit.
    /// </summary>
    public async Task<IReadOnlyList<ExternalRefreshToken>> ReadAsync(Guid userId, ExternalProvider? provider, CancellationToken cancellationToken) =>
        [.. (await tokens.ListAsync(userId, cancellationToken)).Where(t => provider is null || t.Provider == provider)];

    /// <summary>
    /// Revokes the tokens at their provider, after the commit. A revoked token is deleted; one that could not be revoked
    /// stays stored, so a later erase tries again.
    /// </summary>
    public async Task RevokeAsync(IReadOnlyList<ExternalRefreshToken> stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        foreach (var token in stored)
        {
            try
            {
                if (await revocation.RevokeAsync(token.Provider, token.Token, CancellationToken.None))
                {
                    await tokens.RemoveAsync(token, CancellationToken.None);
                }
            }
            catch (Exception ex)
            {
                // The change is committed: a timeout or an unreachable provider must not undo or fail it.
                LogRevokeFailed(logger, token.Provider, ex.GetType().Name);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The {Provider} refresh token could not be stored ({ExceptionType})")]
    private static partial void LogStoreFailed(ILogger logger, ExternalProvider provider, string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The {Provider} sign-in could not be revoked at the provider ({ExceptionType}); the token stays stored if the account still exists")]
    private static partial void LogRevokeFailed(ILogger logger, ExternalProvider provider, string exceptionType);
}

namespace FridgeFork.Application.Abstractions.Auth;

/// <summary>
/// Rotating refresh tokens (<c>RefreshToken</c> rows). Only a SHA-256 hash of each token is stored; the raw value
/// exists only in the response cookie. Implemented by application-api in <c>Infrastructure/Auth</c> over
/// domain-data's <c>FridgeForkDbContext</c>, registered <b>scoped</b> by <c>AddAuth()</c>.
/// </summary>
public interface IRefreshTokenStore
{
    /// <summary>Creates the first token of a new family (a new sign-in session).</summary>
    Task<IssuedRefreshToken> StartFamilyAsync(Guid userId, DateTime expiresAtUtc, CancellationToken cancellationToken);

    /// <summary>Finds a token by its raw value (hashed for the lookup), or null.</summary>
    Task<RefreshTokenRecord?> FindAsync(string token, CancellationToken cancellationToken);

    /// <summary>
    /// Atomically replaces <paramref name="current"/> with a new token of the same family: the old row gets
    /// <c>ReplacedById</c> and <c>LastUsedAt</c>. Every other live token of the family (a sibling from
    /// <see cref="IssueSiblingAsync"/>) is replaced by the new token too, with <c>LastUsedAt</c> left null: the first
    /// sibling used wins. Returns null when another request replaced or revoked <paramref name="current"/> first: read it
    /// again and decide as for a replaced token.
    /// </summary>
    Task<IssuedRefreshToken?> RotateAsync(RefreshTokenRecord current, DateTime expiresAtUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Grace for a browser that lost the new cookie: issues another token (a sibling of the successor) in the family of
    /// <paramref name="replaced"/>, only when, checked under the store's lock, <paramref name="replaced"/> was itself
    /// rotated (<c>LastUsedAt</c> set) at most <paramref name="grace"/> ago, is neither revoked nor expired, and its
    /// successor is still live. Otherwise null. Changes no existing row, so the window is never extended and the successor
    /// keeps working. The caller checks the account. By default a store gives no grace.
    /// </summary>
    Task<IssuedRefreshToken?> IssueSiblingAsync(RefreshTokenRecord replaced, TimeSpan grace, DateTime expiresAtUtc, CancellationToken cancellationToken) =>
        Task.FromResult<IssuedRefreshToken?>(null);

    /// <summary>Revokes every still-active token of the family (sign-out, reuse detection, idle expiry).</summary>
    Task RevokeFamilyAsync(Guid familyId, CancellationToken cancellationToken);

    /// <summary>
    /// Revokes every still-active token of the user (password or role change). Returns the families (sessions) that
    /// had an active token, so the caller can also end them in <see cref="ISessionActivity"/> and their access tokens
    /// stop working at once.
    /// </summary>
    Task<IReadOnlyList<Guid>> RevokeAllForUserAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Like <see cref="RevokeAllForUserAsync(Guid, CancellationToken)"/>, but keeps the session <paramref name="keepFamilyId"/>
    /// (the caller's own, when it changes a security setting): only the user's <b>other</b> sessions end.
    /// </summary>
    Task<IReadOnlyList<Guid>> RevokeOtherSessionsAsync(Guid userId, Guid? keepFamilyId, CancellationToken cancellationToken);

    /// <summary>When the session (token family) started: the creation time (UTC) of its first token, or null when unknown.</summary>
    Task<DateTime?> GetSessionStartAsync(Guid familyId, CancellationToken cancellationToken);
}

/// <summary>A token that was just issued.</summary>
/// <param name="Token">The raw value (goes into the cookie, never stored).</param>
/// <param name="FamilyId">The session (token family); also the access token's <c>sid</c>.</param>
/// <param name="ExpiresAt">Expiry (UTC).</param>
public sealed record IssuedRefreshToken(string Token, Guid FamilyId, DateTime ExpiresAt);

/// <summary>A stored token.</summary>
public sealed record RefreshTokenRecord(
    Guid Id,
    Guid UserId,
    Guid FamilyId,
    DateTime CreatedAt,
    DateTime ExpiresAt,
    DateTime? LastUsedAt,
    DateTime? RevokedAt,
    Guid? ReplacedById)
{
    /// <summary>True when the token was already replaced: presenting it again is reuse, outside the short grace window.</summary>
    public bool IsReplaced => ReplacedById is not null;

    public bool IsRevoked => RevokedAt is not null;
}

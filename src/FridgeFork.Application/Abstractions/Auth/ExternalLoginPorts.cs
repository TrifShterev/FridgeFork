namespace FridgeFork.Application.Abstractions.Auth;

/// <summary>
/// An external sign-in provider, in the order every list and button row uses. On the wire: <c>google</c>, <c>facebook</c>,
/// <c>apple</c>.
/// </summary>
public enum ExternalProvider
{
    Google = 0,
    Facebook = 1,
    Apple = 2,
}

/// <summary>
/// Which external providers are switched on (their keys are configured under
/// <c>Auth:External:{Google,Facebook,Apple}</c>). Implemented in <c>Infrastructure/Auth/External</c>, singleton.
/// </summary>
public interface IExternalLoginProviders
{
    IReadOnlyList<ExternalProvider> Enabled { get; }
}

/// <summary>
/// What an external provider told us about the person after a successful remote sign-in. Built from the external
/// cookie's claims by the API; the application never sees provider tokens, except Apple's refresh token, which it only
/// passes on to <see cref="IExternalRefreshTokens"/>.
/// </summary>
/// <param name="Provider">The provider.</param>
/// <param name="ProviderKey">The provider's stable user id (max 128).</param>
/// <param name="Email">
/// The verified e-mail, or null when the provider returned none. Google and Apple say whether an e-mail is verified, and
/// one that is not (or not said to be) never gets here; Facebook only returns confirmed e-mails and sends no flag.
/// </param>
/// <param name="DisplayName">The name the provider returned, or null.</param>
/// <param name="RefreshToken">Apple's refresh token (needed to revoke the sign-in when the account is deleted), or null.</param>
public sealed record ExternalIdentity(ExternalProvider Provider, string ProviderKey, string? Email, string? DisplayName, string? RefreshToken = null)
{
    /// <summary>Longer refresh tokens are dropped, so a sign-up ticket always fits in a URL (Apple's are under 100 characters).</summary>
    public const int MaxRefreshTokenLength = 1024;

    /// <summary>Keeps the e-mail, the provider key and the refresh token out of logs.</summary>
    public override string ToString() => $"ExternalIdentity {{ Provider = {Provider} }}";
}

/// <summary>
/// The sign-up ticket of a new external user: a Data Protection token, valid 15 minutes, carrying the provider, the
/// provider key, the e-mail, the name and Apple's refresh token, so the sign-up wizard can finish without the provider
/// round-trip. Implemented in <c>Infrastructure/Auth/External</c>, singleton.
/// </summary>
public interface IExternalSignUpTickets
{
    /// <summary>A URL-safe ticket for <paramref name="identity"/> (which must have an e-mail).</summary>
    string Issue(ExternalIdentity identity);

    /// <summary>The identity in <paramref name="ticket"/>, or null when it is invalid, tampered with or expired.</summary>
    ExternalIdentity? Read(string ticket);
}

/// <summary>
/// The proof that <b>this browser</b> asked to connect a provider: who asked, in which session, and for which provider.
/// Goes into a short-lived HttpOnly cookie, never into a URL or a response body.
/// </summary>
/// <param name="UserId">The account that asked.</param>
/// <param name="SessionId">The session it asked from (checked again at the end).</param>
/// <param name="Provider">The provider to connect.</param>
public sealed record ExternalLinkTicket(Guid UserId, Guid SessionId, ExternalProvider Provider);

/// <summary>
/// Protects <see cref="ExternalLinkTicket"/>s (Data Protection, its own purpose, valid <see cref="Lifetime"/>). Implemented
/// in <c>Infrastructure/Auth/External</c>, singleton.
/// </summary>
public interface IExternalLinkTickets
{
    /// <summary>How long a ticket (and its cookie) works.</summary>
    TimeSpan Lifetime { get; }

    string Issue(ExternalLinkTicket ticket);

    /// <summary>The ticket, or null when <paramref name="value"/> is missing, invalid, tampered with or expired.</summary>
    ExternalLinkTicket? Read(string? value);
}

/// <summary>
/// The refresh tokens providers gave us (today only Apple's), kept to revoke the sign-in later. Encrypted with Data
/// Protection under their own purpose, one per account and provider, in <c>AspNetUserTokens</c> (<c>Apple</c> /
/// <c>refresh_token</c>). They never appear in a log, a response, the data export or the audit log. Implemented in
/// <c>Infrastructure/Auth/External</c>, scoped.
/// </summary>
public interface IExternalRefreshTokens
{
    /// <summary>Stores the token, replacing the account's previous one for the provider.</summary>
    Task StoreAsync(ExternalRefreshToken token, CancellationToken cancellationToken);

    /// <summary>The account's stored tokens; one that can no longer be decrypted is left out (and logged).</summary>
    Task<IReadOnlyList<ExternalRefreshToken>> ListAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Deletes the stored token, only while it is still this one (a newer token stays).</summary>
    Task RemoveAsync(ExternalRefreshToken token, CancellationToken cancellationToken);
}

/// <summary>A provider's refresh token of one account. Never logged.</summary>
/// <param name="UserId">The account.</param>
/// <param name="Provider">The provider.</param>
/// <param name="Token">The raw token.</param>
public sealed record ExternalRefreshToken(Guid UserId, ExternalProvider Provider, string Token)
{
    public override string ToString() => $"ExternalRefreshToken {{ Provider = {Provider} }}";
}

/// <summary>
/// Ends a person's sign-in at the provider (Apple's <c>/auth/revoke</c>, which Apple requires when an account is deleted).
/// Implemented in <c>Infrastructure/Auth/External</c>: an HTTP client with a short timeout, or a fake without a network.
/// </summary>
public interface IExternalTokenRevocation
{
    /// <summary>
    /// Revokes <paramref name="refreshToken"/>. False when the provider refused or could not be reached (logged by the
    /// implementation, without the token). Safe to repeat.
    /// </summary>
    Task<bool> RevokeAsync(ExternalProvider provider, string refreshToken, CancellationToken cancellationToken);
}

namespace FridgeFork.Application.Abstractions.Auth;

/// <summary>An external sign-in provider. On the wire: <c>google</c>, <c>facebook</c>.</summary>
public enum ExternalProvider
{
    Google = 0,
    Facebook = 1,
}

/// <summary>
/// Which external providers are switched on (their ClientId and ClientSecret are configured under
/// <c>Auth:External:{Google,Facebook}</c>). Implemented in <c>Infrastructure/Auth/External</c>, singleton.
/// </summary>
public interface IExternalLoginProviders
{
    IReadOnlyList<ExternalProvider> Enabled { get; }
}

/// <summary>
/// What an external provider told us about the person after a successful remote sign-in. Built from the external
/// cookie's claims by the API; the application never sees provider tokens.
/// </summary>
/// <param name="Provider">The provider.</param>
/// <param name="ProviderKey">The provider's stable user id (max 128).</param>
/// <param name="Email">The e-mail the provider returned (Google and Facebook only return verified e-mails), or null.</param>
/// <param name="DisplayName">The name the provider returned, or null.</param>
public sealed record ExternalIdentity(ExternalProvider Provider, string ProviderKey, string? Email, string? DisplayName)
{
    /// <summary>Keeps the e-mail and the provider key out of logs.</summary>
    public override string ToString() => $"ExternalIdentity {{ Provider = {Provider} }}";
}

/// <summary>
/// The sign-up ticket of a new external user: a Data Protection token, valid 15 minutes, carrying the provider, the
/// provider key, the e-mail and the name, so the sign-up wizard can finish without the provider round-trip. Implemented
/// in <c>Infrastructure/Auth/External</c>, singleton.
/// </summary>
public interface IExternalSignUpTickets
{
    /// <summary>A URL-safe ticket for <paramref name="identity"/> (which must have an e-mail).</summary>
    string Issue(ExternalIdentity identity);

    /// <summary>The identity in <paramref name="ticket"/>, or null when it is invalid, tampered with or expired.</summary>
    ExternalIdentity? Read(string ticket);
}

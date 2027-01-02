namespace FridgeFork.Application.Abstractions.Auth;

/// <summary>
/// E-mail confirmation tokens over ASP.NET Core Identity (a Data Protection token provider of its own, 3-day lifetime;
/// see <c>AddAuth()</c>). A token is bound to the account's e-mail address and password, not to its security stamp: a plan
/// change does not kill a link that waits in the mailbox. Implemented by application-api in
/// <c>Infrastructure/Auth/Identity</c>, registered <b>scoped</b>. Never logs tokens; a refused one is logged with the reason.
/// </summary>
public interface IEmailConfirmations
{
    /// <summary>A confirmation token for the account, already URL-safe (base64url), or null when the account does not exist.</summary>
    Task<string?> CreateTokenAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Checks <paramref name="token"/> and marks the e-mail confirmed. Never throws for a bad token.</summary>
    Task<EmailConfirmationStatus> ConfirmAsync(Guid userId, string token, CancellationToken cancellationToken);
}

/// <summary>The outcome of <see cref="IEmailConfirmations.ConfirmAsync"/>.</summary>
public enum EmailConfirmationStatus
{
    Confirmed = 0,

    /// <summary>The e-mail was already confirmed (the link was opened twice): nothing changed.</summary>
    AlreadyConfirmed = 1,

    /// <summary>Unknown account, malformed or expired token.</summary>
    InvalidToken = 2,
}

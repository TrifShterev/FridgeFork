namespace FridgeFork.Application.Abstractions.Auth;

/// <summary>
/// Connects and disconnects external logins of an existing account (<c>AspNetUserLogins</c>). Both writes run in one
/// transaction under a lock on the account's row, so parallel requests for one account run one after another: two
/// disconnects can never remove the last sign-in method, and an account never gets two logins of one provider.
/// Implemented by application-api in <c>Infrastructure/Auth/Identity</c>, registered <b>scoped</b> by <c>AddAuth()</c>.
/// </summary>
public interface IUserLogins
{
    /// <summary>
    /// Links the login to the account, when the account is not disabled or deleted, its e-mail is confirmed, the session that asked is still active,
    /// the account has no other login of the provider and nobody else has this login.
    /// </summary>
    Task<LinkLoginOutcome> LinkAsync(LoginToLink login, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the account's login of <paramref name="provider"/>, unless that would leave neither a password nor a login of
    /// a provider in <paramref name="switchedOn"/>. The security stamp changes, so outstanding password-reset, e-mail
    /// confirmation and SMS codes stop working; sessions are not touched here.
    /// </summary>
    Task<UnlinkLoginOutcome> UnlinkAsync(
        Guid userId,
        ExternalProvider provider,
        IReadOnlyList<ExternalProvider> switchedOn,
        CancellationToken cancellationToken);
}

/// <summary>An external login to link to an existing account.</summary>
/// <param name="UserId">The account.</param>
/// <param name="SessionId">The session the account asked from.</param>
/// <param name="Provider">The provider.</param>
/// <param name="ProviderKey">The provider's user id.</param>
public sealed record LoginToLink(Guid UserId, Guid SessionId, ExternalProvider Provider, string ProviderKey)
{
    public override string ToString() => $"LoginToLink {{ Provider = {Provider} }}";
}

/// <summary>How <see cref="IUserLogins.LinkAsync"/> ended.</summary>
public enum LinkLoginOutcome
{
    Linked = 0,

    /// <summary>This very login was linked to this account already; nothing was written.</summary>
    AlreadyLinked = 1,

    /// <summary>Another account has this login.</summary>
    LoginTaken = 2,

    /// <summary>The account has a different login of the same provider.</summary>
    ProviderAlreadyLinked = 3,

    /// <summary>No such account, or it is deleted or disabled.</summary>
    AccountUnavailable = 4,

    /// <summary>The session that asked has ended.</summary>
    SessionEnded = 5,

    /// <summary>The account's e-mail is not confirmed, so nobody has proved that the account is theirs.</summary>
    EmailNotConfirmed = 6,
}

/// <summary>How <see cref="IUserLogins.UnlinkAsync"/> ended.</summary>
public enum UnlinkLoginOutcome
{
    Unlinked = 0,

    /// <summary>The account has no login of the provider (or does not exist).</summary>
    NotLinked = 1,

    /// <summary>It is the only way left to sign in; nothing was written.</summary>
    LastMethod = 2,
}

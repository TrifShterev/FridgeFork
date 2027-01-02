using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.Users.Registration;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users.Logins;

/// <summary>Where connecting a provider ended.</summary>
public enum LoginLinkStatus
{
    /// <summary>The provider is connected (also when this very login was connected already).</summary>
    Linked = 0,

    /// <summary>Another FridgeFork account has this login.</summary>
    LoginTaken = 1,

    /// <summary>Another account of the same provider is already connected.</summary>
    ProviderLinked = 2,

    /// <summary>The account is (or has just become) an Admin account, disabled or deleted, or its e-mail is not confirmed.</summary>
    Refused = 3,

    /// <summary>Cancelled or failed at the provider, not started in this browser, or the session ended meanwhile.</summary>
    Failed = 4,
}

/// <summary>
/// Use case: the end of a connect round-trip (<c>GET /api/v1/auth/external/complete</c> in link mode). The account and the
/// session come from the round-trip's encrypted properties (put there from the browser's link cookie), the identity from the
/// external cookie. Everything is checked again: the account exists, is not deleted, disabled or Admin+, its e-mail is
/// confirmed, and the session that asked is still active. It never signs anyone in and never starts a sign-up. A provider's e-mail plays no part. Audited:
/// <c>auth.external-linked</c>, or <c>auth.external-refused</c> with the reason (never whose login it is).
/// </summary>
public sealed class CompleteLoginLinkHandler(
    IUserAccounts accounts,
    IUserLogins logins,
    ExternalGrants grants,
    IAuditLogWriter audit,
    ICurrentUser caller)
{
    public async Task<LoginLinkStatus> HandleAsync(ExternalLinkTicket? link, ExternalIdentity? identity, CancellationToken cancellationToken)
    {
        if (link is null || identity is null || identity.Provider != link.Provider || string.IsNullOrWhiteSpace(identity.ProviderKey))
        {
            return LoginLinkStatus.Failed;
        }

        var user = await accounts.FindByIdAsync(link.UserId, cancellationToken);
        if (user is null)
        {
            return LoginLinkStatus.Refused;
        }

        if (!LoginRules.MayLink(user))
        {
            return await RefuseAsync(link, "link-admin", LoginLinkStatus.Refused, cancellationToken);
        }

        var outcome = await logins.LinkAsync(new LoginToLink(user.Id, link.SessionId, link.Provider, identity.ProviderKey), cancellationToken);
        switch (outcome)
        {
            case LinkLoginOutcome.Linked:
                await AuthAudit.WriteAsync(audit, caller, AuditActions.ExternalLoginLinked, user.Id, null, CancellationToken.None, method: link.Provider.RouteName());
                await grants.KeepAsync(user.Id, identity);
                return LoginLinkStatus.Linked;
            case LinkLoginOutcome.AlreadyLinked:
                await grants.KeepAsync(user.Id, identity);
                return LoginLinkStatus.Linked;
            case LinkLoginOutcome.LoginTaken:
                return await RefuseAsync(link, "link-login-taken", LoginLinkStatus.LoginTaken, cancellationToken);
            case LinkLoginOutcome.ProviderAlreadyLinked:
                return await RefuseAsync(link, "link-provider-linked", LoginLinkStatus.ProviderLinked, cancellationToken);
            case LinkLoginOutcome.EmailNotConfirmed:
                return await RefuseAsync(link, "link-email-unconfirmed", LoginLinkStatus.Refused, cancellationToken);
            case LinkLoginOutcome.SessionEnded:
                return await RefuseAsync(link, "link-session-ended", LoginLinkStatus.Failed, cancellationToken);
            default:
                return await RefuseAsync(link, "link-disabled", LoginLinkStatus.Refused, cancellationToken);
        }
    }

    private async Task<LoginLinkStatus> RefuseAsync(ExternalLinkTicket link, string reason, LoginLinkStatus status, CancellationToken cancellationToken)
    {
        await AuthAudit.WriteAsync(audit, caller, AuditActions.ExternalLoginRefused, link.UserId, reason, cancellationToken, method: link.Provider.RouteName());
        return status;
    }
}

/// <summary>
/// The web app URL a connect round-trip ends on: <c>{App:PublicWebBaseUrl}/{lang}/account?tab=security</c> with
/// <c>linked={provider}</c>, or <c>linkError=external-login-taken | external-provider-linked | external-refused | external-failed</c>.
/// </summary>
public static class LoginLinkRedirects
{
    public static Uri For(LoginLinkStatus status, ExternalProvider? provider, string baseUrl, Language language)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        var result = status switch
        {
            LoginLinkStatus.Linked when provider is { } linked => "linked=" + linked.RouteName(),
            LoginLinkStatus.LoginTaken => "linkError=" + AccountProblemCodes.ExternalLoginTaken,
            LoginLinkStatus.ProviderLinked => "linkError=" + AccountProblemCodes.ExternalProviderLinked,
            LoginLinkStatus.Refused => "linkError=external-refused",
            _ => "linkError=external-failed",
        };
        return new Uri($"{baseUrl.TrimEnd('/')}/{language.ToCode()}/account?tab=security&{result}", UriKind.Absolute);
    }
}

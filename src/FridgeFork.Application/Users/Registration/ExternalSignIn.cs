using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.Users.Logins;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users.Registration;

/// <summary>Where an external sign-in ended.</summary>
public enum ExternalSignInStatus
{
    /// <summary>The login is linked and the account has no 2FA: signed in (refresh cookie set).</summary>
    SignedIn = 0,

    /// <summary>The login is linked and the account has 2FA: continue with the TOTP step.</summary>
    TwoFactorRequired = 1,

    /// <summary>Nobody has this login or e-mail yet: finish the sign-up wizard with a ticket.</summary>
    NewUser = 2,

    /// <summary>The provider's e-mail belongs to a local account: never auto-linked (account takeover); sign in with the password.</summary>
    EmailExists = 3,

    /// <summary>Admin and SuperAdmin accounts, and disabled accounts, never sign in with a provider.</summary>
    Refused = 4,

    /// <summary>The account is throttled after failed sign-ins.</summary>
    LockedOut = 5,

    /// <summary>The provider returned no e-mail (e.g. a Facebook account without one), or one it does not call verified.</summary>
    EmailMissing = 6,

    /// <summary>The remote sign-in failed or was cancelled.</summary>
    Failed = 7,
}

/// <summary>The outcome of an external sign-in.</summary>
/// <param name="Status">Where it ended.</param>
/// <param name="Session">Set when <see cref="ExternalSignInStatus.SignedIn"/> (never sent to the browser: the web app calls <c>/auth/refresh</c>).</param>
/// <param name="Cookie">The refresh cookie to set, when signed in.</param>
/// <param name="ChallengeToken">The 2FA challenge, when <see cref="ExternalSignInStatus.TwoFactorRequired"/>.</param>
/// <param name="Ticket">The sign-up ticket, when <see cref="ExternalSignInStatus.NewUser"/>.</param>
public sealed record ExternalSignInOutcome(
    ExternalSignInStatus Status,
    SessionResponse? Session = null,
    RefreshCookie? Cookie = null,
    string? ChallengeToken = null,
    string? Ticket = null)
{
    public override string ToString() => $"ExternalSignInOutcome {{ Status = {Status} }}";
}

/// <summary>
/// Use case: the end of a sign-in with Google, Facebook or Apple (<c>GET /api/v1/auth/external/complete</c>). The API reads the
/// <see cref="ExternalIdentity"/> from the short-lived external cookie and passes it here; the result becomes a redirect
/// to the web app (<see cref="ExternalSignInRedirects"/>), with no token in any URL except a 2FA challenge or a sign-up
/// ticket (each short-lived and good for nothing else).
/// <list type="bullet">
/// <item>Login already linked: Admin+ → refused; disabled → refused; throttled → locked out; 2FA on → TOTP challenge;
/// otherwise signed in (audited <c>auth.login</c> with the provider).</item>
/// <item>Not linked, the e-mail belongs to an account → <see cref="ExternalSignInStatus.EmailExists"/> (no auto-link).</item>
/// <item>Not linked, no e-mail → <see cref="ExternalSignInStatus.EmailMissing"/>.</item>
/// <item>Otherwise → a 15-minute sign-up ticket.</item>
/// </list>
/// Refusals are audited (<c>auth.external-refused</c>, with the reason). Apple's refresh token is stored for a linked login and
/// travels inside the ticket for a new user.
/// </summary>
public sealed class ExternalSignInHandler(
    IUserAccounts accounts,
    IChallengeTokens challenges,
    AuthSessionIssuer sessions,
    IExternalSignUpTickets tickets,
    ExternalGrants grants,
    IAuditLogWriter audit,
    ICurrentUser caller,
    AuthSettings settings,
    TimeProvider timeProvider)
{
    public async Task<ExternalSignInOutcome> HandleAsync(ExternalIdentity? identity, CancellationToken cancellationToken)
    {
        if (identity is null || string.IsNullOrWhiteSpace(identity.ProviderKey))
        {
            return new ExternalSignInOutcome(ExternalSignInStatus.Failed);
        }

        var provider = identity.Provider.RouteName();
        var linked = await accounts.FindByExternalLoginAsync(identity.Provider.SchemeName(), identity.ProviderKey, cancellationToken);
        if (linked is not null)
        {
            // Every Apple sign-in brings a new refresh token; the newest one is kept, also when the sign-in is then refused
            // (a deleted account must stay revocable when it is erased).
            await grants.KeepAsync(linked.Id, identity);
            return await SignInLinkedAsync(linked, provider, cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(identity.Email))
        {
            return new ExternalSignInOutcome(ExternalSignInStatus.EmailMissing);
        }

        var existing = await accounts.FindByEmailAsync(identity.Email.Trim(), cancellationToken);
        if (existing is not null)
        {
            await AuthAudit.WriteAsync(audit, caller, AuditActions.ExternalLoginRefused, existing.Id, "email-exists", cancellationToken, method: provider);
            return new ExternalSignInOutcome(ExternalSignInStatus.EmailExists);
        }

        return new ExternalSignInOutcome(ExternalSignInStatus.NewUser, Ticket: tickets.Issue(identity with { Email = identity.Email.Trim() }));
    }

    private async Task<ExternalSignInOutcome> SignInLinkedAsync(UserAccount user, string provider, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (user.Level >= RoleLevel.Admin || user.LockoutEnd > now + settings.MaxLockoutDuration)
        {
            var reason = user.Level >= RoleLevel.Admin ? "admin" : "disabled";
            await AuthAudit.WriteAsync(audit, caller, AuditActions.ExternalLoginRefused, user.Id, reason, cancellationToken, method: provider);
            return new ExternalSignInOutcome(ExternalSignInStatus.Refused);
        }

        if (user.LockoutEnd > now)
        {
            await AuthAudit.WriteAsync(audit, caller, AuditActions.LoginFailed, user.Id, "locked-out", cancellationToken, method: provider);
            return new ExternalSignInOutcome(ExternalSignInStatus.LockedOut);
        }

        if (user.TwoFactorEnabled)
        {
            var challenge = challenges.Issue(user.Id, ChallengePurpose.TwoFactor);
            return new ExternalSignInOutcome(ExternalSignInStatus.TwoFactorRequired, ChallengeToken: challenge.Token);
        }

        await accounts.ResetFailedAttemptsAsync(user.Id, cancellationToken);
        var session = await sessions.StartAsync(user, cancellationToken);
        await AuthAudit.WriteAsync(audit, caller, AuditActions.Login, user.Id, null, cancellationToken, user.Roles, method: provider);
        return new ExternalSignInOutcome(ExternalSignInStatus.SignedIn, session.Value, session.Cookie);
    }
}

/// <summary>
/// The web app URLs an external sign-in ends on (<c>{App:PublicWebBaseUrl}/{lang}/...</c>):
/// <list type="bullet">
/// <item>signed in → <c>/auth/external/done?next=..</c> (the page calls <c>POST /auth/refresh</c>);</item>
/// <item>2FA → <c>/login?challenge=..&amp;next=..</c>;</item>
/// <item>new user → <c>/signup?ext=..</c>;</item>
/// <item>otherwise <c>/login?error=external-email-exists | external-refused | external-email-missing | locked-out | external-failed</c>.</item>
/// </list>
/// </summary>
public static class ExternalSignInRedirects
{
    public const int MaxNextLength = 512;

    /// <summary>
    /// The same rule as the web app's <c>safeNext</c>: a local path (starts with one <c>/</c>, never <c>//</c>), no
    /// backslash, no control characters, at most 512 characters. Anything else is dropped (no open redirect).
    /// </summary>
    public static string? SafeNext(string? next) =>
        next is { Length: > 0 and <= MaxNextLength }
        && next.StartsWith('/')
        && !next.StartsWith("//", StringComparison.Ordinal)
        && !next.Contains('\\', StringComparison.Ordinal)
        && !next.Any(char.IsControl)
            ? next
            : null;

    /// <summary>The redirect for <paramref name="outcome"/>.</summary>
    public static Uri For(ExternalSignInOutcome outcome, string baseUrl, Language language, string? next)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(baseUrl);
        var root = $"{baseUrl.TrimEnd('/')}/{language.ToCode()}";
        var safeNext = SafeNext(next);
        var nextQuery = safeNext is null ? string.Empty : "next=" + Uri.EscapeDataString(safeNext);
        var url = outcome.Status switch
        {
            ExternalSignInStatus.SignedIn => $"{root}/auth/external/done{Query(nextQuery)}",
            ExternalSignInStatus.TwoFactorRequired =>
                $"{root}/login?challenge={Uri.EscapeDataString(outcome.ChallengeToken ?? string.Empty)}{(nextQuery.Length == 0 ? string.Empty : "&" + nextQuery)}",
            ExternalSignInStatus.NewUser => $"{root}/signup?ext={Uri.EscapeDataString(outcome.Ticket ?? string.Empty)}",
            ExternalSignInStatus.EmailExists => $"{root}/login?error=external-email-exists",
            ExternalSignInStatus.Refused => $"{root}/login?error=external-refused",
            ExternalSignInStatus.EmailMissing => $"{root}/login?error=external-email-missing",
            ExternalSignInStatus.LockedOut => $"{root}/login?error=locked-out",
            _ => $"{root}/login?error=external-failed",
        };
        return new Uri(url, UriKind.Absolute);
    }

    private static string Query(string query) => query.Length == 0 ? string.Empty : "?" + query;
}

/// <summary>The start of an external sign-in (<c>GET /api/v1/auth/external/{provider}/start?lang=&amp;next=</c>).</summary>
/// <param name="Provider">The route's provider: <c>google</c>, <c>facebook</c> or <c>apple</c>.</param>
/// <param name="Lang">The web app's language (<c>bg</c>, <c>en</c>, <c>fi</c>) to come back to; default the request language.</param>
/// <param name="Next">Where to go after signing in: a local path such as <c>/en/fridge</c> (anything else is dropped).</param>
public sealed record ExternalStartQuery(string Provider, string? Lang, string? Next);

/// <summary>Rules for <see cref="ExternalStartQuery"/>.</summary>
public sealed class ExternalStartQueryValidator : AbstractValidator<ExternalStartQuery>
{
    public ExternalStartQueryValidator()
    {
        RuleFor(q => q.Provider).KnownProvider();
        RuleFor(q => q.Lang!).Must(l => LanguageCodes.TryParse(l, out _)).WithMessage("'lang' must be bg, en or fi.")
            .When(q => !string.IsNullOrEmpty(q.Lang));
        RuleFor(q => q.Next).MaximumLength(ExternalSignInRedirects.MaxNextLength);
    }
}

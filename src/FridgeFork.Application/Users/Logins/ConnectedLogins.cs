using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.Users.Registration;
using FridgeFork.Application.Users.Security;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users.Logins;

/// <summary>How the signed-in account can sign in (<c>GET /api/v1/me/logins</c>).</summary>
/// <param name="HasPassword">The account has a password. False: set one with "Forgot password" on the sign-in page.</param>
/// <param name="Methods">The providers that are switched on, and any other one still linked, in the fixed order Google, Facebook, Apple.</param>
public sealed record ConnectedLoginsResponse(bool HasPassword, IReadOnlyList<ConnectedLoginDto> Methods);

/// <summary>One sign-in provider of the account.</summary>
/// <param name="Provider"><c>google</c>, <c>facebook</c> or <c>apple</c>.</param>
/// <param name="Linked">The provider is connected to the account.</param>
/// <param name="CanLink"><c>POST /me/logins/{provider}/link</c> is possible (switched on, not connected, not an Admin account, and the account's e-mail
/// is confirmed: <c>emailConfirmed</c> of <c>GET /me</c> tells why not).</param>
/// <param name="CanUnlink">
/// <c>DELETE /me/logins/{provider}</c> is possible. False for the last sign-in method: no password and no other connected
/// provider that is switched on.
/// </param>
public sealed record ConnectedLoginDto(ExternalProvider Provider, bool Linked, bool CanLink, bool CanUnlink);

/// <summary>Use case: the caller's sign-in methods.</summary>
public sealed class GetConnectedLoginsHandler(IUserAccounts accounts, IExternalLoginProviders providers, ICurrentUser caller)
{
    public async Task<ConnectedLoginsResponse> HandleAsync(CancellationToken cancellationToken)
    {
        var user = await SecuritySteps.CallerAsync(accounts, caller, cancellationToken);
        var linked = ExternalProviders.Parse(user.ExternalLogins);
        return new ConnectedLoginsResponse(
            user.HasPassword,
            [.. providers.Enabled.Union(linked).Order().Select(provider => new ConnectedLoginDto(
                provider,
                Linked: linked.Contains(provider),
                CanLink: LoginRules.MayLink(user) && user.EmailConfirmed && !linked.Contains(provider),
                CanUnlink: linked.Contains(provider) && LoginRules.RemainsUsable(user, provider, providers.Enabled)))]);
    }
}

/// <summary>The rules of connecting and disconnecting providers.</summary>
internal static class LoginRules
{
    /// <summary>Admin and SuperAdmin accounts never sign in with a provider, so they cannot connect one either.</summary>
    public static bool MayLink(UserAccount user) => user.Level < RoleLevel.Admin;

    /// <summary>The account can still sign in without <paramref name="removed"/>: it has a password, or another connected provider that is switched on.</summary>
    public static bool RemainsUsable(UserAccount user, ExternalProvider removed, IReadOnlyList<ExternalProvider> switchedOn) =>
        user.HasPassword || ExternalProviders.Parse(user.ExternalLogins).Any(p => p != removed && switchedOn.Contains(p));

    /// <summary>The provider of a route, once its validator accepted the name.</summary>
    public static ExternalProvider ProviderOf(string name) =>
        ExternalProviders.TryParse(name, out var provider) ? provider : throw new EntityNotFoundException("Provider", name);

    public static IRuleBuilderOptions<T, string> KnownProvider<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().MaximumLength(20)
            .Must(p => ExternalProviders.TryParse(p, out _)).WithMessage("'provider' must be google, facebook or apple.");
}

/// <summary>Connect a provider (<c>POST /api/v1/me/logins/{provider}/link</c>).</summary>
/// <param name="Password">
/// The current password; required when the account has one (<c>hasPassword</c>). Accounts without a password send nothing but
/// must have signed in within the last 10 minutes (403 <c>reauthentication-required</c> otherwise).
/// </param>
/// <param name="Lang">The web app's language to come back to (<c>bg</c>, <c>en</c>, <c>fi</c>).</param>
public sealed record LinkLoginRequest(string? Password, Language? Lang)
{
    public override string ToString() => $"LinkLoginRequest {{ Lang = {Lang} }}";
}

/// <summary>The route and the body of a link request.</summary>
public sealed record LinkLoginCommand(string Provider, string? Password, Language? Lang)
{
    public override string ToString() => "LinkLoginCommand { }";
}

/// <summary>Rules for <see cref="LinkLoginCommand"/> (whether a password is needed depends on the account: the handler checks it).</summary>
public sealed class LinkLoginCommandValidator : AbstractValidator<LinkLoginCommand>
{
    public LinkLoginCommandValidator()
    {
        RuleFor(c => c.Provider).KnownProvider();
        RuleFor(c => c.Password).MaximumLength(LoginRequestValidator.MaxPasswordLength);
        RuleFor(c => c.Lang).NotNull().IsInEnum();
    }
}

/// <summary>Where to send the browser to connect a provider.</summary>
/// <param name="StartUrl">
/// A path on the API (<c>/api/v1/auth/external/{provider}/start?...</c>): navigate the same browser there (not a fetch). It
/// works once, for 5 minutes, and only in the browser that got this response (an HttpOnly cookie goes with it).
/// </param>
public sealed record LinkLoginResponse(string StartUrl);

/// <summary>
/// Use case: a signed-in user asks to connect a provider. Admin and above: 403 <c>external-login-not-allowed-for-role</c>.
/// The account's e-mail is not confirmed: 403 <c>email-not-confirmed</c>; otherwise someone could register with another
/// person's e-mail, connect their own login, and still get in after the real owner took the account over with "Forgot
/// password". A provider that is not switched on: 404. One already connected: 409 <c>external-provider-linked</c>. Then proves who is
/// asking (<see cref="SecuritySteps.ReauthenticateAsync"/>: the password, or a sign-in in the last 10 minutes), because a new
/// sign-in method gives lasting access. Returns the ticket that binds the round-trip to this browser (the API puts it in an
/// HttpOnly cookie); nothing is linked yet (<see cref="CompleteLoginLinkHandler"/>).
/// </summary>
public sealed class StartLoginLinkHandler(
    IUserAccounts accounts,
    IExternalLoginProviders providers,
    IExternalLinkTickets tickets,
    IRefreshTokenStore refreshTokens,
    IAuditLogWriter audit,
    ICurrentUser caller,
    AuthSettings settings,
    TimeProvider timeProvider)
{
    public async Task<AuthResult<LoginLinkStart>> HandleAsync(LinkLoginCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var user = await SecuritySteps.CallerAsync(accounts, caller, cancellationToken);
        var sessionId = caller.SessionId ?? throw new AccessDeniedException(isAuthenticated: false);
        var provider = LoginRules.ProviderOf(command.Provider);
        if (!LoginRules.MayLink(user))
        {
            await AuthAudit.WriteAsync(audit, caller, AuditActions.ExternalLoginRefused, user.Id, "link-admin", cancellationToken, method: provider.RouteName());
            throw new ActionForbiddenException(ForbiddenCodes.ExternalLoginNotAllowedForRole, "Admin accounts cannot connect a sign-in provider.");
        }

        if (!user.EmailConfirmed)
        {
            await AuthAudit.WriteAsync(audit, caller, AuditActions.ExternalLoginRefused, user.Id, "link-email-unconfirmed", cancellationToken, method: provider.RouteName());
            throw new ActionForbiddenException(ForbiddenCodes.EmailNotConfirmed, "Confirm your e-mail before connecting a sign-in provider.");
        }

        if (!providers.Enabled.Contains(provider))
        {
            throw new EntityNotFoundException("Provider", provider.RouteName());
        }

        if (ExternalProviders.Parse(user.ExternalLogins).Contains(provider))
        {
            throw new StateConflictException(AccountProblemCodes.ExternalProviderLinked, "An account of this provider is already connected.");
        }

        var proof = await SecuritySteps.ReauthenticateAsync(
            accounts, refreshTokens, audit, caller, settings, timeProvider, user, command.Password, cancellationToken);
        return proof is { } failure
            ? AuthResult<LoginLinkStart>.Fail(failure.Failure, failure.LockoutEnd)
            : AuthResult<LoginLinkStart>.Ok(new LoginLinkStart(provider, tickets.Issue(new ExternalLinkTicket(user.Id, sessionId, provider)), tickets.Lifetime));
    }
}

/// <summary>A link round-trip that may start.</summary>
/// <param name="Provider">The provider to go to.</param>
/// <param name="Ticket">The protected ticket for the browser's HttpOnly cookie (never in a URL or a body).</param>
/// <param name="Lifetime">How long the ticket works.</param>
public sealed record LoginLinkStart(ExternalProvider Provider, string Ticket, TimeSpan Lifetime)
{
    public override string ToString() => $"LoginLinkStart {{ Provider = {Provider} }}";
}

/// <summary>Disconnect a provider (<c>DELETE /api/v1/me/logins/{provider}</c>).</summary>
/// <param name="Password">The current password, as in <see cref="LinkLoginRequest"/>.</param>
public sealed record UnlinkLoginRequest(string? Password)
{
    public override string ToString() => "UnlinkLoginRequest { }";
}

/// <summary>The route and the body of an unlink request.</summary>
public sealed record UnlinkLoginCommand(string Provider, string? Password)
{
    public override string ToString() => "UnlinkLoginCommand { }";
}

/// <summary>Rules for <see cref="UnlinkLoginCommand"/>.</summary>
public sealed class UnlinkLoginCommandValidator : AbstractValidator<UnlinkLoginCommand>
{
    public UnlinkLoginCommandValidator()
    {
        RuleFor(c => c.Provider).KnownProvider();
        RuleFor(c => c.Password).MaximumLength(LoginRequestValidator.MaxPasswordLength);
    }
}

/// <summary>
/// Use case: a signed-in user disconnects a provider. Not connected: 404. The last sign-in method (no password and no other
/// connected provider that is switched on): 409 <c>last-sign-in-method</c>, checked again under a lock on the account when it
/// is removed. Proves who is asking first, like connecting. Then the user's <b>other</b> sessions end (they may have been
/// opened with the removed provider; this one stays), <c>auth.external-unlinked</c> is audited, and Apple's sign-in is revoked
/// at Apple (best effort, <see cref="ExternalGrants"/>). Returns null on success, or the credential failure to answer.
/// </summary>
public sealed class UnlinkLoginHandler(
    IUserAccounts accounts,
    IUserLogins logins,
    IExternalLoginProviders providers,
    ExternalGrants grants,
    IRefreshTokenStore refreshTokens,
    ISessionActivity sessions,
    IAuditLogWriter audit,
    ICurrentUser caller,
    AuthSettings settings,
    TimeProvider timeProvider)
{
    public async Task<(AuthFailure Failure, DateTimeOffset? LockoutEnd)?> HandleAsync(UnlinkLoginCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var user = await SecuritySteps.CallerAsync(accounts, caller, cancellationToken);
        var provider = LoginRules.ProviderOf(command.Provider);
        if (!ExternalProviders.Parse(user.ExternalLogins).Contains(provider))
        {
            throw NotLinked(provider);
        }

        if (!LoginRules.RemainsUsable(user, provider, providers.Enabled))
        {
            throw LastMethod();
        }

        var proof = await SecuritySteps.ReauthenticateAsync(
            accounts, refreshTokens, audit, caller, settings, timeProvider, user, command.Password, cancellationToken);
        if (proof is { } failure)
        {
            return failure;
        }

        var stored = await grants.ReadAsync(user.Id, provider, cancellationToken);
        switch (await logins.UnlinkAsync(user.Id, provider, providers.Enabled, cancellationToken))
        {
            case UnlinkLoginOutcome.NotLinked:
                throw NotLinked(provider);
            case UnlinkLoginOutcome.LastMethod:
                throw LastMethod();
        }

        // The login is gone: the rest runs to the end even when the client hangs up.
        var ended = await SecuritySteps.EndOtherSessionsAsync(
            refreshTokens, sessions, caller, user.Id, timeProvider.GetUtcNow().UtcDateTime, CancellationToken.None);
        await SecuritySteps.AuditAsync(audit, caller, AuditActions.ExternalLoginUnlinked, user.Id,
            new(StringComparer.Ordinal) { ["method"] = provider.RouteName(), ["otherSessionsEnded"] = ended }, CancellationToken.None);
        await grants.RevokeAsync(stored);
        return null;
    }

    private static EntityNotFoundException NotLinked(ExternalProvider provider) => new("Login", provider.RouteName());

    private static StateConflictException LastMethod() =>
        new(AccountProblemCodes.LastSignInMethod, "This is the only way to sign in to the account.");
}

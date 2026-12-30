using System.Text.Json;
using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users.Auth;

/// <summary>Sign-in input (<c>POST /api/v1/auth/login</c>).</summary>
/// <param name="Email">E-mail.</param>
/// <param name="Password">Password.</param>
/// <param name="TurnstileToken">The Cloudflare Turnstile widget's response token.</param>
public sealed record LoginRequest(string Email, string Password, string TurnstileToken);

/// <summary>Rules for <see cref="LoginRequest"/>. Only shape and size: password rules apply when a password is set, not at sign-in.</summary>
public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public const int MaxEmailLength = 256;
    public const int MaxPasswordLength = 128;
    public const int MaxTurnstileTokenLength = 2048;

    public LoginRequestValidator()
    {
        RuleFor(r => r.Email).NotEmpty().MaximumLength(MaxEmailLength).EmailAddress();
        RuleFor(r => r.Password).NotEmpty().MaximumLength(MaxPasswordLength);
        RuleFor(r => r.TurnstileToken).NotEmpty().MaximumLength(MaxTurnstileTokenLength);
    }
}

/// <summary>
/// Use case: password sign-in. Turnstile first, then the password. Failures (passwords and TOTP codes share the count)
/// are throttled progressively, see <see cref="LoginThrottlePolicy"/>: the 5th failure in a 24-hour window and every one
/// after it lock the account for a delay that doubles every 5 failures (30 s, 1 min, 2 min, ... up to 24 h); while
/// locked, attempts get 429 <c>locked-out</c> with <c>Retry-After</c> and are not counted. Admins must use TOTP: an admin with an authenticator gets a 2FA challenge, an admin without one an
/// enrolment challenge (no session until enrolled). Users without 2FA are signed in at once.
/// Audits <c>auth.login</c>, <c>auth.login-failed</c> and <c>auth.lockout</c> (each throttle, with <c>delaySeconds</c>).
/// </summary>
public sealed class LoginHandler(
    IUserAccounts accounts,
    ITurnstileVerifier turnstile,
    IChallengeTokens challenges,
    AuthSessionIssuer sessions,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AuthResult<LoginResponse>> HandleAsync(LoginRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!await turnstile.VerifyAsync(request.TurnstileToken, caller.IpAddress, cancellationToken))
        {
            return AuthResult<LoginResponse>.Fail(AuthFailure.TurnstileFailed);
        }

        var user = await accounts.FindByEmailAsync(request.Email.Trim(), cancellationToken);
        if (user is null)
        {
            accounts.SimulatePasswordCheck(request.Password);
            await AuthAudit.WriteAsync(audit, caller, AuditActions.LoginFailed, null, "unknown-user", cancellationToken);
            return AuthResult<LoginResponse>.Fail(AuthFailure.InvalidCredentials);
        }

        var check = await accounts.CheckPasswordAsync(user.Id, request.Password, cancellationToken);
        var failure = await AuthAudit.FailureAsync(audit, caller, timeProvider, user.Id, check, "bad-password", cancellationToken);
        if (failure is not null)
        {
            return AuthResult<LoginResponse>.Fail(failure.Value, check.LockoutEnd);
        }

        if (Roles.AtLeast(user.Roles, RoleLevel.Admin) && !user.UsesAuthenticator)
        {
            return Challenge(LoginStatus.EnrolmentRequired, user.Id, ChallengePurpose.Enrolment);
        }

        if (user.TwoFactorEnabled)
        {
            return Challenge(LoginStatus.TwoFactorRequired, user.Id, ChallengePurpose.TwoFactor);
        }

        await accounts.ResetFailedAttemptsAsync(user.Id, cancellationToken);
        var session = await sessions.StartAsync(user, cancellationToken);
        await AuthAudit.WriteAsync(audit, caller, AuditActions.Login, user.Id, null, cancellationToken, session.Value!.User.Roles);
        return AuthResult<LoginResponse>.Ok(new LoginResponse(LoginStatus.SignedIn, session.Value, null), session.Cookie);
    }

    private AuthResult<LoginResponse> Challenge(LoginStatus status, Guid userId, ChallengePurpose purpose)
    {
        var challenge = challenges.Issue(userId, purpose);
        return AuthResult<LoginResponse>.Ok(new LoginResponse(
            status,
            null,
            new ChallengeDto(challenge.Token, new DateTimeOffset(challenge.ExpiresAt, TimeSpan.Zero))));
    }
}

/// <summary>Audit rows of the sign-in steps. Never e-mails, passwords, codes or tokens.</summary>
internal static class AuthAudit
{
    public static Task WriteAsync(
        IAuditLogWriter audit,
        ICurrentUser caller,
        string action,
        Guid? userId,
        string? reason,
        CancellationToken cancellationToken,
        IReadOnlyList<string>? roles = null,
        int? delaySeconds = null,
        string? method = null,
        int? secondsSinceReplacement = null)
    {
        var details = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (reason is not null)
        {
            details["reason"] = reason;
        }

        if (method is not null)
        {
            details["method"] = method;
        }

        if (delaySeconds is not null)
        {
            details["delaySeconds"] = delaySeconds;
        }

        if (secondsSinceReplacement is not null)
        {
            details["secondsSinceReplacement"] = secondsSinceReplacement;
        }

        if (roles is not null)
        {
            details["roles"] = roles;
        }

        return audit.WriteAsync(
            new AuditEntry(
                userId,
                action,
                userId is null ? null : "User",
                userId?.ToString(),
                caller.IpAddress,
                details.Count == 0 ? null : JsonSerializer.Serialize(details)),
            cancellationToken);
    }

    /// <summary>
    /// Audits a failed check, and the throttle it caused (<c>auth.lockout</c> with <c>delaySeconds</c>: how long the
    /// account is now locked, rounded up); returns the failure to answer with, or null on success.
    /// </summary>
    public static async Task<AuthFailure?> FailureAsync(
        IAuditLogWriter audit,
        ICurrentUser caller,
        TimeProvider timeProvider,
        Guid userId,
        CredentialCheck check,
        string reason,
        CancellationToken cancellationToken)
    {
        switch (check.Status)
        {
            case CredentialCheckStatus.Succeeded:
                return null;
            case CredentialCheckStatus.LockedOut when !check.LockedOutNow:
                await WriteAsync(audit, caller, AuditActions.LoginFailed, userId, "locked-out", cancellationToken);
                return AuthFailure.LockedOut;
            default:
                await WriteAsync(audit, caller, AuditActions.LoginFailed, userId, reason, cancellationToken);
                if (check.LockedOutNow)
                {
                    var delay = check.LockoutEnd is { } end ? end - timeProvider.GetUtcNow() : TimeSpan.Zero;
                    var delaySeconds = (int)Math.Ceiling(Math.Max(0, delay.TotalSeconds));
                    await WriteAsync(audit, caller, AuditActions.Lockout, userId, null, cancellationToken, delaySeconds: delaySeconds);
                    return AuthFailure.LockedOut;
                }

                return reason == "bad-code" ? AuthFailure.InvalidCode : AuthFailure.InvalidCredentials;
        }
    }
}

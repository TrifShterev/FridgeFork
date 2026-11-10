using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Users.Auth;

/// <summary>
/// The TOTP step of a sign-in (<c>POST /api/v1/auth/login/2fa</c>) and the enrolment confirmation
/// (<c>POST /api/v1/auth/2fa/enrol/confirm</c>).
/// </summary>
/// <param name="ChallengeToken">The <c>challenge.token</c> from <c>POST /auth/login</c>.</param>
/// <param name="Code">
/// The 6-digit code from the authenticator app (or from the text message, for accounts with SMS two-factor). At the sign-in step (<c>/auth/login/2fa</c>) a recovery code
/// (<c>XXXXX-XXXXX</c>, the dash optional, any case) works too, once.
/// </param>
public sealed record TwoFactorCodeRequest(string ChallengeToken, string Code);

/// <summary>Rules for <see cref="TwoFactorCodeRequest"/>.</summary>
public sealed class TwoFactorCodeRequestValidator : AbstractValidator<TwoFactorCodeRequest>
{
    public TwoFactorCodeRequestValidator()
    {
        RuleFor(r => r.ChallengeToken).NotEmpty().MaximumLength(ChallengeRequestValidator.MaxTokenLength);
        RuleFor(r => r.Code).NotEmpty().Must(TwoFactorCodes.IsWellFormed).WithMessage("'code' must be a 6-digit code or a recovery code.");
    }
}

/// <summary>Enrolment start input (<c>POST /api/v1/auth/2fa/enrol/start</c>).</summary>
/// <param name="ChallengeToken">The enrolment <c>challenge.token</c> from <c>POST /auth/login</c>.</param>
public sealed record ChallengeRequest(string ChallengeToken);

/// <summary>Rules for <see cref="ChallengeRequest"/>.</summary>
public sealed class ChallengeRequestValidator : AbstractValidator<ChallengeRequest>
{
    public const int MaxTokenLength = 2048;

    public ChallengeRequestValidator()
    {
        RuleFor(r => r.ChallengeToken).NotEmpty().MaximumLength(MaxTokenLength);
    }
}

/// <summary>What the enrolment screen shows.</summary>
/// <param name="SharedKey">The key for manual entry (Base32, in blocks of 4).</param>
/// <param name="AuthenticatorUri">The <c>otpauth://totp/...</c> URI to render as a QR code.</param>
/// <param name="Digits">Code length (6).</param>
/// <param name="PeriodSeconds">Code period (30).</param>
public sealed record EnrolmentResponse(string SharedKey, string AuthenticatorUri, int Digits, int PeriodSeconds);

/// <summary>
/// Use case: the TOTP step of a sign-in. Wrong codes count as failures, in the same progressive throttle as passwords
/// (<see cref="LoginThrottlePolicy"/>: the 5th failure in the window locks for 30 s, and so on). Audits
/// <c>auth.login</c> / <c>auth.login-failed</c> / <c>auth.lockout</c>.
/// </summary>
public sealed class LoginTwoFactorHandler(
    IUserAccounts accounts,
    IChallengeTokens challenges,
    AuthSessionIssuer sessions,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AuthResult<SessionResponse>> HandleAsync(TwoFactorCodeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var userId = challenges.Validate(request.ChallengeToken, ChallengePurpose.TwoFactor);
        var user = userId is null ? null : await accounts.FindByIdAsync(userId.Value, cancellationToken);
        if (user is null || !user.TwoFactorEnabled)
        {
            return AuthResult<SessionResponse>.Fail(AuthFailure.InvalidChallenge);
        }

        // SMS users (User / Pro with the method Sms) send the code from POST /auth/login/2fa/sms/send; everyone else the
        // authenticator's. Recovery codes work for both.
        var isRecoveryCode = TwoFactorCodes.IsRecoveryCode(request.Code);
        var usesSms = !isRecoveryCode && user.UsesSmsTwoFactor;
        var check = isRecoveryCode
            ? await accounts.RedeemRecoveryCodeAsync(user.Id, TwoFactorCodes.NormalizeRecoveryCode(request.Code), cancellationToken)
            : usesSms
                ? await accounts.CheckSmsCodeAsync(user.Id, SmsCodePurpose.SignIn, request.Code, cancellationToken)
                : await accounts.CheckAuthenticatorCodeAsync(user.Id, request.Code, cancellationToken);
        var failure = await AuthAudit.FailureAsync(audit, caller, timeProvider, user.Id, check, "bad-code", cancellationToken);
        if (failure is not null)
        {
            return AuthResult<SessionResponse>.Fail(failure.Value, check.LockoutEnd);
        }

        await accounts.ResetFailedAttemptsAsync(user.Id, cancellationToken);
        var session = await sessions.StartAsync(user, cancellationToken);
        if (isRecoveryCode)
        {
            await AuthAudit.WriteAsync(audit, caller, AuditActions.RecoveryCodeUsed, user.Id, null, cancellationToken);
        }

        await AuthAudit.WriteAsync(audit, caller, AuditActions.Login, user.Id, null, cancellationToken, user.Roles,
            method: isRecoveryCode ? "recovery-code" : usesSms ? "sms" : null);
        return session;
    }
}

/// <summary>The shapes of second-factor codes: 6-digit TOTP codes and Identity's recovery codes (<c>XXXXX-XXXXX</c>).</summary>
public static class TwoFactorCodes
{
    /// <summary>How many recovery codes a user gets: 10.</summary>
    public const int RecoveryCodeCount = 10;

    /// <summary>True for a 6-digit code.</summary>
    public static bool IsTotp(string? code) =>
        code is { Length: 6 } && code.All(char.IsAsciiDigit);

    /// <summary>True for a recovery code: 10 letters or digits, optionally split 5 + 5 by a dash.</summary>
    public static bool IsRecoveryCode(string? code)
    {
        if (code is null)
        {
            return false;
        }

        var compact = code.Length == 11 && code[5] == '-' ? string.Concat(code.AsSpan(0, 5), code.AsSpan(6)) : code;
        return compact.Length == 10 && compact.All(char.IsAsciiLetterOrDigit);
    }

    /// <summary>A TOTP or a recovery code.</summary>
    public static bool IsWellFormed(string? code) => IsTotp(code) || IsRecoveryCode(code);

    /// <summary>A recovery code as Identity stores it: upper case, <c>XXXXX-XXXXX</c>.</summary>
    public static string NormalizeRecoveryCode(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        var compact = code.Replace("-", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        return compact.Length == 10 ? string.Concat(compact.AsSpan(0, 5), "-", compact.AsSpan(5)) : compact;
    }
}

/// <summary>
/// Use case: show the authenticator key to an admin who has none enrolled. Needs an enrolment challenge, so only the
/// holder of a just-verified admin password gets here.
/// </summary>
public sealed class StartEnrolmentHandler(IUserAccounts accounts, IChallengeTokens challenges)
{
    public const int Digits = 6;
    public const int PeriodSeconds = 30;

    public async Task<AuthResult<EnrolmentResponse>> HandleAsync(ChallengeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var user = await EnrolmentChallenge.ResolveAsync(accounts, challenges, request.ChallengeToken, cancellationToken);
        if (user is null)
        {
            return AuthResult<EnrolmentResponse>.Fail(AuthFailure.InvalidChallenge);
        }

        var setup = await accounts.GetOrCreateAuthenticatorKeyAsync(user.Id, cancellationToken);
        return AuthResult<EnrolmentResponse>.Ok(new EnrolmentResponse(setup.SharedKey, setup.AuthenticatorUri, Digits, PeriodSeconds));
    }
}

/// <summary>
/// Use case: confirm the enrolment with a first code, turn 2FA on and sign the admin in. Audits
/// <c>auth.2fa-enrolled</c> and <c>auth.login</c>; wrong codes count as failures.
/// </summary>
public sealed class ConfirmEnrolmentHandler(
    IUserAccounts accounts,
    IChallengeTokens challenges,
    AuthSessionIssuer sessions,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AuthResult<SessionResponse>> HandleAsync(TwoFactorCodeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var user = await EnrolmentChallenge.ResolveAsync(accounts, challenges, request.ChallengeToken, cancellationToken);
        if (user is null || !user.HasAuthenticatorKey)
        {
            return AuthResult<SessionResponse>.Fail(AuthFailure.InvalidChallenge);
        }

        var check = await accounts.CheckAuthenticatorCodeAsync(user.Id, request.Code, cancellationToken);
        var failure = await AuthAudit.FailureAsync(audit, caller, timeProvider, user.Id, check, "bad-code", cancellationToken);
        if (failure is not null)
        {
            return AuthResult<SessionResponse>.Fail(failure.Value, check.LockoutEnd);
        }

        await accounts.EnableTwoFactorAsync(user.Id, TwoFactorMethod.Authenticator, cancellationToken);
        await accounts.ResetFailedAttemptsAsync(user.Id, cancellationToken);
        await AuthAudit.WriteAsync(audit, caller, AuditActions.TwoFactorEnrolled, user.Id, null, cancellationToken);

        var enrolled = await accounts.FindByIdAsync(user.Id, cancellationToken) ?? user with { TwoFactorEnabled = true };
        var session = await sessions.StartAsync(enrolled, cancellationToken);
        await AuthAudit.WriteAsync(audit, caller, AuditActions.Login, user.Id, null, cancellationToken, enrolled.Roles);
        return session;
    }
}

internal static class EnrolmentChallenge
{
    /// <summary>The admin an enrolment challenge belongs to, while they still have no working 2FA; otherwise null.</summary>
    public static async Task<UserAccount?> ResolveAsync(IUserAccounts accounts, IChallengeTokens challenges, string token, CancellationToken cancellationToken)
    {
        var userId = challenges.Validate(token, ChallengePurpose.Enrolment);
        if (userId is null)
        {
            return null;
        }

        var user = await accounts.FindByIdAsync(userId.Value, cancellationToken);
        return user is not null && Roles.AtLeast(user.Roles, RoleLevel.Admin) && !user.UsesAuthenticator ? user : null;
    }
}

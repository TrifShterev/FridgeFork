using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.Users.Registration;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Users.Security;

/// <summary>A 6-digit SMS code (<c>POST /me/2fa/sms/confirm</c>).</summary>
/// <param name="Code">The code from the text message.</param>
public sealed record SmsCodeRequest(string Code)
{
    public override string ToString() => "SmsCodeRequest { }";
}

/// <summary>Rules for <see cref="SmsCodeRequest"/>.</summary>
public sealed class SmsCodeRequestValidator : AbstractValidator<SmsCodeRequest>
{
    public SmsCodeRequestValidator()
    {
        RuleFor(r => r.Code).NotEmpty().Must(TwoFactorCodes.IsTotp).WithMessage("'code' must be 6 digits.");
    }
}

/// <summary>The checks both SMS enrolment steps make first.</summary>
internal static class SmsEnrolment
{
    /// <summary>
    /// The caller, when SMS 2FA may be turned on for them: switched on (404 otherwise), User or Pro (403
    /// <c>two-factor-sms-not-allowed-for-role</c> for Admin and above) and 2FA still off (409 <c>two-factor-already-enabled</c>).
    /// </summary>
    public static async Task<UserAccount> CallerAsync(
        IUserAccounts accounts,
        ICurrentUser caller,
        SmsCodeDispatcher dispatcher,
        CancellationToken cancellationToken)
    {
        dispatcher.RequireEnabled();
        var user = await SecuritySteps.CallerAsync(accounts, caller, cancellationToken);
        if (Roles.AtLeast(user.Roles, RoleLevel.Admin))
        {
            throw new ActionForbiddenException(ForbiddenCodes.TwoFactorSmsNotAllowedForRole, "Admin accounts use an authenticator app.");
        }

        if (user.TwoFactorEnabled)
        {
            throw new StateConflictException(AccountProblemCodes.TwoFactorAlreadyEnabled, "Two-factor authentication is already on.");
        }

        return user;
    }
}

/// <summary>
/// Use case: start turning on SMS 2FA (<c>POST /api/v1/me/2fa/sms/start</c>). Proves who is asking like the authenticator
/// set-up (the password, or a sign-in in the last 10 minutes for accounts without one), then texts a 6-digit code to the
/// profile's phone number. At most 3 codes per 15 minutes, 30 s apart, and 10 SMS an hour per account (429
/// <c>sms-send-limit</c>). No phone number: 409 <c>phone-number-missing</c>. Switched off: 404. Admin and above: 403
/// <c>two-factor-sms-not-allowed-for-role</c>. 2FA on already: 409 <c>two-factor-already-enabled</c>. Audits
/// <c>auth.2fa-sms-sent</c>.
/// </summary>
public sealed class StartSmsEnrolmentHandler(
    IUserAccounts accounts,
    IRefreshTokenStore refreshTokens,
    SmsCodeDispatcher dispatcher,
    IAuditLogWriter audit,
    ICurrentUser caller,
    AuthSettings settings,
    TimeProvider timeProvider)
{
    public async Task<AuthResult<SmsCodeSentResponse>> HandleAsync(StartTwoFactorRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await SmsEnrolment.CallerAsync(accounts, caller, dispatcher, cancellationToken);

        var proof = await SecuritySteps.ReauthenticateAsync(accounts, refreshTokens, audit, caller, settings, timeProvider, user, request.Password, cancellationToken);
        if (proof is { } failure)
        {
            return AuthResult<SmsCodeSentResponse>.Fail(failure.Failure, failure.LockoutEnd);
        }

        var sent = await dispatcher.SendAsync(
            user,
            SmsCodePurpose.Enrolment,
            "enrolment:" + user.Id.ToString("N"),
            SmsTwoFactorPolicy.MaxEnrolmentSends,
            SmsTwoFactorPolicy.EnrolmentWindow,
            cancellationToken);
        return AuthResult<SmsCodeSentResponse>.Ok(sent);
    }
}

/// <summary>
/// Use case: confirm SMS 2FA with the texted code (<c>POST /api/v1/me/2fa/sms/confirm</c>): the phone number is marked
/// confirmed, 2FA goes on with the method SMS, 10 recovery codes are returned (shown once), the user's <b>other</b>
/// sessions end and <c>auth.2fa-enabled</c> is audited (method <c>sms</c>). Wrong or expired code:
/// <see cref="AuthFailure.WrongCode"/> (counts toward the sign-in throttle). Same 404 / 403 / 409 rules as the start.
/// </summary>
public sealed class ConfirmSmsEnrolmentHandler(
    IUserAccounts accounts,
    IRefreshTokenStore refreshTokens,
    ISessionActivity sessions,
    SmsCodeDispatcher dispatcher,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AuthResult<RecoveryCodesResponse>> HandleAsync(SmsCodeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await SmsEnrolment.CallerAsync(accounts, caller, dispatcher, cancellationToken);

        var check = await accounts.CheckSmsCodeAsync(user.Id, SmsCodePurpose.Enrolment, request.Code, cancellationToken);
        if (await SecuritySteps.CheckAsync(audit, caller, timeProvider, user.Id, check, isPassword: false, cancellationToken) is { } failure)
        {
            return AuthResult<RecoveryCodesResponse>.Fail(failure, check.LockoutEnd);
        }

        await accounts.EnableTwoFactorAsync(user.Id, TwoFactorMethod.Sms, cancellationToken);
        var codes = await accounts.GenerateRecoveryCodesAsync(user.Id, TwoFactorCodes.RecoveryCodeCount, cancellationToken);
        var ended = await SecuritySteps.EndOtherSessionsAsync(refreshTokens, sessions, caller, user.Id, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        await SecuritySteps.AuditAsync(audit, caller, AuditActions.TwoFactorEnabled, user.Id,
            new(StringComparer.Ordinal) { ["method"] = "sms", ["otherSessionsEnded"] = ended }, cancellationToken);
        return AuthResult<RecoveryCodesResponse>.Ok(new RecoveryCodesResponse(codes));
    }
}

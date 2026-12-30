using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Features;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Application.Users.Registration;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Users.Security;

/// <summary>Start turning on 2FA (<c>POST /api/v1/me/2fa/start</c>).</summary>
/// <param name="Password">
/// The current password; required when the account has one (<c>hasPassword</c>). Accounts without one (an external
/// provider only) send nothing but must have signed in within the last 10 minutes (403 <c>reauthentication-required</c> otherwise).
/// </param>
public sealed record StartTwoFactorRequest(string? Password)
{
    public override string ToString() => "StartTwoFactorRequest { }";
}

/// <summary>Rules for <see cref="StartTwoFactorRequest"/>.</summary>
public sealed class StartTwoFactorRequestValidator : AbstractValidator<StartTwoFactorRequest>
{
    public StartTwoFactorRequestValidator()
    {
        RuleFor(r => r.Password).MaximumLength(LoginRequestValidator.MaxPasswordLength);
    }
}

/// <summary>A 6-digit authenticator code (<c>POST /me/2fa/confirm</c>, <c>/me/2fa/recovery-codes</c>).</summary>
/// <param name="Code">The current code from the authenticator app.</param>
public sealed record TotpCodeRequest(string Code)
{
    public override string ToString() => "TotpCodeRequest { }";
}

/// <summary>Rules for <see cref="TotpCodeRequest"/>.</summary>
public sealed class TotpCodeRequestValidator : AbstractValidator<TotpCodeRequest>
{
    public TotpCodeRequestValidator()
    {
        RuleFor(r => r.Code).NotEmpty().Must(TwoFactorCodes.IsTotp).WithMessage("'code' must be 6 digits.");
    }
}

/// <summary>Turn 2FA off (<c>POST /api/v1/me/2fa/disable</c>): exactly one of <c>code</c> and <c>password</c>.</summary>
/// <param name="Code">A current authenticator code or an unused recovery code.</param>
/// <param name="Password">The current password (accounts with a password only).</param>
public sealed record DisableTwoFactorRequest(string? Code, string? Password)
{
    public override string ToString() => "DisableTwoFactorRequest { }";
}

/// <summary>Rules for <see cref="DisableTwoFactorRequest"/>.</summary>
public sealed class DisableTwoFactorRequestValidator : AbstractValidator<DisableTwoFactorRequest>
{
    public DisableTwoFactorRequestValidator()
    {
        RuleFor(r => r).Must(r => string.IsNullOrEmpty(r.Code) != string.IsNullOrEmpty(r.Password))
            .WithMessage("Send exactly one of 'code' and 'password'.").OverridePropertyName("code");
        RuleFor(r => r.Code!).Must(TwoFactorCodes.IsWellFormed).WithMessage("'code' must be a 6-digit code or a recovery code.")
            .When(r => !string.IsNullOrEmpty(r.Code));
        RuleFor(r => r.Password).MaximumLength(LoginRequestValidator.MaxPasswordLength);
    }
}

/// <summary>New recovery codes, shown once. Each works once at the sign-in's code step instead of a TOTP code.</summary>
/// <param name="RecoveryCodes">10 codes (<c>XXXXX-XXXXX</c>).</param>
public sealed record RecoveryCodesResponse(IReadOnlyList<string> RecoveryCodes)
{
    public override string ToString() => "RecoveryCodesResponse { }";
}

/// <summary>Shared steps of the self-service security use cases (2FA, connected sign-in methods, account deletion).</summary>
internal static class SecuritySteps
{
    public static async Task<UserAccount> CallerAsync(IUserAccounts accounts, ICurrentUser caller, CancellationToken cancellationToken)
    {
        var userId = caller.RequireSignedIn();
        return await accounts.FindByIdAsync(userId, cancellationToken)
            ?? throw new AccessDeniedException(isAuthenticated: false);
    }

    /// <summary>The failure to answer for a credential check, or null on success. Audits like a sign-in step.</summary>
    public static async Task<AuthFailure?> CheckAsync(
        IAuditLogWriter audit,
        ICurrentUser caller,
        TimeProvider timeProvider,
        Guid userId,
        CredentialCheck check,
        bool isPassword,
        CancellationToken cancellationToken)
    {
        var failure = await AuthAudit.FailureAsync(audit, caller, timeProvider, userId, check, isPassword ? "bad-password" : "bad-code", cancellationToken);
        return failure switch
        {
            null => null,
            AuthFailure.LockedOut => AuthFailure.LockedOut,
            _ => isPassword ? AuthFailure.WrongPassword : AuthFailure.WrongCode,
        };
    }

    /// <summary>
    /// Proves who is asking for a security change: the current password for accounts with one (400 <c>validation</c> when
    /// missing; a wrong one counts toward the sign-in throttle), or a sign-in within <see cref="AuthSettings.ReauthenticationWindow"/>
    /// for accounts without one (403 <c>reauthentication-required</c> otherwise). Null when proven.
    /// </summary>
    public static async Task<(AuthFailure Failure, DateTimeOffset? LockoutEnd)?> ReauthenticateAsync(
        IUserAccounts accounts,
        IRefreshTokenStore refreshTokens,
        IAuditLogWriter audit,
        ICurrentUser caller,
        AuthSettings settings,
        TimeProvider timeProvider,
        UserAccount user,
        string? password,
        CancellationToken cancellationToken)
    {
        if (user.HasPassword)
        {
            if (string.IsNullOrEmpty(password))
            {
                throw new ValidationException([new ValidationFailure("password", "'password' is required for this account.")]);
            }

            var check = await accounts.CheckPasswordAsync(user.Id, password, cancellationToken);
            return await CheckAsync(audit, caller, timeProvider, user.Id, check, isPassword: true, cancellationToken) is { } failure
                ? (failure, check.LockoutEnd)
                : null;
        }

        var started = caller.SessionId is { } sessionId ? await refreshTokens.GetSessionStartAsync(sessionId, cancellationToken) : null;
        if (started is not { } start || timeProvider.GetUtcNow().UtcDateTime - start > settings.ReauthenticationWindow)
        {
            throw new ActionForbiddenException(ForbiddenCodes.ReauthenticationRequired, "Sign in again, then repeat the change.");
        }

        return null;
    }

    /// <summary>
    /// Checks a 6-digit second-factor code the way the account receives it: an SMS sign-in code for SMS users, the
    /// authenticator's code otherwise.
    /// </summary>
    public static Task<CredentialCheck> CheckSecondFactorCodeAsync(IUserAccounts accounts, UserAccount user, string code, CancellationToken cancellationToken) =>
        user.UsesSmsTwoFactor
            ? accounts.CheckSmsCodeAsync(user.Id, SmsCodePurpose.SignIn, code, cancellationToken)
            : accounts.CheckAuthenticatorCodeAsync(user.Id, code, cancellationToken);

    /// <summary>Ends the user's other sessions (refresh tokens revoked, access tokens rejected at once); returns how many.</summary>
    public static async Task<int> EndOtherSessionsAsync(
        IRefreshTokenStore refreshTokens,
        ISessionActivity sessions,
        ICurrentUser caller,
        Guid userId,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var families = await refreshTokens.RevokeOtherSessionsAsync(userId, caller.SessionId, cancellationToken);
        foreach (var family in families)
        {
            sessions.End(family, nowUtc);
        }

        return families.Count;
    }

    public static Task AuditAsync(IAuditLogWriter audit, ICurrentUser caller, string action, Guid userId, Dictionary<string, object?> details, CancellationToken cancellationToken) =>
        audit.WriteAsync(
            new AuditEntry(userId, action, "User", userId.ToString(), caller.IpAddress, JsonSerializer.Serialize(details)),
            cancellationToken);
}

/// <summary>
/// Use case: start turning on 2FA. Proves who is asking (the password, or a sign-in in the last 10 minutes for accounts
/// without one), then returns the authenticator key and <c>otpauth://</c> URI (the same key on a repeat call until
/// confirmed). 2FA already on: 409 <c>two-factor-already-enabled</c>. Wrong password: <see cref="AuthFailure.WrongPassword"/>
/// (counts toward the sign-in throttle).
/// </summary>
public sealed class StartTwoFactorHandler(
    IUserAccounts accounts,
    IRefreshTokenStore refreshTokens,
    IAuditLogWriter audit,
    ICurrentUser caller,
    AuthSettings settings,
    TimeProvider timeProvider)
{
    public async Task<AuthResult<EnrolmentResponse>> HandleAsync(StartTwoFactorRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await SecuritySteps.CallerAsync(accounts, caller, cancellationToken);
        if (user.TwoFactorEnabled)
        {
            throw new StateConflictException(AccountProblemCodes.TwoFactorAlreadyEnabled, "Two-factor authentication is already on.");
        }

        var proof = await SecuritySteps.ReauthenticateAsync(accounts, refreshTokens, audit, caller, settings, timeProvider, user, request.Password, cancellationToken);
        if (proof is { } failure)
        {
            return AuthResult<EnrolmentResponse>.Fail(failure.Failure, failure.LockoutEnd);
        }

        var setup = await accounts.GetOrCreateAuthenticatorKeyAsync(user.Id, cancellationToken);
        return AuthResult<EnrolmentResponse>.Ok(
            new EnrolmentResponse(setup.SharedKey, setup.AuthenticatorUri, StartEnrolmentHandler.Digits, StartEnrolmentHandler.PeriodSeconds));
    }
}

/// <summary>
/// Use case: confirm the authenticator with a first code: 2FA goes on, 10 recovery codes are returned (shown once), the
/// user's <b>other</b> sessions end, and <c>auth.2fa-enabled</c> is audited. From the next sign-in a code is required.
/// Not started: 409 <c>two-factor-not-started</c>; already on: 409 <c>two-factor-already-enabled</c>; wrong code:
/// <see cref="AuthFailure.WrongCode"/>.
/// </summary>
public sealed class ConfirmTwoFactorHandler(
    IUserAccounts accounts,
    IRefreshTokenStore refreshTokens,
    ISessionActivity sessions,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AuthResult<RecoveryCodesResponse>> HandleAsync(TotpCodeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await SecuritySteps.CallerAsync(accounts, caller, cancellationToken);
        if (user.TwoFactorEnabled)
        {
            throw new StateConflictException(AccountProblemCodes.TwoFactorAlreadyEnabled, "Two-factor authentication is already on.");
        }

        if (!user.HasAuthenticatorKey)
        {
            throw new StateConflictException(AccountProblemCodes.TwoFactorNotStarted, "Start the set-up first.");
        }

        var check = await accounts.CheckAuthenticatorCodeAsync(user.Id, request.Code, cancellationToken);
        if (await SecuritySteps.CheckAsync(audit, caller, timeProvider, user.Id, check, isPassword: false, cancellationToken) is { } failure)
        {
            return AuthResult<RecoveryCodesResponse>.Fail(failure, check.LockoutEnd);
        }

        await accounts.EnableTwoFactorAsync(user.Id, TwoFactorMethod.Authenticator, cancellationToken);
        var codes = await accounts.GenerateRecoveryCodesAsync(user.Id, TwoFactorCodes.RecoveryCodeCount, cancellationToken);
        var ended = await SecuritySteps.EndOtherSessionsAsync(refreshTokens, sessions, caller, user.Id, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        await SecuritySteps.AuditAsync(audit, caller, AuditActions.TwoFactorEnabled, user.Id,
            new(StringComparer.Ordinal) { ["otherSessionsEnded"] = ended }, cancellationToken);
        return AuthResult<RecoveryCodesResponse>.Ok(new RecoveryCodesResponse(codes));
    }
}

/// <summary>
/// Use case: turn 2FA off with a code (TOTP or recovery) or the password. Admin and SuperAdmin: 403
/// <c>two-factor-required-for-role</c> (2FA stays forced). Off already: 409 <c>two-factor-not-enabled</c>. The key and the
/// recovery codes are dropped, the <b>other</b> sessions end, <c>auth.2fa-disabled</c> is audited.
/// </summary>
public sealed class DisableTwoFactorHandler(
    IUserAccounts accounts,
    IRefreshTokenStore refreshTokens,
    ISessionActivity sessions,
    IAuditLogWriter audit,
    ICurrentUser caller,
    PlanLimitsOptions limits,
    TimeProvider timeProvider,
    MyFridge.Scans.SnapFridgeOptions? snapFridge = null,
    ShoppingBasket.ShoppingBasketOptions? shoppingBasket = null,
    Features.IFeatureAvailability? features = null)
{
    public async Task<AuthResult<CurrentUserDto>> HandleAsync(DisableTwoFactorRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await SecuritySteps.CallerAsync(accounts, caller, cancellationToken);
        if (user.Level >= RoleLevel.Admin)
        {
            throw new ActionForbiddenException(ForbiddenCodes.TwoFactorRequiredForRole, "Admin accounts must keep two-factor authentication on.");
        }

        if (!user.TwoFactorEnabled)
        {
            throw new StateConflictException(AccountProblemCodes.TwoFactorNotEnabled, "Two-factor authentication is off.");
        }

        CredentialCheck check;
        var isPassword = string.IsNullOrEmpty(request.Code);
        if (isPassword)
        {
            if (!user.HasPassword)
            {
                throw new ValidationException([new ValidationFailure("code", "This account has no password: send a code.")]);
            }

            check = await accounts.CheckPasswordAsync(user.Id, request.Password!, cancellationToken);
        }
        else
        {
            check = TwoFactorCodes.IsRecoveryCode(request.Code)
                ? await accounts.RedeemRecoveryCodeAsync(user.Id, TwoFactorCodes.NormalizeRecoveryCode(request.Code!), cancellationToken)
                : await SecuritySteps.CheckSecondFactorCodeAsync(accounts, user, request.Code!, cancellationToken);
        }

        if (await SecuritySteps.CheckAsync(audit, caller, timeProvider, user.Id, check, isPassword, cancellationToken) is { } failure)
        {
            return AuthResult<CurrentUserDto>.Fail(failure, check.LockoutEnd);
        }

        await accounts.DisableTwoFactorAsync(user.Id, cancellationToken);
        var ended = await SecuritySteps.EndOtherSessionsAsync(refreshTokens, sessions, caller, user.Id, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        await SecuritySteps.AuditAsync(audit, caller, AuditActions.TwoFactorDisabled, user.Id,
            new(StringComparer.Ordinal) { ["method"] = isPassword ? "password" : "code", ["otherSessionsEnded"] = ended }, cancellationToken);

        var updated = await accounts.FindByIdAsync(user.Id, cancellationToken) ?? user with { TwoFactorEnabled = false };
        return AuthResult<CurrentUserDto>.Ok(
            CurrentUserDto.From(updated, limits, snapFridge, shoppingBasket, await features.SmartBasketForAsync(updated, cancellationToken), await features.NutritionForAsync(updated, cancellationToken)));
    }
}

/// <summary>
/// Use case: replace the recovery codes (the old ones stop working) after a current authenticator code. 2FA must be on
/// (409 <c>two-factor-not-enabled</c>). Admins too. Audits <c>auth.recovery-codes-generated</c>.
/// </summary>
public sealed class RegenerateRecoveryCodesHandler(
    IUserAccounts accounts,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AuthResult<RecoveryCodesResponse>> HandleAsync(TotpCodeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await SecuritySteps.CallerAsync(accounts, caller, cancellationToken);
        if (!user.TwoFactorEnabled)
        {
            throw new StateConflictException(AccountProblemCodes.TwoFactorNotEnabled, "Two-factor authentication is off.");
        }

        var check = await SecuritySteps.CheckSecondFactorCodeAsync(accounts, user, request.Code, cancellationToken);
        if (await SecuritySteps.CheckAsync(audit, caller, timeProvider, user.Id, check, isPassword: false, cancellationToken) is { } failure)
        {
            return AuthResult<RecoveryCodesResponse>.Fail(failure, check.LockoutEnd);
        }

        var codes = await accounts.GenerateRecoveryCodesAsync(user.Id, TwoFactorCodes.RecoveryCodeCount, cancellationToken);
        await SecuritySteps.AuditAsync(audit, caller, AuditActions.RecoveryCodesGenerated, user.Id,
            new(StringComparer.Ordinal) { ["count"] = codes.Count }, cancellationToken);
        return AuthResult<RecoveryCodesResponse>.Ok(new RecoveryCodesResponse(codes));
    }
}

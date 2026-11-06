using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Admin.Users;

namespace FridgeFork.Application.Users.Auth;

/// <summary>A new password from a reset link (<c>POST /api/v1/auth/password/reset</c>).</summary>
/// <param name="UserId">The link's <c>uid</c>.</param>
/// <param name="Token">The link's <c>token</c>, as it is (base64url).</param>
/// <param name="NewPassword">The new password: 10–128 characters, checked against the password policy. Never logged.</param>
public sealed record ResetPasswordRequest(Guid UserId, string Token, string NewPassword)
{
    /// <summary>Keeps the token and the password out of logs and debugger views.</summary>
    public override string ToString() => "ResetPasswordRequest { }";
}

/// <summary>Rules for <see cref="ResetPasswordRequest"/>. Identity's password validators run again when the password is set.</summary>
public sealed class ResetPasswordRequestValidator : AbstractValidator<ResetPasswordRequest>
{
    public const int MaxTokenLength = 1024;

    public ResetPasswordRequestValidator()
    {
        RuleFor(r => r.UserId).NotEmpty();
        RuleFor(r => r.Token).NotEmpty().MaximumLength(MaxTokenLength);
        RuleFor(r => r.NewPassword).NotEmpty()
            .MinimumLength(CreateUserRequestValidator.MinPasswordLength)
            .MaximumLength(CreateUserRequestValidator.MaxPasswordLength);
    }
}

/// <summary>
/// Use case: set a new password with a reset link.
/// <list type="bullet">
/// <item>Unknown account, disabled account, or a malformed, expired (1 hour) or used token:
/// <see cref="AuthFailure.InvalidToken"/> (400 <c>invalid-token</c>).</item>
/// <item>A password the policy rejects: 400 <c>validation</c> on <c>newPassword</c>; the token stays usable.</item>
/// <item>On success the password and security stamp change, any lockout is cleared, every session of the account ends
/// (refresh tokens revoked, access tokens rejected at once) and <c>auth.password-changed</c> is audited (never the token
/// or password). Two-factor stays on: admins still sign in with a TOTP code.</item>
/// </list>
/// Returns null on success, else the failure.
/// </summary>
public sealed class ResetPasswordHandler(
    IUserAccounts accounts,
    IPasswordResets resets,
    IRefreshTokenStore refreshTokens,
    ISessionActivity sessions,
    IAuditLogWriter audit,
    ICurrentUser caller,
    AuthSettings settings,
    TimeProvider timeProvider)
{
    public async Task<AuthFailure?> HandleAsync(ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = timeProvider.GetUtcNow();

        var user = await accounts.FindByIdAsync(request.UserId, cancellationToken);
        // A failed-login throttle (at most MaxLockoutDuration from now) does not block a reset (the reset clears it); a
        // longer lockout is a deliberate disable.
        if (user is null || user.LockoutEnd > now + settings.MaxLockoutDuration)
        {
            return AuthFailure.InvalidToken;
        }

        var result = await resets.ResetAsync(user.Id, request.Token, request.NewPassword, cancellationToken);
        switch (result.Status)
        {
            case PasswordResetStatus.InvalidToken:
                return AuthFailure.InvalidToken;
            case PasswordResetStatus.InvalidPassword:
                throw new ValidationException(
                    result.ErrorCodes.Select(code => new ValidationFailure("newPassword", $"The password does not meet the password rules ({code}).")));
        }

        var families = await refreshTokens.RevokeAllForUserAsync(user.Id, cancellationToken);
        foreach (var family in families)
        {
            sessions.End(family, now.UtcDateTime);
        }

        await audit.WriteAsync(
            new AuditEntry(
                user.Id,
                AuditActions.PasswordChanged,
                "User",
                user.Id.ToString(),
                caller.IpAddress,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["method"] = "reset-link",
                    ["sessionsEnded"] = families.Count,
                })),
            cancellationToken);

        return null;
    }
}

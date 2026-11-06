using System.Buffers.Text;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace FridgeFork.Infrastructure.Auth.Identity;

/// <summary>
/// <see cref="IPasswordResets"/> over <see cref="UserManager{TUser}"/>: Identity's password-reset token (the Data
/// Protection provider, "Default"; lifespan 1 hour, see <c>AddAuth()</c>). Identity's token is base64; the link carries
/// the same bytes as base64url, which needs no escaping. Never logs tokens or passwords.
/// </summary>
public sealed class IdentityPasswordResets(UserManager<ApplicationUser> users) : IPasswordResets
{
    public async Task<string?> CreateTokenAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return null;
        }

        var token = await users.GeneratePasswordResetTokenAsync(user);
        return Base64Url.EncodeToString(Convert.FromBase64String(token));
    }

    public async Task<PasswordResetResult> ResetAsync(Guid userId, string token, string newPassword, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null || string.IsNullOrEmpty(token) || !Base64Url.IsValid(token.AsSpan()))
        {
            return PasswordResetResult.InvalidToken;
        }

        var identityToken = Convert.ToBase64String(Base64Url.DecodeFromChars(token.AsSpan()));

        // Verifies the token (purpose, lifespan, security stamp), runs the password validators, sets the hash and updates
        // the security stamp (which also makes this token, and every other one issued before, unusable).
        var result = await users.ResetPasswordAsync(user, identityToken, newPassword);
        if (!result.Succeeded)
        {
            var codes = result.Errors.Select(e => e.Code).ToList();
            var describer = users.ErrorDescriber;
            if (codes.Contains(describer.InvalidToken().Code, StringComparer.Ordinal)
                || codes.Contains(describer.ConcurrencyFailure().Code, StringComparer.Ordinal))
            {
                return PasswordResetResult.InvalidToken;
            }

            if (codes.Count > 0 && codes.All(c => c.StartsWith("Password", StringComparison.Ordinal)))
            {
                return PasswordResetResult.InvalidPassword(codes);
            }

            throw new InvalidOperationException("Identity password reset failed: " + string.Join(", ", codes));
        }

        // The owner proved control of the mailbox: a failed-login lockout, its counter and its window are cleared.
        // (A deliberate disable never gets here: ResetPasswordHandler refuses accounts locked beyond MaxLockoutDuration.)
        if (await users.GetLockoutEndDateAsync(user) is not null)
        {
            Throw(await users.SetLockoutEndDateAsync(user, null));
        }

        Throw(await IdentityUserAccounts.ResetThrottleAsync(users, user));
        return PasswordResetResult.Succeeded;
    }

    private static void Throw(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException("Identity update failed: " + string.Join(", ", result.Errors.Select(e => e.Code)));
        }
    }
}

using System.Buffers.Text;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Auth.Identity;

/// <summary>
/// <see cref="IPasswordResets"/> over <see cref="UserManager{TUser}"/>: Identity's password-reset token (the Data
/// Protection provider, "Default"; lifespan 1 hour, see <c>AddAuth()</c>). Identity's token is base64; the link carries
/// the same bytes as base64url, which needs no escaping. The token depends on the security stamp, so it dies with every
/// change of the password or of admin rights (not with a plan change, which keeps the stamp). Never logs tokens or passwords;
/// a refused link is logged once with its reason.
/// </summary>
public sealed class IdentityPasswordResets(
    UserManager<ApplicationUser> users,
    FridgeForkDbContext db,
    IDataProtectionProvider dataProtection,
    IOptions<DataProtectionTokenProviderOptions> tokenOptions,
    ILogger<IdentityPasswordResets> logger) : IPasswordResets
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
            LinkTokenRefusals.LogResetRefused(logger, userId, user is null ? LinkTokenRefusals.UnknownUser : LinkTokenRefusals.Malformed);
            return PasswordResetResult.InvalidToken;
        }

        var identityToken = Convert.ToBase64String(Base64Url.DecodeFromChars(token.AsSpan()));
        var describer = users.ErrorDescriber;

        // Verifies the token (purpose, lifespan, security stamp), runs the password validators, sets the hash and updates
        // the security stamp (which also makes this token, and every other one issued before, unusable). A save lost to a
        // concurrent request is redone on reloaded values: a failed sign-in only changes the concurrency stamp, so a valid
        // link still works; a concurrent reset with the same link changed the security stamp, so the retry is refused.
        var result = await users.ResetPasswordAsync(user, identityToken, newPassword);
        for (var attempt = 1; IsConcurrencyFailure(result) && attempt < MaxConcurrencyRetries; attempt++)
        {
            await IdentityUserAccounts.ReloadTrackedUserAsync(db, user.Id);
            if (db.Entry(user).State == EntityState.Detached)
            {
                LinkTokenRefusals.LogResetRefused(logger, userId, LinkTokenRefusals.UnknownUser);
                return PasswordResetResult.InvalidToken;
            }

            result = await users.ResetPasswordAsync(user, identityToken, newPassword);
        }

        if (!result.Succeeded)
        {
            var codes = result.Errors.Select(e => e.Code).ToList();
            if (codes.Contains(describer.InvalidToken().Code, StringComparer.Ordinal)
                || codes.Contains(describer.ConcurrencyFailure().Code, StringComparer.Ordinal))
            {
                // A lost save had accepted the token before; the account in memory already carries the new stamp then.
                var refusal = IsConcurrencyFailure(result)
                    ? null
                    : LinkTokenRefusals.OfIdentityToken(
                        dataProtection.CreateProtector(tokenOptions.Value.Name),
                        identityToken,
                        user.Id.ToString(),
                        UserManager<ApplicationUser>.ResetPasswordTokenPurpose,
                        user.SecurityStamp,
                        tokenOptions.Value.TokenLifespan);
                LinkTokenRefusals.LogResetRefused(logger, userId, refusal ?? LinkTokenRefusals.SaveLost);
                return PasswordResetResult.InvalidToken;
            }

            if (codes.Count > 0 && codes.All(c => c.StartsWith("Password", StringComparison.Ordinal)))
            {
                return PasswordResetResult.InvalidPassword(codes);
            }

            throw new InvalidOperationException("Identity password reset failed: " + string.Join(", ", codes));
        }

        // The owner proved control of the mailbox: a failed-login lockout, its counter and its window are cleared, in one
        // atomic update that a concurrent failed sign-in can neither make fail (no 500) nor half-overwrite.
        // (A deliberate disable never gets here: ResetPasswordHandler refuses accounts locked beyond MaxLockoutDuration.)
        await IdentityUserAccounts.ClearThrottleAndLockoutAsync(db, user.Id, CancellationToken.None);
        return PasswordResetResult.Succeeded;
    }

    private const int MaxConcurrencyRetries = 5;

    private static bool IsConcurrencyFailure(IdentityResult result) =>
        !result.Succeeded && result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure));
}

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
/// <see cref="IEmailConfirmations"/> over <see cref="UserManager{TUser}"/> with <see cref="EmailConfirmationTokenProvider"/>
/// (its own Data Protection purpose and a 3-day lifespan, independent of the 1-hour password-reset tokens). The link
/// carries Identity's base64 token as base64url. Never logs tokens.
/// </summary>
public sealed class IdentityEmailConfirmations(UserManager<ApplicationUser> users, FridgeForkDbContext db) : IEmailConfirmations
{
    public async Task<string?> CreateTokenAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return null;
        }

        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        return Base64Url.EncodeToString(Convert.FromBase64String(token));
    }

    public async Task<EmailConfirmationStatus> ConfirmAsync(Guid userId, string token, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null || string.IsNullOrEmpty(token) || !Base64Url.IsValid(token.AsSpan()))
        {
            return EmailConfirmationStatus.InvalidToken;
        }

        if (user.EmailConfirmed)
        {
            return EmailConfirmationStatus.AlreadyConfirmed;
        }

        var identityToken = Convert.ToBase64String(Base64Url.DecodeFromChars(token.AsSpan()));
        var result = await users.ConfirmEmailAsync(user, identityToken);

        // A save lost to a concurrent request (e.g. a failed sign-in, which changes the concurrency stamp) is redone on
        // reloaded values, so a valid link still works; when a concurrent click confirmed first, it is already confirmed.
        for (var attempt = 1; IsConcurrencyFailure(result) && attempt < MaxConcurrencyRetries; attempt++)
        {
            await IdentityUserAccounts.ReloadTrackedUserAsync(db, user.Id);
            if (db.Entry(user).State == EntityState.Detached)
            {
                return EmailConfirmationStatus.InvalidToken;
            }

            if (user.EmailConfirmed)
            {
                return EmailConfirmationStatus.AlreadyConfirmed;
            }

            result = await users.ConfirmEmailAsync(user, identityToken);
        }

        return result.Succeeded ? EmailConfirmationStatus.Confirmed : EmailConfirmationStatus.InvalidToken;
    }

    private const int MaxConcurrencyRetries = 5;

    private static bool IsConcurrencyFailure(IdentityResult result) =>
        !result.Succeeded && result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure));
}

/// <summary>Options of <see cref="EmailConfirmationTokenProvider"/> (lifespan set by <c>AddAuth()</c>).</summary>
public sealed class EmailConfirmationTokenProviderOptions : DataProtectionTokenProviderOptions
{
    public const string ProviderName = "FridgeForkEmailConfirmation";

    public EmailConfirmationTokenProviderOptions()
    {
        Name = ProviderName;
        TokenLifespan = Application.Users.Registration.EmailConfirmationPolicy.TokenLifetime;
    }
}

/// <summary>The e-mail confirmation token provider: a Data Protection provider with its own purpose and options.</summary>
public sealed class EmailConfirmationTokenProvider(
    IDataProtectionProvider dataProtectionProvider,
    IOptions<EmailConfirmationTokenProviderOptions> options,
    ILogger<DataProtectorTokenProvider<ApplicationUser>> logger)
    : DataProtectorTokenProvider<ApplicationUser>(dataProtectionProvider, options, logger);

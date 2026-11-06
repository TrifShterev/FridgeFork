using System.Buffers.Text;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Auth.Identity;

/// <summary>
/// <see cref="IEmailConfirmations"/> over <see cref="UserManager{TUser}"/> with <see cref="EmailConfirmationTokenProvider"/>
/// (its own Data Protection purpose and a 3-day lifespan, independent of the 1-hour password-reset tokens). The link
/// carries Identity's base64 token as base64url. Never logs tokens.
/// </summary>
public sealed class IdentityEmailConfirmations(UserManager<ApplicationUser> users) : IEmailConfirmations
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

        var result = await users.ConfirmEmailAsync(user, Convert.ToBase64String(Base64Url.DecodeFromChars(token.AsSpan())));
        return result.Succeeded ? EmailConfirmationStatus.Confirmed : EmailConfirmationStatus.InvalidToken;
    }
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

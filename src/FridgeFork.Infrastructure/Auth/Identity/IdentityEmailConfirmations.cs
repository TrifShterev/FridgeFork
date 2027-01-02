using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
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
/// carries Identity's base64 token as base64url. Never logs tokens; a refused link is logged once with its reason.
/// </summary>
public sealed class IdentityEmailConfirmations(
    UserManager<ApplicationUser> users,
    EmailConfirmationTokenProvider tokens,
    FridgeForkDbContext db,
    ILogger<IdentityEmailConfirmations> logger) : IEmailConfirmations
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
            LinkTokenRefusals.LogConfirmationRefused(logger, userId, user is null ? LinkTokenRefusals.UnknownUser : LinkTokenRefusals.Malformed);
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
                LinkTokenRefusals.LogConfirmationRefused(logger, userId, LinkTokenRefusals.UnknownUser);
                return EmailConfirmationStatus.InvalidToken;
            }

            if (user.EmailConfirmed)
            {
                return EmailConfirmationStatus.AlreadyConfirmed;
            }

            result = await users.ConfirmEmailAsync(user, identityToken);
        }

        if (result.Succeeded)
        {
            return EmailConfirmationStatus.Confirmed;
        }

        var reason = await tokens.FindRefusalAsync(UserManager<ApplicationUser>.ConfirmEmailTokenPurpose, identityToken, users, user);
        LinkTokenRefusals.LogConfirmationRefused(logger, userId, reason ?? LinkTokenRefusals.SaveLost);
        return EmailConfirmationStatus.InvalidToken;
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

/// <summary>
/// The e-mail confirmation token provider: a Data Protection provider with its own purpose and options, and its own token.
/// Identity's token carries the security stamp, which changes with things that have nothing to do with the mailbox. This one
/// carries the creation time, the user id, the purpose and a hash over the normalized e-mail address and the password hash:
/// it dies when one of those changes, after its lifespan, and (through <c>EmailConfirmed</c>) after its first use.
/// <para>
/// Links sent before this format existed still work until they expire: a token that is not in the new format goes to Identity's
/// own check. That fallback can be removed once a release has been out for longer than the lifespan.
/// </para>
/// </summary>
public sealed class EmailConfirmationTokenProvider(
    IDataProtectionProvider dataProtectionProvider,
    IOptions<EmailConfirmationTokenProviderOptions> options,
    ILogger<DataProtectorTokenProvider<ApplicationUser>> logger,
    TimeProvider timeProvider)
    : DataProtectorTokenProvider<ApplicationUser>(dataProtectionProvider, options, logger)
{
    /// <summary>The purpose below the provider's own one, so the two formats can never be read as each other.</summary>
    private const string FormatPurpose = "email-and-password";

    public override async Task<string> GenerateAsync(string purpose, UserManager<ApplicationUser> manager, ApplicationUser user)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(user);
        using var payload = new MemoryStream();
        await using (var writer = LinkTokenRefusals.Writer(payload))
        {
            writer.Write(timeProvider.GetUtcNow().UtcTicks);
            writer.Write(await manager.GetUserIdAsync(user));
            writer.Write(purpose ?? string.Empty);
            writer.Write(StateOf(manager, user));
        }

        return Convert.ToBase64String(Protector.CreateProtector(FormatPurpose).Protect(payload.ToArray()));
    }

    public override async Task<bool> ValidateAsync(string purpose, string token, UserManager<ApplicationUser> manager, ApplicationUser user) =>
        await FindRefusalAsync(purpose, token, manager, user) is null;

    /// <summary>Why <paramref name="token"/> is refused for <paramref name="user"/> (for the log), or null when it is valid.</summary>
    internal async Task<string?> FindRefusalAsync(string purpose, string token, UserManager<ApplicationUser> manager, ApplicationUser user)
    {
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(user);
        var userId = await manager.GetUserIdAsync(user);
        byte[] payload;
        try
        {
            payload = Protector.CreateProtector(FormatPurpose).Unprotect(Convert.FromBase64String(token));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Not in the new format: an older link, or nothing we can read.
            return await base.ValidateAsync(purpose, token, manager, user)
                ? null
                : LinkTokenRefusals.OfIdentityToken(
                    Protector, token, userId, purpose, await manager.GetSecurityStampAsync(user), Options.TokenLifespan)
                    ?? LinkTokenRefusals.Unreadable(ex);
        }

        try
        {
            using var reader = LinkTokenRefusals.Reader(payload);
            if (new DateTimeOffset(reader.ReadInt64(), TimeSpan.Zero) + Options.TokenLifespan < timeProvider.GetUtcNow())
            {
                return LinkTokenRefusals.Expired;
            }

            if (!string.Equals(reader.ReadString(), userId, StringComparison.Ordinal))
            {
                return LinkTokenRefusals.AnotherUser;
            }

            if (!string.Equals(reader.ReadString(), purpose, StringComparison.Ordinal))
            {
                return LinkTokenRefusals.AnotherPurpose;
            }

            return CryptographicOperations.FixedTimeEquals(reader.ReadBytes(SHA256.HashSizeInBytes), StateOf(manager, user))
                ? null
                : LinkTokenRefusals.AccountChanged;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or FormatException)
        {
            return LinkTokenRefusals.Unreadable(ex);
        }
    }

    /// <summary>What the link depends on: the address it confirms and the password (an account without one: an empty text).</summary>
    private static byte[] StateOf(UserManager<ApplicationUser> manager, ApplicationUser user) =>
        SHA256.HashData(Encoding.UTF8.GetBytes((user.NormalizedEmail ?? manager.NormalizeEmail(user.Email)) + "\n" + user.PasswordHash));
}

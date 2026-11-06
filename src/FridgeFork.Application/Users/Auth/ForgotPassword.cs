using System.Collections.Concurrent;
using FluentValidation;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Users.Auth;

/// <summary>"Forgot password" input (<c>POST /api/v1/auth/password/forgot</c>).</summary>
/// <param name="Email">The account's e-mail. The answer is the same whether or not an account uses it.</param>
public sealed record ForgotPasswordRequest(string Email)
{
    /// <summary>Keeps the e-mail out of logs and debugger views.</summary>
    public override string ToString() => "ForgotPasswordRequest { }";
}

/// <summary>Rules for <see cref="ForgotPasswordRequest"/>: shape and size only.</summary>
public sealed class ForgotPasswordRequestValidator : AbstractValidator<ForgotPasswordRequest>
{
    public ForgotPasswordRequestValidator()
    {
        RuleFor(r => r.Email).NotEmpty().MaximumLength(LoginRequestValidator.MaxEmailLength).EmailAddress();
    }
}

/// <summary>The forgot-password use case's input: the e-mail and the language the request asked for, if any.</summary>
/// <param name="Email">The e-mail from the body (validated).</param>
/// <param name="RequestLanguage">
/// The language from <c>?lang=</c> or <c>Accept-Language</c>, or null when the request named none (the account's
/// preferred language, then Bulgarian, is used).
/// </param>
public sealed record ForgotPasswordCommand(string Email, Language? RequestLanguage)
{
    /// <summary>Keeps the e-mail out of logs and debugger views.</summary>
    public override string ToString() => $"ForgotPasswordCommand {{ RequestLanguage = {RequestLanguage} }}";
}

/// <summary>The fixed rules of the password reset.</summary>
public static class PasswordResetPolicy
{
    /// <summary>How long a reset link works: 1 hour (Identity's Data Protection token lifespan).</summary>
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(1);

    /// <summary>At most one reset e-mail per account in this interval: 2 minutes.</summary>
    public static readonly TimeSpan EmailInterval = TimeSpan.FromMinutes(2);

    /// <summary>The web app's reset page, under the language prefix: <c>{base}/{lang}/reset-password?uid=..&amp;token=..</c>.</summary>
    public const string WebPath = "reset-password";

    /// <summary>The reset link for <paramref name="baseUrl"/> (no trailing slash).</summary>
    public static Uri Link(string baseUrl, Language language, Guid userId, string urlSafeToken)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        ArgumentNullException.ThrowIfNull(urlSafeToken);
        return new Uri(
            $"{baseUrl}/{language.ToCode()}/{WebPath}?uid={userId:D}&token={Uri.EscapeDataString(urlSafeToken)}",
            UriKind.Absolute);
    }
}

/// <summary>
/// Quietly limits reset e-mails to one per account per <see cref="PasswordResetPolicy.EmailInterval"/>, so a
/// mailbox cannot be flooded through the forgot-password form. In memory, singleton: the deployment runs one replica.
/// </summary>
public sealed class PasswordResetThrottle(TimeProvider timeProvider)
{
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastSent = new();

    /// <summary>True (and the account's slot is taken) when no e-mail went to the account within the interval.</summary>
    public bool TryAcquire(Guid userId)
    {
        var now = timeProvider.GetUtcNow();
        foreach (var (id, at) in _lastSent)
        {
            if (now - at >= PasswordResetPolicy.EmailInterval)
            {
                _lastSent.TryRemove(new KeyValuePair<Guid, DateTimeOffset>(id, at));
            }
        }

        while (true)
        {
            if (_lastSent.TryAdd(userId, now))
            {
                return true;
            }

            if (!_lastSent.TryGetValue(userId, out var last))
            {
                continue;
            }

            if (now - last < PasswordResetPolicy.EmailInterval)
            {
                return false;
            }

            if (_lastSent.TryUpdate(userId, now, last))
            {
                return true;
            }
        }
    }
}

/// <summary>
/// Use case: "forgot password". Answers the same way whether or not the account exists (no account enumeration):
/// the endpoint always returns 202 and nothing here throws for an existing account. When the account exists, is not
/// disabled (locked out beyond a failed-login lockout) and got no reset e-mail in the last 2 minutes, a reset token is
/// created and the link <c>{App:PublicWebBaseUrl}/{lang}/reset-password?uid={userId}&amp;token={token}</c> is e-mailed
/// in the request's language, else the account's preferred language, else Bulgarian. A failed send is logged
/// (without recipient or token) and swallowed. Works before launch too (admins reset from the sign-in page).
/// </summary>
public sealed partial class ForgotPasswordHandler(
    IUserAccounts accounts,
    IPasswordResets resets,
    IEmailSender email,
    PasswordResetThrottle throttle,
    AppOptions app,
    AuthSettings settings,
    TimeProvider timeProvider,
    ILogger<ForgotPasswordHandler> logger)
{
    public async Task HandleAsync(ForgotPasswordCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var user = await accounts.FindByEmailAsync(command.Email.Trim(), cancellationToken);
        if (user is null)
        {
            return;
        }

        // A failed-login throttle (at most MaxLockoutDuration from now) does not block a reset (the reset clears it); a
        // longer lockout is a deliberate disable, and a disabled account gets no e-mail.
        if (user.LockoutEnd > timeProvider.GetUtcNow() + settings.MaxLockoutDuration)
        {
            return;
        }

        var baseUrl = app.NormalizedBaseUrl();
        if (baseUrl is null)
        {
            LogNoBaseUrl(logger);
            return;
        }

        if (!throttle.TryAcquire(user.Id))
        {
            return;
        }

        try
        {
            var token = await resets.CreateTokenAsync(user.Id, cancellationToken);
            if (token is null)
            {
                return;
            }

            var language = command.RequestLanguage ?? user.PreferredLanguage ?? LanguageCodes.Default;
            var link = PasswordResetPolicy.Link(baseUrl, language, user.Id, token);
            await email.SendAsync(PasswordResetEmail.Create(user.Email, language, link), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never let the outcome reach the caller: a 500 here would reveal that the account exists.
            LogSendFailed(logger, ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "App:PublicWebBaseUrl is not configured; the password-reset e-mail was not sent")]
    private static partial void LogNoBaseUrl(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The password-reset e-mail could not be sent ({ExceptionType})")]
    private static partial void LogSendFailed(ILogger logger, string exceptionType);
}

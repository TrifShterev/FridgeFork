using System.Collections.Concurrent;
using System.Globalization;
using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Domain.Common;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Users.Registration;

/// <summary>The fixed rules of e-mail confirmation.</summary>
public static class EmailConfirmationPolicy
{
    /// <summary>How long a confirmation link works: 3 days.</summary>
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromDays(3);

    /// <summary>At most one confirmation e-mail per account in this interval: 2 minutes.</summary>
    public static readonly TimeSpan EmailInterval = TimeSpan.FromMinutes(2);

    /// <summary>The web app's page, under the language prefix: <c>{base}/{lang}/confirm-email?uid=..&amp;token=..</c>.</summary>
    public const string WebPath = "confirm-email";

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
/// Quietly limits confirmation e-mails to one per account per <see cref="EmailConfirmationPolicy.EmailInterval"/>. In
/// memory, singleton: the deployment runs one replica.
/// </summary>
public sealed class EmailConfirmationThrottle(TimeProvider timeProvider)
{
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastSent = new();

    public bool TryAcquire(Guid userId)
    {
        var now = timeProvider.GetUtcNow();
        foreach (var (id, at) in _lastSent)
        {
            if (now - at >= EmailConfirmationPolicy.EmailInterval)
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

            if (now - last < EmailConfirmationPolicy.EmailInterval)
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

/// <summary>The confirmation e-mail in bg, en and fi: short, plain text, one link.</summary>
public static class EmailConfirmationEmail
{
    private sealed record Texts(string Subject, string Body);

    private static readonly Texts Bg = new(
        "Потвърдете имейла си във FridgeFork",
        """
        Здравейте,

        Благодарим, че се регистрирахте във FridgeFork! Отворете връзката, за да потвърдите имейл адреса си:

        {0}

        Връзката важи 3 дни. Ако не сте създавали профил във FridgeFork, не правете нищо.

        FridgeFork
        """);

    private static readonly Texts En = new(
        "Confirm your FridgeFork e-mail",
        """
        Hello,

        Thank you for signing up for FridgeFork! Open this link to confirm your e-mail address:

        {0}

        The link works for 3 days. If you did not create a FridgeFork account, ignore this e-mail.

        FridgeFork
        """);

    private static readonly Texts Fi = new(
        "Vahvista FridgeFork-sähköpostisi",
        """
        Hei,

        Kiitos, että rekisteröidyit FridgeForkiin! Vahvista sähköpostiosoitteesi avaamalla tämä linkki:

        {0}

        Linkki on voimassa 3 päivää. Jos et luonut FridgeFork-tiliä, voit jättää viestin huomiotta.

        FridgeFork
        """);

    public static EmailMessage Create(string to, Language language, Uri link)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(link);
        var texts = language switch
        {
            Language.En => En,
            Language.Fi => Fi,
            _ => Bg,
        };

        return new EmailMessage(to, texts.Subject, string.Format(CultureInfo.InvariantCulture, texts.Body, link.AbsoluteUri), HtmlBody: null);
    }
}

/// <summary>
/// Sends the confirmation link <c>{App:PublicWebBaseUrl}/{lang}/confirm-email?uid=..&amp;token=..</c>. Best effort: a
/// missing base URL, the per-account throttle or a failed send is logged (never the recipient or the token) and reported
/// as <c>false</c>, never thrown, so sign-up never fails because of e-mail.
/// </summary>
public sealed partial class EmailConfirmationSender(
    IEmailConfirmations confirmations,
    IEmailSender email,
    EmailConfirmationThrottle throttle,
    AppOptions app,
    ILogger<EmailConfirmationSender> logger)
{
    public async Task<bool> TrySendAsync(Guid userId, string to, Language language, CancellationToken cancellationToken)
    {
        var baseUrl = app.NormalizedBaseUrl();
        if (baseUrl is null)
        {
            LogNoBaseUrl(logger);
            return false;
        }

        if (!throttle.TryAcquire(userId))
        {
            return false;
        }

        try
        {
            var token = await confirmations.CreateTokenAsync(userId, cancellationToken);
            if (token is null)
            {
                return false;
            }

            await email.SendAsync(
                EmailConfirmationEmail.Create(to, language, EmailConfirmationPolicy.Link(baseUrl, language, userId, token)),
                cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSendFailed(logger, ex.GetType().Name);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "App:PublicWebBaseUrl is not configured; the e-mail confirmation was not sent")]
    private static partial void LogNoBaseUrl(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The e-mail confirmation could not be sent ({ExceptionType})")]
    private static partial void LogSendFailed(ILogger logger, string exceptionType);
}

/// <summary>The confirmation link's values (<c>POST /api/v1/auth/email/confirm</c>).</summary>
/// <param name="UserId">The link's <c>uid</c>.</param>
/// <param name="Token">The link's <c>token</c>, as it is.</param>
public sealed record ConfirmEmailRequest(Guid UserId, string Token)
{
    public override string ToString() => "ConfirmEmailRequest { }";
}

/// <summary>Rules for <see cref="ConfirmEmailRequest"/>.</summary>
public sealed class ConfirmEmailRequestValidator : AbstractValidator<ConfirmEmailRequest>
{
    public ConfirmEmailRequestValidator()
    {
        RuleFor(r => r.UserId).NotEmpty();
        RuleFor(r => r.Token).NotEmpty().MaximumLength(ResetPasswordRequestValidator.MaxTokenLength);
    }
}

/// <summary>
/// Use case: confirm an e-mail with the link. No sign-in needed (the link may be opened on another device). Opening a
/// link again after success is fine (no error). Invalid or expired link: <see cref="AuthFailure.InvalidToken"/>
/// (400 <c>invalid-token</c>). Audits <c>auth.email-confirmed</c>. Returns null on success.
/// </summary>
public sealed class ConfirmEmailHandler(IEmailConfirmations confirmations, IAuditLogWriter audit, ICurrentUser caller)
{
    public async Task<AuthFailure?> HandleAsync(ConfirmEmailRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var status = await confirmations.ConfirmAsync(request.UserId, request.Token, cancellationToken);
        switch (status)
        {
            case EmailConfirmationStatus.InvalidToken:
                return AuthFailure.InvalidToken;
            case EmailConfirmationStatus.Confirmed:
                await audit.WriteAsync(
                    new AuditEntry(request.UserId, AuditActions.EmailConfirmed, "User", request.UserId.ToString(), caller.IpAddress),
                    cancellationToken);
                break;
        }

        return null;
    }
}

/// <summary>
/// Use case: e-mail the confirmation link again (<c>POST /api/v1/me/email/confirm/resend</c>). The caller's own account.
/// Already confirmed: 409 <c>email-already-confirmed</c>. At most one e-mail per 2 minutes per account (extra requests
/// are accepted quietly). The e-mail's language: the request's, else the account's, else Bulgarian.
/// </summary>
public sealed class ResendEmailConfirmationHandler(IUserAccounts accounts, EmailConfirmationSender sender, ICurrentUser caller)
{
    public async Task HandleAsync(Language? requestLanguage, CancellationToken cancellationToken)
    {
        var userId = caller.RequireSignedIn();
        var user = await accounts.FindByIdAsync(userId, cancellationToken)
            ?? throw new AccessDeniedException(isAuthenticated: false);
        if (user.EmailConfirmed)
        {
            throw new StateConflictException(AccountProblemCodes.EmailAlreadyConfirmed, "The e-mail is already confirmed.");
        }

        await sender.TrySendAsync(user.Id, user.Email, requestLanguage ?? user.PreferredLanguage ?? LanguageCodes.Default, cancellationToken);
    }
}

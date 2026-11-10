using FluentValidation;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Domain.Common;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Contact;

/// <summary>What a contact-form message is about. Decides the inbox: partnerships go to the partners inbox.</summary>
public enum ContactSubject
{
    // Starts at 1, so a request without "subject" (default 0) fails validation instead of becoming a question.

    /// <summary>A question or an app issue.</summary>
    Question = 1,

    /// <summary>A suggestion or feedback.</summary>
    Suggestion = 2,

    /// <summary>Business partnership: a store or supermarket.</summary>
    Store = 3,

    /// <summary>Business partnership: a restaurant or kitchen.</summary>
    Restaurant = 4,

    /// <summary>A producer or food brand.</summary>
    Producer = 5,

    /// <summary>A technology partnership.</summary>
    Tech = 6,

    /// <summary>Anything else.</summary>
    Other = 7,
}

/// <summary>A contact-form message (<c>POST /api/v1/contact</c>).</summary>
/// <param name="Name">The visitor's name (1–100 characters, one line of plain text).</param>
/// <param name="Email">The visitor's e-mail (max 254). Replies go here: it is the message's <c>Reply-To</c>.</param>
/// <param name="Company">The company or organisation (max 100, one line), optional.</param>
/// <param name="Subject">What the message is about; partnership subjects go to the partners inbox.</param>
/// <param name="Message">The message (1–4,000 characters, plain text, line breaks allowed).</param>
/// <param name="Consent">The visitor agrees that the data is processed to answer them. Must be <c>true</c>.</param>
/// <param name="TurnstileToken">The Cloudflare Turnstile widget's token.</param>
public sealed record SendContactMessageRequest(
    string Name,
    string Email,
    string? Company,
    ContactSubject Subject,
    string Message,
    bool Consent,
    string TurnstileToken)
{
    /// <summary>Keeps the visitor's name, e-mail and message out of logs and debugger views.</summary>
    public override string ToString() => $"SendContactMessageRequest {{ Subject = {Subject} }}";
}

/// <summary>Rules for <see cref="SendContactMessageRequest"/>: the web form's limits (<c>CONTACT_LIMITS</c>), checked again.</summary>
public sealed class SendContactMessageRequestValidator : AbstractValidator<SendContactMessageRequest>
{
    public const int MaxNameLength = 100;
    public const int MaxEmailLength = 254;
    public const int MaxCompanyLength = 100;
    public const int MaxMessageLength = 4000;

    // Control characters except tab, LF and CR. The message is only ever a plain-text e-mail body (base64-encoded, so
    // nothing in it can become a header); pasted tabs and Windows line ends are fine.
    private const string MessagePattern = @"\A[^\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]*\z";

    public SendContactMessageRequestValidator()
    {
        RuleFor(r => r.Name).NotEmpty().MaximumLength(MaxNameLength).PlainTextLine();
        // The register / forgot-password rule, plus: it must parse as exactly one plain address, because it becomes the
        // Reply-To header. Stops at the first failure, so one bad value gets one message.
        RuleFor(r => r.Email)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .MaximumLength(MaxEmailLength)
            .EmailAddress()
            .PlainTextLine()
            .Must(email => ContactOptions.IsValidAddress(email?.Trim()))
            .WithErrorCode("EmailValidator")
            .WithMessage(_ => ValidatorOptions.Global.LanguageManager.GetString("EmailValidator"));
        RuleFor(r => r.Company).MaximumLength(MaxCompanyLength).PlainTextLine().When(r => r.Company is not null);
        RuleFor(r => r.Subject).IsInEnum();
        RuleFor(r => r.Message).NotEmpty().MaximumLength(MaxMessageLength).Matches(MessagePattern);
        RuleFor(r => r.Consent).Equal(true);
        RuleFor(r => r.TurnstileToken).NotEmpty().MaximumLength(LoginRequestValidator.MaxTurnstileTokenLength);
    }
}

/// <summary>The contact use case's input: the validated request and the language the visitor used the site in.</summary>
/// <param name="Request">The request body (validated).</param>
/// <param name="Language">The request language (<c>?lang=</c>, <c>Accept-Language</c>, else <c>bg</c>), shown in the e-mail.</param>
public sealed record SendContactMessageCommand(SendContactMessageRequest Request, Language Language)
{
    /// <summary>Keeps the visitor's data out of logs and debugger views.</summary>
    public override string ToString() => $"SendContactMessageCommand {{ Subject = {Request.Subject}, Language = {Language} }}";
}

/// <summary>How a contact message ended.</summary>
public enum ContactOutcome
{
    /// <summary>Handed to the mail transport.</summary>
    Sent = 0,

    /// <summary>The Turnstile bot check failed: nothing was sent (400 <c>turnstile-failed</c>).</summary>
    TurnstileFailed = 1,

    /// <summary>The mail transport failed: nothing was sent, the visitor should try again later (503 <c>email-unavailable</c>).</summary>
    SendFailed = 2,
}

/// <summary>
/// Use case: the contact form. Turnstile first; then one plain-text e-mail, sent as the site's own address with the
/// visitor in <c>Reply-To</c>, to the general inbox (questions, suggestions, other) or the partners inbox (stores,
/// restaurants, producers, technology). No copy goes to the visitor. A failed send is logged (subject and exception type
/// only, never the visitor's data) and reported as <see cref="ContactOutcome.SendFailed"/>. Works before launch too.
/// </summary>
public sealed partial class SendContactMessageHandler(
    ITurnstileVerifier turnstile,
    ICurrentUser caller,
    IEmailSender email,
    ContactOptions options,
    TimeProvider timeProvider,
    ILogger<SendContactMessageHandler> logger)
{
    public async Task<ContactOutcome> HandleAsync(SendContactMessageCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var request = command.Request;

        if (!await turnstile.VerifyAsync(request.TurnstileToken, caller.IpAddress, cancellationToken))
        {
            return ContactOutcome.TurnstileFailed;
        }

        var message = ContactEmail.Create(
            ContactEmail.InboxFor(request.Subject, options),
            request,
            command.Language,
            timeProvider.GetUtcNow());

        try
        {
            await email.SendAsync(message, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogSendFailed(logger, request.Subject, ex.GetType().Name);
            return ContactOutcome.SendFailed;
        }

        LogSent(logger, request.Subject);
        return ContactOutcome.Sent;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Contact message sent ({Subject})")]
    private static partial void LogSent(ILogger logger, ContactSubject subject);

    [LoggerMessage(Level = LogLevel.Error, Message = "The contact message could not be sent ({Subject}, {ExceptionType})")]
    private static partial void LogSendFailed(ILogger logger, ContactSubject subject, string exceptionType);
}

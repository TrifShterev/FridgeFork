namespace FridgeFork.Application.Abstractions.Email;

/// <summary>
/// Sends e-mail (password reset, account notices, contact-form messages). Implemented by application-api in
/// <c>Infrastructure/Email</c> and chosen by <c>Email:Mode</c> in <c>AddEmail()</c>: <c>Smtp</c> sends through an SMTP
/// server (production: Purelymail), <c>Pickup</c> writes one <c>.eml</c> file per message to a local folder
/// (Development), <c>None</c> logs a warning and sends nothing (the default). Singleton.
/// <para>
/// A send that fails throws. Each use case decides what the client sees: account e-mails log and swallow the failure
/// (a response never tells whether an account exists); the contact form answers 503. Implementations never log the
/// recipient, the Reply-To or the body (it can hold a token or a visitor's message).
/// </para>
/// </summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct);
}

/// <summary>One e-mail.</summary>
/// <param name="To">The recipient address (no display name; must not contain line breaks).</param>
/// <param name="Subject">The subject, one line of plain text.</param>
/// <param name="TextBody">The plain-text body.</param>
/// <param name="HtmlBody">An optional HTML alternative, or null for plain text only.</param>
/// <param name="ReplyTo">
/// An optional <c>Reply-To</c> address (no display name; must not contain line breaks), e.g. the visitor of the contact
/// form, or null for none.
/// </param>
public sealed record EmailMessage(string To, string Subject, string TextBody, string? HtmlBody, string? ReplyTo = null)
{
    /// <summary>Keeps the addresses and the body (which can hold a token) out of logs and debugger views.</summary>
    public override string ToString() => "EmailMessage { }";
}

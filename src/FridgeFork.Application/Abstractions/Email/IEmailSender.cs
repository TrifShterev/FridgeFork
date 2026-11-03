namespace FridgeFork.Application.Abstractions.Email;

/// <summary>
/// Sends transactional e-mail (password reset, later account notices). Implemented by application-api in
/// <c>Infrastructure/Email</c> and chosen by <c>Email:Mode</c> in <c>AddEmail()</c>: <c>Pickup</c> writes one
/// <c>.eml</c> file per message to a local folder (Development), <c>None</c> logs a warning and sends nothing (the
/// default until the production provider is chosen). Singleton.
/// <para>
/// Callers must not let a failure reach the client: a send that throws is logged and swallowed by the use case, so a
/// response never tells whether an account exists. Implementations never log the recipient or the body (it can hold
/// a token).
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
public sealed record EmailMessage(string To, string Subject, string TextBody, string? HtmlBody)
{
    /// <summary>Keeps the recipient and the body (which can hold a token) out of logs and debugger views.</summary>
    public override string ToString() => "EmailMessage { }";
}

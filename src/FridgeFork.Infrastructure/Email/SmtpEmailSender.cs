using FridgeFork.Application.Abstractions.Email;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace FridgeFork.Infrastructure.Email;

/// <summary>
/// Production transport (<c>Email:Mode=Smtp</c>): sends each message through the configured SMTP server (Purelymail) with
/// MailKit. A new connection per message (connect, authenticate, send, disconnect): the volume is low and a pooled
/// connection would only go stale. The whole exchange is bounded by <see cref="SmtpOptions.TimeoutSeconds"/>; a timeout
/// surfaces as <see cref="TimeoutException"/>. Failures are logged without the recipient, the Reply-To or the body (only
/// the exception type and SMTP status) and rethrown, so the use case decides what the client sees.
/// </summary>
public sealed partial class SmtpEmailSender(
    string from,
    SmtpOptions options,
    ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        var mime = Build(message, from);

        var timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        try
        {
            using var client = new SmtpClient { Timeout = (int)timeout.TotalMilliseconds };
            await client.ConnectAsync(options.Host, options.Port, ToMailKit(options.Security), deadline.Token);
            // AddEmail() refuses to start in Smtp mode without both.
            await client.AuthenticateAsync(options.UserName ?? string.Empty, options.Password ?? string.Empty, deadline.Token);
            await client.SendAsync(mime, deadline.Token);
            await client.DisconnectAsync(quit: true, deadline.Token);
            LogSent(logger);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            LogFailed(logger, nameof(TimeoutException), null, null);
            throw new TimeoutException($"The SMTP exchange did not finish within {options.TimeoutSeconds} s.");
        }
        catch (SmtpCommandException ex)
        {
            LogFailed(logger, ex.GetType().Name, ex.ErrorCode.ToString(), (int)ex.StatusCode);
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogFailed(logger, ex.GetType().Name, null, null);
            throw;
        }
    }

    /// <summary>
    /// The MIME message: <c>From</c> (options), <c>To</c>, optional <c>Reply-To</c>, <c>Subject</c>, and a text body (plus
    /// the HTML alternative as <c>multipart/alternative</c> when given). Header values with CR or LF are rejected.
    /// </summary>
    public static MimeMessage Build(EmailMessage message, string from)
    {
        ArgumentNullException.ThrowIfNull(message);
        MimeMessageWriter.RequireSingleLine(from, nameof(from));
        MimeMessageWriter.RequireSingleLine(message.To, nameof(message.To));
        MimeMessageWriter.RequireSingleLine(message.Subject, nameof(message.Subject));
        if (message.ReplyTo is not null)
        {
            MimeMessageWriter.RequireSingleLine(message.ReplyTo, nameof(message.ReplyTo));
        }

        var mime = new MimeMessage();
        mime.From.Add(MailboxAddress.Parse(from));
        mime.To.Add(MailboxAddress.Parse(message.To));
        if (message.ReplyTo is not null)
        {
            mime.ReplyTo.Add(MailboxAddress.Parse(message.ReplyTo));
        }

        mime.Subject = message.Subject;
        var body = new BodyBuilder { TextBody = message.TextBody };
        if (message.HtmlBody is not null)
        {
            body.HtmlBody = message.HtmlBody;
        }

        mime.Body = body.ToMessageBody();
        return mime;
    }

    private static SecureSocketOptions ToMailKit(SmtpSecurity security) => security switch
    {
        SmtpSecurity.StartTls => SecureSocketOptions.StartTls,
        _ => SecureSocketOptions.SslOnConnect,
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "E-mail sent over SMTP")]
    private static partial void LogSent(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "SMTP send failed ({ExceptionType}, SMTP error {SmtpError}, status {SmtpStatus})")]
    private static partial void LogFailed(ILogger logger, string exceptionType, string? smtpError, int? smtpStatus);
}

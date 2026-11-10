using FridgeFork.Application.Abstractions.Email;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Infrastructure.Email;

/// <summary>
/// Development transport: writes each message as one <c>.eml</c> file (RFC 5322 / MIME, UTF-8 parts) to the pickup
/// folder, where any mail client opens it. The file is written under a temporary name and then renamed, so a watcher
/// never sees half a message. Logs the file name only (never the recipient or body).
/// </summary>
public sealed partial class PickupFolderEmailSender(
    string directory,
    string from,
    TimeProvider timeProvider,
    ILogger<PickupFolderEmailSender> logger) : IEmailSender
{
    /// <summary>The resolved pickup folder.</summary>
    public string Directory { get; } = directory;

    public async Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);

        var now = timeProvider.GetUtcNow();
        var content = MimeMessageWriter.Write(message, from, now);

        System.IO.Directory.CreateDirectory(Directory);
        var name = $"{now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.eml";
        var path = Path.Combine(Directory, name);
        var temporary = path + ".tmp";
        await File.WriteAllTextAsync(temporary, content, MimeMessageWriter.FileEncoding, ct);
        File.Move(temporary, path);

        LogWritten(logger, name);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "E-mail written to the pickup folder as {FileName}")]
    private static partial void LogWritten(ILogger logger, string fileName);
}

/// <summary>
/// The fail-safe transport (<c>Email:Mode=None</c>, the default when no transport is configured): sends nothing and logs a
/// warning, never the recipient or body. Never throws, so callers answer exactly as if the message had been sent.
/// </summary>
public sealed partial class NullEmailSender(ILogger<NullEmailSender> logger) : IEmailSender
{
    public Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        LogDropped(logger);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "E-mail is turned off (Email:Mode=None); a message was not sent")]
    private static partial void LogDropped(ILogger logger);
}

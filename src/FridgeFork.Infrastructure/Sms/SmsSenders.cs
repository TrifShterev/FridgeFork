using System.Text;
using FridgeFork.Application.Abstractions.Notifications;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Infrastructure.Sms;

/// <summary>
/// Development transport: writes each text message as one UTF-8 <c>.txt</c> file (a <c>To:</c> line, a blank line, the
/// text) to the folder (default <c>.local/sms/</c>). Written under a temporary name and then renamed, so a watcher never
/// sees half a message. Logs the file name only (never the number or the text).
/// </summary>
public sealed partial class FileSmsSender(
    string directory,
    TimeProvider timeProvider,
    ILogger<FileSmsSender> logger) : ISmsSender
{
    private static readonly UTF8Encoding FileEncoding = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>The resolved folder.</summary>
    public string Directory { get; } = directory;

    public async Task SendAsync(string phoneE164, string message, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phoneE164);
        ArgumentNullException.ThrowIfNull(message);
        if (phoneE164.AsSpan().IndexOfAny('\r', '\n') >= 0)
        {
            throw new ArgumentException("The phone number must be one line.", nameof(phoneE164));
        }

        var now = timeProvider.GetUtcNow();
        System.IO.Directory.CreateDirectory(Directory);
        var name = $"{now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.txt";
        var path = Path.Combine(Directory, name);
        var temporary = path + ".tmp";
        await File.WriteAllTextAsync(temporary, $"To: {phoneE164}\nDate: {now:O}\n\n{message}\n", FileEncoding, ct);
        File.Move(temporary, path);

        LogWritten(logger, name);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "SMS written to the dev folder as {FileName}")]
    private static partial void LogWritten(ILogger logger, string fileName);
}

/// <summary>
/// The fail-safe transport (<c>Sms:Mode=None</c>, the default until a provider is chosen): sends nothing and logs a
/// warning, never the number or the text. Never throws.
/// </summary>
public sealed partial class NullSmsSender(ILogger<NullSmsSender> logger) : ISmsSender
{
    public Task SendAsync(string phoneE164, string message, CancellationToken ct)
    {
        LogDropped(logger);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "SMS is turned off (Sms:Mode=None); a message was not sent")]
    private static partial void LogDropped(ILogger logger);
}

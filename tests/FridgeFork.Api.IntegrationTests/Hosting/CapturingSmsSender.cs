using System.Text.RegularExpressions;
using FridgeFork.Application.Abstractions.Notifications;

namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary>One text message the API tried to send.</summary>
/// <param name="To">The phone number (+ and digits).</param>
/// <param name="Message">The text.</param>
public sealed record SentSms(string To, string Message);

/// <summary>
/// The test host's <see cref="ISmsSender"/>: keeps every text in memory so a test can read the code and count sends.
/// Nothing leaves the process (no provider, no <c>.local/sms</c> files).
/// </summary>
public sealed partial class CapturingSmsSender : ISmsSender
{
    private readonly Lock _gate = new();
    private readonly List<SentSms> _sent = [];

    [GeneratedRegex(@"(?<!\d)\d{6}(?!\d)")]
    private static partial Regex SixDigits();

    /// <summary>A snapshot of every text sent so far, oldest first.</summary>
    public IReadOnlyList<SentSms> Sent
    {
        get
        {
            lock (_gate)
            {
                return [.. _sent];
            }
        }
    }

    /// <summary>The 6-digit code in the newest text.</summary>
    public string LastCode()
    {
        var last = Sent.LastOrDefault() ?? throw new InvalidOperationException("No SMS was sent.");
        return SixDigits().Match(last.Message) is { Success: true } match
            ? match.Value
            : throw new InvalidOperationException("The newest SMS holds no 6-digit code.");
    }

    public Task SendAsync(string phoneE164, string message, CancellationToken ct)
    {
        lock (_gate)
        {
            _sent.Add(new SentSms(phoneE164, message));
        }

        return Task.CompletedTask;
    }
}

using FridgeFork.Application.Abstractions.Email;

namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary>
/// The test host's <see cref="IEmailSender"/>: keeps every message in memory so a test can assert who was mailed and
/// what the message said, without a pickup folder. Registered by <see cref="DbApiFactory"/>.
/// </summary>
public sealed class CapturingEmailSender : IEmailSender
{
    private readonly Lock _gate = new();
    private readonly List<EmailMessage> _sent = [];

    /// <summary>A snapshot of every message sent so far, oldest first.</summary>
    public IReadOnlyList<EmailMessage> Sent
    {
        get
        {
            lock (_gate)
            {
                return [.. _sent];
            }
        }
    }

    /// <summary>True makes <see cref="SendAsync"/> throw, to prove a failed send never fails the request.</summary>
    public bool Fail { get; set; }

    public Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        if (Fail)
        {
            throw new InvalidOperationException("The mail transport is down.");
        }

        lock (_gate)
        {
            _sent.Add(message);
        }

        return Task.CompletedTask;
    }
}

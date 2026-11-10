namespace FridgeFork.Application.Abstractions.Notifications;

/// <summary>
/// Sends a text message (SMS 2FA codes). Implemented by application-api in <c>Infrastructure/Sms</c> and chosen by
/// <c>Sms:Mode</c> in <c>AddSms()</c>: <c>File</c> writes one text file per message to <c>.local/sms/</c> (Development),
/// <c>None</c> logs a warning and sends nothing (the default until a provider is chosen). Singleton.
/// <para>
/// Implementations never log the phone number or the message (it holds a one-time code).
/// </para>
/// </summary>
public interface ISmsSender
{
    /// <summary>Sends <paramref name="message"/> (plain text, one SMS) to <paramref name="phoneE164"/> (<c>+</c> and digits).</summary>
    Task SendAsync(string phoneE164, string message, CancellationToken ct);
}

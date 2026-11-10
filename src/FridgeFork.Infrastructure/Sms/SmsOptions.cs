namespace FridgeFork.Infrastructure.Sms;

/// <summary>The <c>Sms</c> configuration section.</summary>
public sealed class SmsOptions
{
    public const string SectionName = "Sms";

    /// <summary>
    /// How text messages leave the app: <c>None</c> (the default: a warning is logged and nothing is sent) or <c>File</c>
    /// (Development: one <c>.txt</c> file per message in <see cref="Directory"/>). No real provider yet.
    /// </summary>
    public SmsMode Mode { get; set; } = SmsMode.None;

    /// <summary>
    /// The folder for <c>File</c>. Default <c>&lt;repo root&gt;/.local/sms</c> (the folder holding <c>FridgeFork.sln</c>
    /// above the content root, else the content root); a relative path is resolved against the same root. Created when
    /// missing. <c>.local/</c> is git-ignored.
    /// </summary>
    public string? Directory { get; set; }
}

/// <summary>SMS transport.</summary>
public enum SmsMode
{
    /// <summary>Send nothing; log a warning per dropped message (no number, no text).</summary>
    None = 0,

    /// <summary>Write each message as a <c>.txt</c> file to the folder.</summary>
    File = 1,
}

namespace FridgeFork.Infrastructure.Email;

/// <summary>The <c>Email</c> configuration section.</summary>
public sealed class EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>
    /// How e-mail leaves the app: <c>None</c> (the default: a warning is logged and nothing is sent) or <c>Pickup</c>
    /// (Development: one <c>.eml</c> file per message in <see cref="PickupDirectory"/>). The production provider is a
    /// Phase 3 decision.
    /// </summary>
    public EmailMode Mode { get; set; } = EmailMode.None;

    /// <summary>
    /// The pickup folder for <c>Pickup</c>. Default <c>&lt;repo root&gt;/.local/mail</c> (the folder holding
    /// <c>FridgeFork.sln</c> above the content root, else the content root); a relative path is resolved against the same
    /// root. Created when missing. <c>.local/</c> is git-ignored.
    /// </summary>
    public string? PickupDirectory { get; set; }

    /// <summary>The <c>From</c> header: an address, optionally with a display name (<c>Name &lt;address&gt;</c>).</summary>
    public string From { get; set; } = "FridgeFork <no-reply@fridgefork.app>";
}

/// <summary>E-mail transport.</summary>
public enum EmailMode
{
    /// <summary>Send nothing; log a warning per dropped message (no recipient, no body).</summary>
    None = 0,

    /// <summary>Write each message as an <c>.eml</c> file to the pickup folder.</summary>
    Pickup = 1,
}

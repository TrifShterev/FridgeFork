namespace FridgeFork.Infrastructure.Email;

/// <summary>
/// The <c>Email</c> configuration section.
/// <para>
/// Production sends through Purelymail SMTP as <c>info@fridgefork.com</c>. The password is never in the repo:
/// locally use user-secrets (<c>dotnet user-secrets set "Email:Mode" "Smtp"</c>, <c>"Email:Smtp:UserName"
/// "info@fridgefork.com"</c>, <c>"Email:Smtp:Password" "..."</c> in <c>src/FridgeFork.Api</c>); deployed environments use
/// environment variables / Container Apps secrets (<c>Email__Mode=Smtp</c>, <c>Email__Smtp__UserName</c>,
/// <c>Email__Smtp__Password</c>).
/// </para>
/// </summary>
public sealed class EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>
    /// How e-mail leaves the app: <c>None</c> (the default: a warning is logged and nothing is sent), <c>Pickup</c>
    /// (Development: one <c>.eml</c> file per message in <see cref="PickupDirectory"/>) or <c>Smtp</c> (production:
    /// Purelymail SMTP, see <see cref="Smtp"/>).
    /// </summary>
    public EmailMode Mode { get; set; } = EmailMode.None;

    /// <summary>
    /// The pickup folder for <c>Pickup</c>. Default <c>&lt;repo root&gt;/.local/mail</c> (the folder holding
    /// <c>FridgeFork.sln</c> above the content root, else the content root); a relative path is resolved against the same
    /// root. Created when missing. <c>.local/</c> is git-ignored.
    /// </summary>
    public string? PickupDirectory { get; set; }

    /// <summary>
    /// The <c>From</c> header: an address, optionally with a display name (<c>Name &lt;address&gt;</c>). With Purelymail it
    /// must be an address the SMTP account may send as (<c>FridgeFork &lt;info@fridgefork.com&gt;</c>).
    /// </summary>
    public string From { get; set; } = "FridgeFork <info@fridgefork.com>";

    /// <summary>The SMTP server and account for <c>Smtp</c>. Host, user name and password are required in that mode.</summary>
    public SmtpOptions Smtp { get; set; } = new();
}

/// <summary>The <c>Email:Smtp</c> section: the SMTP server and its account (Purelymail by default).</summary>
public sealed class SmtpOptions
{
    /// <summary>The server. Default <c>smtp.purelymail.com</c>.</summary>
    public string Host { get; set; } = "smtp.purelymail.com";

    /// <summary>The port. Default 465 (implicit TLS); use 587 with <see cref="SmtpSecurity.StartTls"/>.</summary>
    public int Port { get; set; } = 465;

    /// <summary>How the connection is secured. Default <see cref="SmtpSecurity.SslOnConnect"/>.</summary>
    public SmtpSecurity Security { get; set; } = SmtpSecurity.SslOnConnect;

    /// <summary>The SMTP login (<c>info@fridgefork.com</c>). Set with user-secrets or <c>Email__Smtp__UserName</c>.</summary>
    public string? UserName { get; set; }

    /// <summary>The SMTP password. Never in the repo: user-secrets locally, <c>Email__Smtp__Password</c> when deployed.</summary>
    public string? Password { get; set; }

    /// <summary>Bound on the whole SMTP exchange (connect, authenticate, send), in seconds. Default 15.</summary>
    public int TimeoutSeconds { get; set; } = 15;

    /// <summary>Keeps the password out of logs and debugger views.</summary>
    public override string ToString() => $"SmtpOptions {{ Host = {Host}, Port = {Port}, Security = {Security} }}";
}

/// <summary>E-mail transport.</summary>
public enum EmailMode
{
    /// <summary>Send nothing; log a warning per dropped message (no recipient, no body).</summary>
    None = 0,

    /// <summary>Write each message as an <c>.eml</c> file to the pickup folder.</summary>
    Pickup = 1,

    /// <summary>Send through the SMTP server of <see cref="EmailOptions.Smtp"/> (production: Purelymail).</summary>
    Smtp = 2,
}

/// <summary>How the SMTP connection is secured.</summary>
public enum SmtpSecurity
{
    /// <summary>TLS from the first byte (port 465).</summary>
    SslOnConnect = 0,

    /// <summary>Plain connect, then a mandatory <c>STARTTLS</c> upgrade (port 587).</summary>
    StartTls = 1,
}

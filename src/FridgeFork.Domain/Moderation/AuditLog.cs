namespace FridgeFork.Domain.Moderation;

/// <summary>
/// Append-only record of every admin action, login, password and role change.
/// It keeps no foreign keys, so rows outlive deleted users and recipes.
/// </summary>
public class AuditLog
{
    /// <summary>Database identity (bigint): rows are only ever appended.</summary>
    public long Id { get; set; }

    /// <summary>The user who acted, or null for anonymous events (a failed login for an unknown name).</summary>
    public Guid? ActorId { get; set; }

    /// <summary>A stable action code, e.g. "auth.login", "translations.approve".</summary>
    public required string Action { get; set; }

    public string? TargetType { get; set; }

    public string? TargetId { get; set; }

    /// <summary>The caller's IP address (IPv4 or IPv6 text).</summary>
    public string? Ip { get; set; }

    public DateTime At { get; set; }

    /// <summary>Optional structured details as JSON. Never passwords, tokens or emails.</summary>
    public string? DetailsJson { get; set; }
}

using FridgeFork.Domain.Common;
using Microsoft.AspNetCore.Identity;

namespace FridgeFork.Infrastructure.Persistence;

/// <summary>
/// The Identity user. Identity stays out of Domain: domain entities hold only a <c>UserId</c>.
/// Roles ("User", "Pro", "Admin", "SuperAdmin") are Identity roles; see <see cref="Roles"/>.
/// </summary>
public class ApplicationUser : IdentityUser<Guid>
{
    public string? DisplayName { get; set; }

    /// <summary>The remembered UI language; null until the user picks one.</summary>
    public Language? PreferredLanguage { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// When Pro access ends (UTC). Applies only to Pro accounts; null means no expiry (Pro granted by hand).
    /// A payment provider sets it later.
    /// </summary>
    public DateTime? ProExpiresAt { get; set; }

    /// <summary>E-mail me when someone replies to my comment or comments on my recipe. On by default.</summary>
    public bool CommentEmails { get; set; } = true;

    /// <summary>
    /// When the current 24-hour failed-sign-in window started (UTC). Null, or a zeroed AccessFailedCount,
    /// means no window is open.
    /// </summary>
    public DateTime? FailedLoginWindowStartedAt { get; set; }
}

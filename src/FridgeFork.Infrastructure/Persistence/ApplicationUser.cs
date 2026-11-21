using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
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

    /// <summary>Optional street address. The phone number is Identity's <c>PhoneNumber</c>.</summary>
    public string? AddressLine { get; set; }

    public string? City { get; set; }

    public string? PostCode { get; set; }

    /// <summary>ISO 3166-1 alpha-2 country code (upper case), for example <c>BG</c>.</summary>
    public string? CountryCode { get; set; }

    /// <summary>
    /// The second-factor method. Null means not set; users who had 2FA before this column existed were backfilled
    /// to Authenticator.
    /// </summary>
    public TwoFactorMethod? TwoFactorMethod { get; set; }

    public AvatarKind AvatarKind { get; set; } = AvatarKind.None;

    /// <summary>The preset id when <see cref="AvatarKind"/> is Preset.</summary>
    public string? AvatarPresetId { get; set; }

    /// <summary>The storage key of the processed image when <see cref="AvatarKind"/> is Upload.</summary>
    public string? AvatarImageKey { get; set; }

    /// <summary>The Pro plan the user asked for; None when there is no pending request.</summary>
    public RequestedPlan RequestedPlan { get; set; } = RequestedPlan.None;

    /// <summary>When the Pro plan was requested (UTC); null when there is no pending request.</summary>
    public DateTime? PlanRequestedAt { get; set; }

    /// <summary>When an admin soft-deleted the account (UTC); null for a live account.</summary>
    public DateTime? DeletedAt { get; set; }

    /// <summary>The admin who soft-deleted the account.</summary>
    public Guid? DeletedBy { get; set; }

    /// <summary>The plan (role name) the saved items were last synced to; null until the first sync.</summary>
    public string? SavedItemsPlan { get; set; }

    /// <summary>The organization (company) the account belongs to; null for ordinary accounts.</summary>
    public Guid? OrganizationId { get; set; }
}

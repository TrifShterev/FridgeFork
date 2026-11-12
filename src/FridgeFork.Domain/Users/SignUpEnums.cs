namespace FridgeFork.Domain.Users;

/// <summary>Where a user's avatar comes from.</summary>
public enum AvatarKind
{
    /// <summary>No avatar chosen: the UI shows the user's initial.</summary>
    None = 0,

    /// <summary>One of the built-in preset avatars (see <c>AvatarPresetId</c>).</summary>
    Preset = 1,

    /// <summary>An uploaded photo (see <c>AvatarImageKey</c>).</summary>
    Upload = 2,
}

/// <summary>
/// The Pro plan a user asked for at sign-up (or later). Pro is not activated by this; a SuperAdmin or a payment
/// provider does that and clears the request.
/// </summary>
public enum RequestedPlan
{
    None = 0,
    ProMonthly = 1,
    ProYearly = 2,
    PremiumMonthly = 3,
    PremiumYearly = 4,
}

/// <summary>The agreements a user accepts at sign-up. Each is recorded separately, with the document version.</summary>
public enum ConsentKind
{
    Terms = 0,
    Conduct = 1,
    ContentLicence = 2,
    Privacy = 3,
}

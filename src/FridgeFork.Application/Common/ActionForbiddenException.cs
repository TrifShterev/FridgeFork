using FridgeFork.Application.Abstractions.Storage;

namespace FridgeFork.Application.Common;

/// <summary>
/// The signed-in caller may not do this <i>now</i>, for a reason the client can act on (confirm the e-mail, sign in
/// again, ...). <see cref="Code"/> is a stable kebab-case reason, sent as the Problem Details <c>code</c> extension.
/// Maps to <b>403 Forbidden</b>.
/// </summary>
public sealed class ActionForbiddenException : Exception
{
    public ActionForbiddenException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    public ActionForbiddenException()
        : this("forbidden", "The caller may not do this.")
    {
    }

    public ActionForbiddenException(string message)
        : this("forbidden", message)
    {
    }

    public ActionForbiddenException(string message, Exception innerException)
        : base(message, innerException)
    {
        Code = "forbidden";
    }

    public string Code { get; } = "forbidden";
}

/// <summary>Stable <c>code</c> values of <see cref="ActionForbiddenException"/>.</summary>
public static class ForbiddenCodes
{
    /// <summary>The account's e-mail is not confirmed yet (writing recipes, connecting a sign-in provider).</summary>
    public const string EmailNotConfirmed = "email-not-confirmed";

    /// <summary>Admin and SuperAdmin accounts must keep 2FA on.</summary>
    public const string TwoFactorRequiredForRole = "two-factor-required-for-role";

    /// <summary>Admin and SuperAdmin accounts use an authenticator app: SMS 2FA is for User and Pro accounts only.</summary>
    public const string TwoFactorSmsNotAllowedForRole = "two-factor-sms-not-allowed-for-role";

    /// <summary>An account without a password must sign in again (a fresh session) before this change.</summary>
    public const string ReauthenticationRequired = "reauthentication-required";

    /// <summary>Admin and SuperAdmin accounts never sign in with an external provider, so they cannot connect one.</summary>
    public const string ExternalLoginNotAllowedForRole = "external-login-not-allowed-for-role";

    /// <summary>A Pro request makes no sense for this account (Admin and above already have every Pro feature).</summary>
    public const string PlanNotApplicable = "plan-not-applicable";

    /// <summary>The feature needs a higher plan (SnapMyFridge: Pro or Premium).</summary>
    public const string FeatureRequiresPro = "feature-requires-pro";

    /// <summary>The feature is switched off in configuration (e.g. <c>SnapFridge:Enabled</c> = false).</summary>
    public const string FeatureDisabled = "feature-disabled";

    /// <summary>
    /// The caller's plan includes the feature, but a beta holds it back for now (SnapMyFridge with <c>SnapFridge:MinLevel</c>
    /// above Pro). Not an upsell: the caller already pays.
    /// </summary>
    public const string FeatureInBeta = "feature-in-beta";

    /// <summary>
    /// Changed legal documents are waiting to be accepted (<c>pendingLegal</c> on <c>GET /me</c>): every write under
    /// <c>/me</c> and <c>/admin</c> is refused until <c>POST /me/legal-acceptance</c>.
    /// </summary>
    public const string LegalAcceptanceRequired = "legal-acceptance-required";

    /// <summary>
    /// Admin and SuperAdmin accounts cannot delete themselves (<c>DELETE /me</c>): a SuperAdmin manages Admin accounts, and
    /// the SuperAdmin account is managed by the importer.
    /// </summary>
    public const string AccountNotDeletable = "account-not-deletable";

    /// <summary>
    /// The account belongs to a company, whose company admin manages its plan: <c>PUT /me/plan</c> and
    /// <c>POST /me/plan-request</c> are refused.
    /// </summary>
    public const string PlanManagedByCompany = "plan-managed-by-company";
}

/// <summary>
/// An uploaded image was refused. Maps to <b>413</b> (<see cref="ImageRejection.TooLarge"/>), <b>400</b>
/// (<see cref="ImageRejection.Empty"/>) or <b>415</b> (anything else), with a <c>code</c> extension.
/// </summary>
public sealed class ImageRejectedException : Exception
{
    public ImageRejectedException(ImageRejection rejection)
        : base($"The image was refused ({rejection}).")
    {
        Rejection = rejection;
    }

    public ImageRejectedException()
        : this(ImageRejection.Invalid)
    {
    }

    public ImageRejectedException(string message)
        : base(message)
    {
        Rejection = ImageRejection.Invalid;
    }

    public ImageRejectedException(string message, Exception innerException)
        : base(message, innerException)
    {
        Rejection = ImageRejection.Invalid;
    }

    public ImageRejection Rejection { get; }

    /// <summary>
    /// True when an <see cref="ImageRejection.Invalid"/> image (signature fine, but unreadable or over the pixel cap) answers
    /// <b>400</b> <c>invalid-image</c> instead of 415 (SnapMyFridge). False for the avatar, which keeps 415.
    /// </summary>
    public bool InvalidIsBadRequest { get; init; }

    /// <summary>The <c>code</c> extension: <c>image-too-large</c>, <c>image-empty</c>, <c>unsupported-image</c> or <c>invalid-image</c>.</summary>
    public string Code => Rejection switch
    {
        ImageRejection.TooLarge => "image-too-large",
        ImageRejection.Empty => "image-empty",
        ImageRejection.UnsupportedType => "unsupported-image",
        _ => "invalid-image",
    };
}

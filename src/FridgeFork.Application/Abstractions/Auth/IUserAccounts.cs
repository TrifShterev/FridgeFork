namespace FridgeFork.Application.Abstractions.Auth;

/// <summary>
/// The account store as the auth use cases need it (a façade over ASP.NET Core Identity's <c>UserManager</c>).
/// Implemented by application-api in <c>Infrastructure/Auth</c>, registered <b>scoped</b> by <c>AddAuth()</c>.
/// <para>
/// Failure counting and lockout live here: <see cref="CheckPasswordAsync"/> and
/// <see cref="CheckAuthenticatorCodeAsync"/> count every failure in a window that opens at the first failure and lasts
/// <see cref="AuthSettings.FailureWindow"/> (24 h), and lock the account progressively
/// (<c>Users/Auth/LoginThrottlePolicy</c>: the 5th failure and each one after it lock for 30 s, doubling every 5 failures
/// up to 24 h). Checks made while locked out are not counted. A success does <b>not</b> reset the counter: the handler calls
/// <see cref="ResetFailedAttemptsAsync"/> once the whole sign-in (password and, when required, the code) succeeded.
/// </para>
/// </summary>
public interface IUserAccounts
{
    /// <summary>Finds an account by e-mail (normalized, case-insensitive), or null.</summary>
    Task<UserAccount?> FindByEmailAsync(string email, CancellationToken cancellationToken);

    /// <summary>Finds an account by id, or null.</summary>
    Task<UserAccount?> FindByIdAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Checks the password and counts a failure (possibly locking the account).</summary>
    Task<CredentialCheck> CheckPasswordAsync(Guid userId, string password, CancellationToken cancellationToken);

    /// <summary>
    /// Hashes <paramref name="password"/> against a dummy hash, so a sign-in for an unknown e-mail costs as much
    /// time as one for a known e-mail (no account enumeration by timing).
    /// </summary>
    void SimulatePasswordCheck(string password);

    /// <summary>
    /// Checks a 6-digit TOTP code (RFC 6238, SHA-1, 30 s) against the account's authenticator key, whether or not
    /// 2FA is enabled yet (enrolment confirms with this too). A code already accepted for the account in the last
    /// 2 minutes is rejected (no replay). Counts a failure like a wrong password.
    /// </summary>
    Task<CredentialCheck> CheckAuthenticatorCodeAsync(Guid userId, string code, CancellationToken cancellationToken);

    /// <summary>Clears the failure counter and closes its window after a complete sign-in.</summary>
    Task ResetFailedAttemptsAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Returns the account's authenticator key for enrolment, creating one when it has none. While 2FA is not yet
    /// enabled, calling it again returns the same key (the QR code survives a page reload).
    /// </summary>
    Task<AuthenticatorSetup> GetOrCreateAuthenticatorKeyAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Turns on 2FA after the first valid code and records how the second factor arrives (<paramref name="method"/>). For
    /// <see cref="Domain.Users.TwoFactorMethod.Sms"/> the phone number is also marked confirmed. The security stamp changes.
    /// </summary>
    Task EnableTwoFactorAsync(Guid userId, Domain.Users.TwoFactorMethod method, CancellationToken cancellationToken);

    /// <summary>
    /// Turns 2FA off (and clears the method): the authenticator key is replaced (the old app entry stops working; a later enrolment shows a new
    /// key), every recovery code is dropped and the security stamp changes.
    /// </summary>
    Task DisableTwoFactorAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the account's recovery codes with <paramref name="count"/> new single-use codes (format <c>XXXXX-XXXXX</c>)
    /// and returns them. Only their hashes are kept: this is the only time they can be shown.
    /// </summary>
    Task<IReadOnlyList<string>> GenerateRecoveryCodesAsync(Guid userId, int count, CancellationToken cancellationToken);

    /// <summary>
    /// Redeems a recovery code (it works once). Counts a failure like a wrong password and honours the lockout, so codes
    /// cannot be guessed faster than passwords.
    /// </summary>
    Task<CredentialCheck> RedeemRecoveryCodeAsync(Guid userId, string code, CancellationToken cancellationToken);

    /// <summary>
    /// Creates a fresh random one-time SMS code for <paramref name="purpose"/>, bound to the account's stored phone number (a
    /// changed number invalidates it) and its security stamp; valid <c>SmsTwoFactorPolicy.CodeLifetime</c>. Each call
    /// replaces the previous code of the same purpose (only the newest texted code works). Returns the number and the
    /// code, or null when the account has no phone number. Nothing is sent: the caller sends it with <c>ISmsSender</c>.
    /// </summary>
    Task<SmsCode?> GenerateSmsCodeAsync(Guid userId, SmsCodePurpose purpose, CancellationToken cancellationToken);

    /// <summary>
    /// Checks a 6-digit SMS code made by <see cref="GenerateSmsCodeAsync"/> for the same <paramref name="purpose"/>. An
    /// accepted code is consumed (no replay); an expired code, or one that has taken <c>SmsTwoFactorPolicy.MaxCodeAttempts</c>
    /// wrong guesses, no longer works. Counts a failure like a wrong password and honours the lockout.
    /// </summary>
    Task<CredentialCheck> CheckSmsCodeAsync(Guid userId, SmsCodePurpose purpose, string code, CancellationToken cancellationToken);

    /// <summary>The account linked to an external login (provider scheme name and the provider's user key), or null.</summary>
    Task<UserAccount?> FindByExternalLoginAsync(string provider, string providerKey, CancellationToken cancellationToken);
}

/// <summary>An account. Never carries the password hash or the authenticator key.</summary>
/// <param name="Id">User id.</param>
/// <param name="Email">E-mail (also the user name).</param>
/// <param name="DisplayName">Display name, or null.</param>
/// <param name="Roles">
/// The account's <b>effective</b> Identity role names ("User", "Pro", "Premium", "Admin", "SuperAdmin"): the stored roles,
/// minus the paid roles (<c>Premium</c> and <c>Pro</c>) once <paramref name="ProExpiresAt"/> has passed. These go into the access token.
/// </param>
/// <param name="TwoFactorEnabled">An authenticator is enrolled and required at sign-in.</param>
/// <param name="HasAuthenticatorKey">An authenticator key exists (possibly not confirmed yet).</param>
/// <param name="LockoutEnd">When the current lockout ends (UTC), or null when not locked out.</param>
/// <param name="ProExpiresAt">When the paid plan (Pro or Premium) ends (UTC), or null (no expiry, or not a paid plan).</param>
/// <param name="PreferredLanguage">The remembered UI language (e-mails fall back to it), or null.</param>
/// <param name="CommentEmails">The user wants comment e-mails (replies, comments on their recipes). On by default.</param>
/// <param name="EmailConfirmed">The owner proved control of the e-mail (confirmation link, a provider's verified e-mail, or an admin-created account).</param>
/// <param name="HasPassword">The account has a password (false for accounts created with an external provider).</param>
/// <param name="AvatarKind">Where the avatar comes from.</param>
/// <param name="AvatarPresetId">The preset id when <paramref name="AvatarKind"/> is Preset.</param>
/// <param name="AvatarImageKey">The storage key of the uploaded image when <paramref name="AvatarKind"/> is Upload.</param>
/// <param name="RequestedPlan">A pending Pro or Premium request (None when there is none).</param>
/// <param name="PlanRequestedAt">When the pending plan request was made (UTC), or null.</param>
/// <param name="ExternalLogins">The linked external providers' scheme names ("Google", "Facebook", "Apple"); empty when none.</param>
/// <param name="AcceptedLegalVersion">The newest legal-document version the user accepted, or null (accounts created before sign-up existed).</param>
/// <param name="TwoFactorMethod">
/// How the second factor arrives while 2FA is on (<c>Authenticator</c> or <c>Sms</c>); null when 2FA is off. Accounts that
/// turned 2FA on before the method was recorded count as <c>Authenticator</c> (see <see cref="UsesSmsTwoFactor"/>).
/// </param>
/// <param name="AcceptedConsents">
/// Every distinct document version the account accepted (null or empty: none). Feeds <c>pendingLegal</c> on <c>GET /me</c>
/// (<c>LegalDocuments.PendingFor</c>).
/// </param>
/// <param name="OrganizationId">The organization (company) the account belongs to, or null.</param>
/// <param name="OrganizationName">That organization's name, or null.</param>
/// <param name="OrganizationActive">False when the organization is deactivated (or there is none).</param>
/// <param name="CreatedAt">When the account was created (UTC), or null when unknown.</param>
/// <param name="PriceRegion">
/// The account's price list (<c>ApplicationUser.PriceRegion</c>): set once at registration from the sign-up country, changed
/// only by an Admin (<c>PUT /admin/users/{id}/price-region</c>), never by a profile edit.
/// </param>
/// <param name="TrialUsedAt">When the account first started a free trial (UTC), or null (one trial per account).</param>
/// <param name="OrganizationPlan">The paid plan of the account's organization (None without one).</param>
/// <param name="BusinessKitchens">The organization's paid Business kitchens, or null.</param>
/// <param name="BusinessExpiresAt">When the organization's Business plan ends (UTC), or null.</param>
/// <param name="BusinessPlanActive">
/// True when, at the moment the account was read, its organization had an active Business plan
/// (<c>Users.BusinessAccess.IsActive</c>: Business, organization active, <c>BusinessExpiresAt</c> later than now). Feeds the
/// capabilities on <c>GET /me</c>; per-request limit checks re-read it (<c>Users.PlanAccessResolver</c>).
/// </param>
/// <param name="PaymentFailedAt">
/// When a charge of the account's running personal subscription failed and is being retried (UTC), or null; for an Owner
/// (company admin), the running Business subscription of the organization (<c>Subscription.PaymentFailedAt</c>).
/// </param>
public sealed record UserAccount(
    Guid Id,
    string Email,
    string? DisplayName,
    IReadOnlyList<string> Roles,
    bool TwoFactorEnabled,
    bool HasAuthenticatorKey,
    DateTimeOffset? LockoutEnd,
    DateTimeOffset? ProExpiresAt = null,
    Domain.Common.Language? PreferredLanguage = null,
    bool CommentEmails = true,
    bool EmailConfirmed = false,
    bool HasPassword = true,
    Domain.Users.AvatarKind AvatarKind = Domain.Users.AvatarKind.None,
    string? AvatarPresetId = null,
    string? AvatarImageKey = null,
    Domain.Users.RequestedPlan RequestedPlan = Domain.Users.RequestedPlan.None,
    DateTimeOffset? PlanRequestedAt = null,
    IReadOnlyList<string>? ExternalLogins = null,
    string? AcceptedLegalVersion = null,
    Domain.Users.TwoFactorMethod? TwoFactorMethod = null,
    IReadOnlyList<global::FridgeFork.Application.Abstractions.Users.AcceptedConsent>? AcceptedConsents = null,
    Guid? OrganizationId = null,
    string? OrganizationName = null,
    bool OrganizationActive = false,
    DateTimeOffset? CreatedAt = null,
    Domain.Billing.PriceRegion PriceRegion = Domain.Billing.PriceRegion.Europe,
    DateTimeOffset? TrialUsedAt = null,
    Domain.Organizations.OrganizationPlan OrganizationPlan = Domain.Organizations.OrganizationPlan.None,
    int? BusinessKitchens = null,
    DateTimeOffset? BusinessExpiresAt = null,
    bool BusinessPlanActive = false,
    DateTimeOffset? PaymentFailedAt = null)
{
    /// <summary>
    /// True when the account is the company admin of its organization: it holds the <c>CompanyAdmin</c> role (outside the
    /// ladder; <see cref="Level"/> ignores it) and belongs to an organization.
    /// </summary>
    public bool IsCompanyAdmin => OrganizationId is not null && Domain.Common.Roles.IsCompanyAdmin(Roles);

    public bool IsInRole(string role) => Roles.Contains(role, StringComparer.Ordinal);

    /// <summary>
    /// 2FA is on with SMS codes. Never true for Admin and above: they always use the authenticator app (an SMS user who is
    /// promoted must enrol an authenticator at the next sign-in).
    /// </summary>
    public bool UsesSmsTwoFactor =>
        TwoFactorEnabled
        && TwoFactorMethod == Domain.Users.TwoFactorMethod.Sms
        && !Domain.Common.Roles.AtLeast(Roles, Domain.Common.RoleLevel.Admin);

    /// <summary>2FA is on with an authenticator app: the method is <c>Authenticator</c> (or unrecorded) and a key exists.</summary>
    public bool UsesAuthenticator =>
        TwoFactorEnabled
        && HasAuthenticatorKey
        && TwoFactorMethod != Domain.Users.TwoFactorMethod.Sms;

    /// <summary>The highest level of the effective roles.</summary>
    public Domain.Common.RoleLevel Level => Domain.Common.Roles.LevelOf(Roles);
}

/// <summary>The outcome of a password or code check.</summary>
public enum CredentialCheckStatus
{
    Succeeded = 0,
    Failed = 1,

    /// <summary>The account is locked out (before or because of this attempt).</summary>
    LockedOut = 2,
}

/// <summary>A password or code check.</summary>
/// <param name="Status">The outcome.</param>
/// <param name="LockedOutNow">True when this very failure locked the account (audit "auth.lockout").</param>
/// <param name="LockoutEnd">When the lockout ends (UTC), when locked out.</param>
public sealed record CredentialCheck(CredentialCheckStatus Status, bool LockedOutNow = false, DateTimeOffset? LockoutEnd = null)
{
    public static CredentialCheck Success { get; } = new(CredentialCheckStatus.Succeeded);
}

/// <summary>What an SMS code is for. Codes of one purpose never work for another.</summary>
public enum SmsCodePurpose
{
    /// <summary>Proving the phone number while turning on SMS 2FA (<c>/me/2fa/sms/*</c>).</summary>
    Enrolment = 0,

    /// <summary>The second step of a sign-in (<c>/auth/login/2fa</c>).</summary>
    SignIn = 1,
}

/// <summary>A generated SMS code and the number to send it to. Never logged.</summary>
/// <param name="PhoneNumber">The account's stored number (<c>+</c> and digits).</param>
/// <param name="Code">The 6-digit code.</param>
public sealed record SmsCode(string PhoneNumber, string Code)
{
    public override string ToString() => "SmsCode { }";
}

/// <summary>What an authenticator app needs.</summary>
/// <param name="SharedKey">The Base32 key, grouped in blocks of 4 for manual entry.</param>
/// <param name="AuthenticatorUri">The <c>otpauth://totp/...</c> URI for the QR code.</param>
public sealed record AuthenticatorSetup(string SharedKey, string AuthenticatorUri);

using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Features;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users.Auth;

/// <summary>The signed-in user, as the web app shows it.</summary>
/// <param name="Id">User id.</param>
/// <param name="Email">E-mail.</param>
/// <param name="DisplayName">Display name, or null.</param>
/// <param name="Roles">
/// Effective role names ("User", "Pro", "Premium", "Admin", "SuperAdmin"). SuperAdmin accounts also hold "Admin",
/// Premium accounts also "Pro" and "User", Pro accounts also "User"; an expired Pro or Premium plan leaves out both
/// "Premium" and "Pro".
/// </param>
/// <param name="TwoFactorEnabled">An authenticator is enrolled.</param>
/// <param name="RoleLevel">The highest level on the ladder (user &lt; pro &lt; premium &lt; admin &lt; superAdmin).</param>
/// <param name="ProExpiresAt">When the paid plan (Pro or Premium) ends (UTC), or null (no expiry, or not a paid plan).</param>
/// <param name="Capabilities">What the user may do; use these instead of comparing roles.</param>
/// <param name="CommentEmails">E-mail me when someone replies to my comment or comments on my recipe (<c>PUT /me/preferences</c>).</param>
/// <param name="EmailConfirmed">The e-mail is confirmed. Until then <c>capabilities.canSubmitRecipes</c> is false; resend the link with <c>POST /me/email/confirm/resend</c>.</param>
/// <param name="Avatar">The avatar to show.</param>
/// <param name="RequestedPlan">
/// A pending plan request (<c>none</c>, <c>proMonthly</c>, <c>proYearly</c>, <c>premiumMonthly</c>, <c>premiumYearly</c>);
/// a SuperAdmin (later, payment) activates it.
/// </param>
/// <param name="PlanRequestedAt">When the pending plan request was made (UTC), or null.</param>
/// <param name="HasPassword">The account has a password (false for accounts that only sign in with an external provider).</param>
/// <param name="ExternalLogins">The linked external providers.</param>
/// <param name="LegalVersion">The version of the legal documents in force.</param>
/// <param name="AcceptedLegalVersion">The newest version the user accepted, or null (accounts created before sign-up existed).</param>
/// <param name="PendingLegal">
/// Changed legal documents the user has not accepted yet, or null when up to date. While it is set, every write under
/// <c>/me</c> and <c>/admin</c> answers 403 <c>code</c> = <c>legal-acceptance-required</c>: show the documents and send
/// <c>POST /me/legal-acceptance</c> with this <c>version</c> and <c>documents</c>.
/// </param>
/// <param name="Company">
/// The organization (company) the account belongs to, or null for an ordinary account. A member's plan is managed by the
/// company (<c>PUT /me/plan</c> and <c>POST /me/plan-request</c> answer 403 <c>plan-managed-by-company</c>).
/// </param>
/// <param name="CreatedAt">When the account was created (UTC; "Member since"), or null when unknown.</param>
/// <param name="PriceRegion">
/// The account's price list (<c>europe</c> or <c>bulgaria</c>): set once at registration from the sign-up country, never by
/// a profile edit (only an Admin changes it). <c>GET /plans</c> and checkout use it for a signed-in caller.
/// </param>
/// <param name="TrialUsedAt">
/// When the account started its one free trial (UTC), or null when it never had one. While set, no plan offers a free trial
/// to this account (hide "Try it free for 7 days"; the checkout quote's <c>trialDays</c> is 0).
/// </param>
/// <param name="PaymentFailedAt">
/// When a charge of the account's running subscription failed (UTC), or null; for a company admin, the company's Business
/// subscription. While set, show an app-wide "payment failed" banner: the provider retries automatically and access
/// continues; the link to pay the open invoice is <c>payInvoiceUrl</c> on <c>GET /me/subscription</c> (company admin:
/// <c>GET /company/business</c>). Cleared when the invoice is paid or the subscription ends.
/// </param>
public sealed record CurrentUserDto(
    Guid Id,
    string Email,
    string? DisplayName,
    IReadOnlyList<string> Roles,
    bool TwoFactorEnabled,
    RoleLevel RoleLevel,
    DateTimeOffset? ProExpiresAt,
    CapabilitiesDto Capabilities,
    bool CommentEmails,
    bool EmailConfirmed,
    AvatarDto Avatar,
    Domain.Users.RequestedPlan RequestedPlan,
    DateTimeOffset? PlanRequestedAt,
    bool HasPassword,
    IReadOnlyList<ExternalProvider> ExternalLogins,
    string LegalVersion,
    string? AcceptedLegalVersion,
    PendingLegalDto? PendingLegal,
    CompanyMembershipDto? Company,
    DateTimeOffset? CreatedAt,
    Domain.Billing.PriceRegion PriceRegion,
    DateTimeOffset? TrialUsedAt,
    DateTimeOffset? PaymentFailedAt)
{
    public static CurrentUserDto From(
        UserAccount account,
        PlanLimitsOptions limits,
        MyFridge.Scans.SnapFridgeOptions? snapFridge = null,
        ShoppingBasket.ShoppingBasketOptions? shoppingBasket = null,
        bool? smartBasketEnabled = null,
        bool nutritionEnabled = false)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(limits);
        var level = account.Level;
        return new CurrentUserDto(
            account.Id,
            account.Email,
            account.DisplayName,
            account.Roles,
            account.TwoFactorEnabled,
            level,
            account.ProExpiresAt,
            Users.Capabilities.For(account, limits, snapFridge, shoppingBasket, smartBasketEnabled, nutritionEnabled),
            account.CommentEmails,
            account.EmailConfirmed,
            AvatarDto.From(account),
            account.RequestedPlan,
            account.PlanRequestedAt,
            account.HasPassword,
            ExternalProviders.Parse(account.ExternalLogins),
            LegalDocuments.CurrentVersion,
            account.AcceptedLegalVersion,
            LegalDocuments.PendingLegalFor(account.AcceptedConsents),
            CompanyMembershipDto.From(account),
            account.CreatedAt,
            account.PriceRegion,
            account.TrialUsedAt,
            account.PaymentFailedAt);
    }
}

/// <summary>The organization (company) a signed-in account belongs to.</summary>
/// <param name="OrganizationId">The organization id.</param>
/// <param name="Name">The company name (plain text).</param>
/// <param name="IsCompanyAdmin">True when this account is the company's admin (the Company area; see <c>capabilities.canManageCompanyUsers</c>).</param>
/// <param name="IsActive">False when the SuperAdmin deactivated the organization: the company tools are closed; membership and shared recipes stay.</param>
/// <param name="Plan">The organization's plan (<c>none</c> or <c>business</c>).</param>
/// <param name="BusinessKitchens">The kitchens the Business plan is paid for, or null.</param>
/// <param name="BusinessExpiresAt">When the Business plan ends (UTC), or null.</param>
/// <param name="BusinessActive">
/// True while the Business plan gives every member Business limits and Premium features (plan <c>business</c>, the
/// organization active and <c>businessExpiresAt</c> in the future); same as <c>capabilities.hasBusinessPlan</c>.
/// </param>
public sealed record CompanyMembershipDto(
    Guid OrganizationId,
    string Name,
    bool IsCompanyAdmin,
    bool IsActive,
    Domain.Organizations.OrganizationPlan Plan = Domain.Organizations.OrganizationPlan.None,
    int? BusinessKitchens = null,
    DateTimeOffset? BusinessExpiresAt = null,
    bool BusinessActive = false)
{
    /// <summary>The account's membership, or null when it belongs to no organization.</summary>
    public static CompanyMembershipDto? From(UserAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return account.OrganizationId is { } organizationId
            ? new CompanyMembershipDto(
                organizationId,
                account.OrganizationName ?? string.Empty,
                account.IsCompanyAdmin,
                account.OrganizationActive,
                account.OrganizationPlan,
                account.BusinessKitchens,
                account.BusinessExpiresAt,
                account.BusinessPlanActive)
            : null;
    }
}

/// <summary>The avatar to show. With <c>none</c> (or an unknown preset) the web app shows the user's initial.</summary>
/// <param name="Kind"><c>none</c>, <c>preset</c> or <c>upload</c>.</param>
/// <param name="PresetId">The preset id (one of <c>AvatarPresets.All</c>) when <c>kind</c> is <c>preset</c>.</param>
/// <param name="Url">
/// When <c>kind</c> is <c>upload</c>: the image's path on the API, <c>/api/v1/media/avatars/{id}.webp</c> (a 256 px
/// WebP; immutable: a new upload gets a new URL).
/// </param>
public sealed record AvatarDto(Domain.Users.AvatarKind Kind, string? PresetId, string? Url)
{
    public static AvatarDto From(UserAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return account.AvatarKind switch
        {
            Domain.Users.AvatarKind.Preset when AvatarPresets.IsKnown(account.AvatarPresetId) =>
                new AvatarDto(Domain.Users.AvatarKind.Preset, account.AvatarPresetId, null),
            Domain.Users.AvatarKind.Upload when MediaKeys.IsValid(account.AvatarImageKey) =>
                new AvatarDto(Domain.Users.AvatarKind.Upload, null, MediaKeys.PublicPath(account.AvatarImageKey!)),
            _ => new AvatarDto(Domain.Users.AvatarKind.None, null, null),
        };
    }
}

/// <summary>Scheme names of the external providers ("Google", "Facebook", "Apple") ↔ <see cref="ExternalProvider"/>.</summary>
public static class ExternalProviders
{
    /// <summary>The authentication scheme name (also the stored <c>LoginProvider</c>).</summary>
    public static string SchemeName(this ExternalProvider provider) => provider.ToString();

    /// <summary>The route segment: <c>google</c>, <c>facebook</c>, <c>apple</c>.</summary>
    public static string RouteName(this ExternalProvider provider) => provider.ToString().ToLowerInvariant();

    /// <summary>Parses a scheme or route name (case-insensitive).</summary>
    public static bool TryParse(string? name, out ExternalProvider provider)
    {
        provider = default;
        return !string.IsNullOrWhiteSpace(name)
            && !name.Any(char.IsDigit)
            && Enum.TryParse(name, ignoreCase: true, out provider)
            && Enum.IsDefined(provider);
    }

    /// <summary>The known providers among stored login provider names, ordered, without duplicates.</summary>
    public static IReadOnlyList<ExternalProvider> Parse(IEnumerable<string>? names) =>
        names is null
            ? []
            : [.. names.Select(n => TryParse(n, out var p) ? p : (ExternalProvider?)null).OfType<ExternalProvider>().Distinct().Order()];
}

/// <summary>
/// A signed-in session. The access token goes in the <c>Authorization: Bearer</c> header and is kept in memory only;
/// the refresh token travels in the HttpOnly <c>ff_refresh</c> cookie (path <c>/api/v1/auth/refresh</c>), never in JSON.
/// </summary>
/// <param name="AccessToken">JWT access token (15 minutes).</param>
/// <param name="ExpiresAt">When the access token expires (UTC).</param>
/// <param name="IdleTimeoutMinutes">Admin sessions: minutes without a request after which the session ends (30); null for users.</param>
/// <param name="User">The signed-in user.</param>
public sealed record SessionResponse(string AccessToken, DateTimeOffset ExpiresAt, int? IdleTimeoutMinutes, CurrentUserDto User);

/// <summary>The step a sign-in reached.</summary>
public enum LoginStatus
{
    /// <summary>Signed in: <c>session</c> is set and the refresh cookie was sent.</summary>
    SignedIn = 0,

    /// <summary>Send a TOTP code with <c>challenge.token</c> to <c>POST /auth/login/2fa</c>.</summary>
    TwoFactorRequired = 1,

    /// <summary>An admin without an authenticator: enrol with <c>challenge.token</c> (<c>POST /auth/2fa/enrol/start</c>, then <c>/confirm</c>).</summary>
    EnrolmentRequired = 2,
}

/// <summary>A short-lived token for the next sign-in step. It authorizes nothing else.</summary>
/// <param name="Token">Opaque token.</param>
/// <param name="ExpiresAt">Expiry (UTC, 5 minutes).</param>
public sealed record ChallengeDto(string Token, DateTimeOffset ExpiresAt);

/// <summary>The result of <c>POST /auth/login</c>.</summary>
/// <param name="Status">Which step comes next.</param>
/// <param name="Session">Set when <c>status</c> is <c>signedIn</c>.</param>
/// <param name="Challenge">Set when <c>status</c> is <c>twoFactorRequired</c> or <c>enrolmentRequired</c>.</param>
public sealed record LoginResponse(LoginStatus Status, SessionResponse? Session, ChallengeDto? Challenge);

/// <summary>Why a sign-in step failed. The API maps each to a status code and Problem Details type.</summary>
public enum AuthFailure
{
    /// <summary>401 <c>invalid-credentials</c>: unknown e-mail or wrong password (never says which).</summary>
    InvalidCredentials = 0,

    /// <summary>
    /// 429 <c>locked-out</c> with <c>Retry-After</c>: too many failures, the account is throttled until <c>LockoutEnd</c>
    /// (see <see cref="LoginThrottlePolicy"/>).
    /// </summary>
    LockedOut = 1,

    /// <summary>401 <c>invalid-code</c>: wrong or replayed TOTP code.</summary>
    InvalidCode = 2,

    /// <summary>401 <c>invalid-challenge</c>: the 2FA or enrolment token is invalid or expired; sign in again.</summary>
    InvalidChallenge = 3,

    /// <summary>400 <c>turnstile-failed</c>: the bot check failed.</summary>
    TurnstileFailed = 4,

    /// <summary>401 <c>session-expired</c>: no, invalid, reused or expired refresh token, or an admin session idle for 30 minutes.</summary>
    SessionExpired = 5,

    /// <summary>400 <c>invalid-token</c>: the password-reset link is invalid, expired (1 hour) or already used.</summary>
    InvalidToken = 6,

    /// <summary>
    /// 400 <c>wrong-password</c>: the current password sent to confirm a security change (<c>/me/2fa/*</c>,
    /// <c>/me/logins/*</c>, <c>DELETE /me</c>) is wrong. Counts toward the sign-in throttle. Not a 401: the session itself is fine.
    /// </summary>
    WrongPassword = 7,

    /// <summary>400 <c>wrong-code</c>: the TOTP or recovery code sent to confirm a security change (<c>/me/2fa/*</c>) is wrong. Counts toward the throttle.</summary>
    WrongCode = 8,
}

/// <summary>The refresh cookie to set: the raw token and its expiry.</summary>
public sealed record RefreshCookie(string Token, DateTimeOffset ExpiresAt);

/// <summary>The outcome of a sign-in step: a value (and maybe a cookie), or a failure.</summary>
public sealed record AuthResult<T>(T? Value, RefreshCookie? Cookie, AuthFailure? Failure, DateTimeOffset? LockoutEnd = null)
    where T : class
{
    public bool Succeeded => Failure is null;

    public static AuthResult<T> Ok(T value, RefreshCookie? cookie = null) => new(value, cookie, null);

    public static AuthResult<T> Fail(AuthFailure failure, DateTimeOffset? lockoutEnd = null) => new(null, null, failure, lockoutEnd);
}

/// <summary>
/// Starts and continues sessions: one refresh-token family per sign-in, an access token per rotation. Admin sessions
/// get the short admin refresh lifetime and are tracked for idle expiry.
/// </summary>
public sealed class AuthSessionIssuer(
    IAccessTokenIssuer accessTokens,
    IRefreshTokenStore refreshTokens,
    ISessionActivity activity,
    AuthSettings settings,
    PlanLimitsOptions limits,
    TimeProvider timeProvider,
    MyFridge.Scans.SnapFridgeOptions? snapFridge = null,
    ShoppingBasket.ShoppingBasketOptions? shoppingBasket = null,
    Features.IFeatureAvailability? features = null)
{
    /// <summary>The <c>amr</c> values for an account: admins and 2FA users only ever sign in with a TOTP code.</summary>
    public static IReadOnlyCollection<string> MethodsFor(UserAccount user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.TwoFactorEnabled
            ? [AuthMethods.Password, AuthMethods.OneTimePassword, AuthMethods.MultiFactor]
            : [AuthMethods.Password];
    }

    public async Task<AuthResult<SessionResponse>> StartAsync(UserAccount user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var issued = await refreshTokens.StartFamilyAsync(user.Id, now + RefreshLifetime(user), cancellationToken);
        if (user.IsInRole(Roles.Admin))
        {
            // Signing in is activity. Rotations are not: a tab that refreshes on its own must not keep an idle admin session alive.
            activity.Touch(issued.FamilyId, now);
        }

        return Complete(user, issued, await features.SmartBasketForAsync(user, cancellationToken), await features.NutritionForAsync(user, cancellationToken));
    }

    /// <summary>
    /// Rotates <paramref name="current"/>, or issues a sibling of its successor when it was just replaced
    /// (<see cref="AuthSettings.RefreshReuseGrace"/>). Null when the token no longer allows it, e.g. another request was first.
    /// </summary>
    public async Task<AuthResult<SessionResponse>?> ContinueAsync(UserAccount user, RefreshTokenRecord current, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(current);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var expiresAt = now + RefreshLifetime(user);
        var issued = current.IsReplaced
            ? await refreshTokens.IssueSiblingAsync(current, settings.RefreshReuseGrace, expiresAt, cancellationToken)
            : await refreshTokens.RotateAsync(current, expiresAt, cancellationToken);
        return issued is null ? null : Complete(user, issued, await features.SmartBasketForAsync(user, cancellationToken), await features.NutritionForAsync(user, cancellationToken));
    }

    private TimeSpan RefreshLifetime(UserAccount user) =>
        user.IsInRole(Roles.Admin) ? settings.AdminRefreshTokenLifetime : settings.RefreshTokenLifetime;

    private AuthResult<SessionResponse> Complete(UserAccount user, IssuedRefreshToken issued, bool? smartBasketEnabled, bool nutritionEnabled)
    {
        var isAdmin = user.IsInRole(Roles.Admin);

        var access = accessTokens.Issue(user, issued.FamilyId, MethodsFor(user));
        var session = new SessionResponse(
            access.Token,
            new DateTimeOffset(access.ExpiresAt, TimeSpan.Zero),
            isAdmin ? (int)settings.AdminIdleTimeout.TotalMinutes : null,
            CurrentUserDto.From(user, limits, snapFridge, shoppingBasket, smartBasketEnabled, nutritionEnabled));
        return AuthResult<SessionResponse>.Ok(session, new RefreshCookie(issued.Token, new DateTimeOffset(issued.ExpiresAt, TimeSpan.Zero)));
    }
}

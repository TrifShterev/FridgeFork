using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Abstractions.Users;

/// <summary>
/// Creates self-registered accounts. Implemented by application-api in <c>Infrastructure/Auth/Identity</c> over
/// ASP.NET Core Identity and <c>FridgeForkDbContext</c>, registered <b>scoped</b>. The account, its <c>User</c> role, the
/// consent rows (<c>UserConsent</c>) and the external login (when there is one) are written in <b>one</b> transaction:
/// either all exist or none.
/// </summary>
public interface IUserRegistrations
{
    /// <summary>Creates the account. Never throws for a taken e-mail, a taken external login or a rejected password.</summary>
    Task<RegistrationResult> CreateAsync(NewRegistration registration, CancellationToken cancellationToken);
}

/// <summary>Profile fields of an account (all trimmed and normalised by the caller).</summary>
/// <param name="DisplayName">Display name.</param>
/// <param name="Phone">Phone, normalised (digits, an optional leading <c>+</c>).</param>
/// <param name="AddressLine">Street address, or null.</param>
/// <param name="City">City, or null.</param>
/// <param name="PostCode">Postcode, or null.</param>
/// <param name="CountryCode">ISO 3166-1 alpha-2, upper case, or null.</param>
public sealed record ProfileFields(string DisplayName, string Phone, string? AddressLine, string? City, string? PostCode, string? CountryCode)
{
    /// <summary>Keeps personal data out of logs.</summary>
    public override string ToString() => "ProfileFields { }";
}

/// <summary>A new self-registered account.</summary>
/// <param name="Email">E-mail (trimmed; also the user name).</param>
/// <param name="Password">The password, or null for an account created with an external provider. Never log it.</param>
/// <param name="EmailConfirmed">True when an external provider vouched for the e-mail.</param>
/// <param name="Profile">Profile fields.</param>
/// <param name="AvatarPresetId">A preset avatar (already checked against <c>AvatarPresets.All</c>), or null.</param>
/// <param name="RequestedPlan">The Pro plan asked for, or None.</param>
/// <param name="PreferredLanguage">The UI language the user signed up in.</param>
/// <param name="Consents">The accepted agreements.</param>
/// <param name="ConsentVersion">The legal documents' version.</param>
/// <param name="NowUtc">Creation time (UTC): <c>CreatedAt</c>, <c>PlanRequestedAt</c> and each consent's <c>AcceptedAt</c>.</param>
/// <param name="ExternalLogin">The external login to link, or null.</param>
/// <param name="PriceRegion">
/// The account's price region (<c>ApplicationUser.PriceRegion</c>), derived once from the sign-up country
/// (<c>Plans:RegionByCountry</c>: BG → Bulgaria, else Europe). Never changed by a later profile edit.
/// </param>
public sealed record NewRegistration(
    string Email,
    string? Password,
    bool EmailConfirmed,
    ProfileFields Profile,
    string? AvatarPresetId,
    RequestedPlan RequestedPlan,
    Language PreferredLanguage,
    IReadOnlyList<ConsentKind> Consents,
    string ConsentVersion,
    DateTime NowUtc,
    ExternalLoginLink? ExternalLogin,
    Domain.Billing.PriceRegion PriceRegion = Domain.Billing.PriceRegion.Europe)
{
    /// <summary>Keeps the password and personal data out of logs.</summary>
    public override string ToString() => $"NewRegistration {{ RequestedPlan = {RequestedPlan} }}";
}

/// <summary>An external login to link to a new account.</summary>
/// <param name="Provider">The provider's scheme name ("Google", "Facebook", "Apple").</param>
/// <param name="ProviderKey">The provider's user id.</param>
/// <param name="DisplayName">The provider's display name for the login, or null.</param>
public sealed record ExternalLoginLink(string Provider, string ProviderKey, string? DisplayName)
{
    public override string ToString() => $"ExternalLoginLink {{ Provider = {Provider} }}";
}

/// <summary>Why a registration failed.</summary>
public enum RegistrationFailure
{
    /// <summary>The e-mail (user name) is already used.</summary>
    EmailTaken = 0,

    /// <summary>Identity's password validators rejected the password (<see cref="RegistrationResult.ErrorCodes"/>).</summary>
    InvalidPassword = 1,

    /// <summary>Identity rejected the e-mail as a user name.</summary>
    InvalidEmail = 2,

    /// <summary>The external login is already linked to an account.</summary>
    ExternalLoginTaken = 3,
}

/// <summary>The outcome of <see cref="IUserRegistrations.CreateAsync"/>.</summary>
/// <param name="UserId">The new account's id, when created.</param>
/// <param name="Failure">Why it was not created, or null.</param>
/// <param name="ErrorCodes">Identity error codes (never the password).</param>
public sealed record RegistrationResult(Guid? UserId, RegistrationFailure? Failure, IReadOnlyList<string> ErrorCodes)
{
    public static RegistrationResult Created(Guid userId) => new(userId, null, []);

    public static RegistrationResult Failed(RegistrationFailure failure, IReadOnlyList<string>? errorCodes = null) => new(null, failure, errorCodes ?? []);
}

using System.Text;
using FluentValidation;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Application.Admin.Users;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Users.Registration;

/// <summary>The four agreements of sign-up. Each must be <c>true</c>; <c>version</c> must be the documents' current version.</summary>
/// <param name="Terms">I accept the Terms of Use.</param>
/// <param name="Conduct">I will keep to the respectful-conduct rules (no offensive content, racism or discrimination).</param>
/// <param name="ContentLicence">Anything I upload becomes part of the FridgeFork database and may be used in every lawful way, commercial use included.</param>
/// <param name="Privacy">I have read the Privacy Notice and agree to the processing of my data under GDPR.</param>
/// <param name="Version">The version of the documents shown (<c>legalVersion</c> on <c>GET /me</c>, the same as <c>LegalDocuments.CurrentVersion</c>).</param>
public sealed record ConsentsDto(bool Terms, bool Conduct, bool ContentLicence, bool Privacy, string Version);

/// <summary>The profile fields shared by sign-up and <c>PUT /me/profile</c>.</summary>
public interface IProfileInput
{
    string DisplayName { get; }

    string Phone { get; }

    string? AddressLine { get; }

    string? City { get; }

    string? PostCode { get; }

    string? CountryCode { get; }
}

/// <summary>The fields shared by both sign-up requests (e-mail + password, and external).</summary>
public interface ISignUpInput : IProfileInput
{
    string? AvatarPresetId { get; }

    PlanChoice Plan { get; }

    ConsentsDto Consents { get; }

    Language? Language { get; }

    string TurnstileToken { get; }
}

/// <summary>Limits of the profile fields.</summary>
public static class ProfileLimits
{
    public const int MaxDisplayNameLength = CreateUserRequestValidator.MaxDisplayNameLength;
    public const int MaxPhoneInputLength = 20;
    public const int MinPhoneDigits = 7;
    public const int MaxAddressLineLength = 200;
    public const int MaxCityLength = 100;
    public const int MaxPostCodeLength = 20;
}

/// <summary>
/// Rules for the profile fields: name and phone required, the address optional, all plain text. The country is optional
/// here (<c>PUT /me/profile</c>: existing accounts and admins may have none); sign-up requires it
/// (<see cref="SignUpInputValidator"/>).
/// </summary>
public sealed class ProfileInputValidator : AbstractValidator<IProfileInput>
{
    public ProfileInputValidator()
    {
        RuleFor(r => r.DisplayName).NotEmpty().MaximumLength(ProfileLimits.MaxDisplayNameLength).PlainTextLine()
            .Must(v => !string.IsNullOrWhiteSpace(v)).WithMessage("'displayName' must not be blank.");
        RuleFor(r => r.Phone).NotEmpty().MaximumLength(ProfileLimits.MaxPhoneInputLength)
            .Matches(PhoneNumbers.Pattern).WithMessage("'phone' must be a phone number such as +359 88 123 4567.")
            .Must(v => PhoneNumbers.DigitCount(v) >= ProfileLimits.MinPhoneDigits)
            .WithMessage($"'phone' must have at least {ProfileLimits.MinPhoneDigits} digits.");
        RuleFor(r => r.AddressLine).MaximumLength(ProfileLimits.MaxAddressLineLength).PlainTextLine();
        RuleFor(r => r.City).MaximumLength(ProfileLimits.MaxCityLength).PlainTextLine();
        RuleFor(r => r.PostCode).MaximumLength(ProfileLimits.MaxPostCodeLength).PlainTextLine();
        RuleFor(r => r.CountryCode).Matches(@"^[A-Za-z]{2}\z").WithMessage("'countryCode' must be a 2-letter ISO 3166 code.")
            .When(r => !string.IsNullOrEmpty(r.CountryCode));
    }
}

/// <summary>
/// Rules shared by both sign-up requests (e-mail + password, and the completion after an external provider): the profile rules,
/// plus a required country (a 2-letter ISO 3166 code).
/// </summary>
public sealed class SignUpInputValidator : AbstractValidator<ISignUpInput>
{
    public SignUpInputValidator()
    {
        Include(new ProfileInputValidator());
        RuleFor(r => r.CountryCode).NotEmpty().WithMessage("'countryCode' is required.");
        RuleFor(r => r.AvatarPresetId).Must(AvatarPresets.IsKnown).WithMessage("'avatarPresetId' is not a known preset.")
            .When(r => r.AvatarPresetId is not null);
        RuleFor(r => r.Plan).IsInEnum();
        RuleFor(r => r.Plan).Must(PlanChoices.IsRequestable).WithMessage("'plan' cannot be requested yet.")
            .When(r => Enum.IsDefined(r.Plan));
        RuleFor(r => r.Language).NotNull().IsInEnum();
        RuleFor(r => r.TurnstileToken).NotEmpty().MaximumLength(LoginRequestValidator.MaxTurnstileTokenLength);
        RuleFor(r => r.Consents).NotNull();
        When(r => r.Consents is not null, () =>
        {
            RuleFor(r => r.Consents.Terms).Equal(true).WithMessage("The Terms of Use must be accepted.").OverridePropertyName("consents.terms");
            RuleFor(r => r.Consents.Conduct).Equal(true).WithMessage("The conduct rules must be accepted.").OverridePropertyName("consents.conduct");
            RuleFor(r => r.Consents.ContentLicence).Equal(true).WithMessage("The content licence must be accepted.").OverridePropertyName("consents.contentLicence");
            RuleFor(r => r.Consents.Privacy).Equal(true).WithMessage("The Privacy Notice must be accepted.").OverridePropertyName("consents.privacy");
            RuleFor(r => r.Consents.Version).Equal(LegalDocuments.CurrentVersion)
                .WithMessage($"'consents.version' must be the current version ({LegalDocuments.CurrentVersion}).")
                .OverridePropertyName("consents.version");
        });
    }
}

/// <summary>
/// The password rules of every password a user chooses: 10–128 characters with a lower-case and an upper-case letter, a
/// digit and a symbol (the same rules Identity's validators enforce when the password is set).
/// </summary>
public static class PasswordRules
{
    public const int MinLength = CreateUserRequestValidator.MinPasswordLength;
    public const int MaxLength = CreateUserRequestValidator.MaxPasswordLength;

    public static IRuleBuilderOptions<T, string> StrongPassword<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty()
            .MinimumLength(MinLength)
            .MaximumLength(MaxLength)
            .Must(p => p is null || p.Any(char.IsLower)).WithMessage("The password needs a lower-case letter.")
            .Must(p => p is null || p.Any(char.IsUpper)).WithMessage("The password needs an upper-case letter.")
            .Must(p => p is null || p.Any(char.IsDigit)).WithMessage("The password needs a digit.")
            .Must(p => p is null || p.Any(c => !char.IsLetterOrDigit(c))).WithMessage("The password needs a symbol.");
}

/// <summary>Phone numbers: E.164-ish input (<c>+</c>, digits, spaces, brackets, dashes); stored as <c>+</c> and digits.</summary>
public static class PhoneNumbers
{
    /// <remarks><c>\z</c>, not <c>$</c>: <c>$</c> also matches before a final line feed.</remarks>
    public const string Pattern = @"^\+?[0-9 ()-]{7,20}\z";

    public static int DigitCount(string? value) => value?.Count(char.IsAsciiDigit) ?? 0;

    /// <summary>"+359 (88) 123-4567" → "+359881234567".</summary>
    public static string Normalize(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var trimmed = value.Trim();
        var builder = new StringBuilder(trimmed.Length);
        if (trimmed.StartsWith('+'))
        {
            builder.Append('+');
        }

        foreach (var c in trimmed)
        {
            if (char.IsAsciiDigit(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}

/// <summary>Normalisation of validated profile input.</summary>
public static class ProfileInputs
{
    public static ProfileFields ToFields(this IProfileInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new ProfileFields(
            input.DisplayName.Trim(),
            PhoneNumbers.Normalize(input.Phone),
            Optional(input.AddressLine),
            Optional(input.City),
            Optional(input.PostCode),
            Optional(input.CountryCode)?.ToUpperInvariant());
    }

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>Problem codes of sign-up and the account.</summary>
public static class AccountProblemCodes
{
    /// <summary>409: the e-mail is already used by an account.</summary>
    public const string EmailTaken = UserProblemCodes.EmailTaken;

    /// <summary>409: the external login (Google, Facebook, Apple) is already linked to an account (sign in instead).</summary>
    public const string ExternalLoginTaken = "external-login-taken";

    /// <summary>409: another account of the same provider is already connected (disconnect it first).</summary>
    public const string ExternalProviderLinked = "external-provider-linked";

    /// <summary>409: the only way left to sign in cannot be disconnected (set a password or connect another provider first).</summary>
    public const string LastSignInMethod = "last-sign-in-method";

    /// <summary>409: the e-mail is already confirmed.</summary>
    public const string EmailAlreadyConfirmed = "email-already-confirmed";

    /// <summary>409: 2FA is already on.</summary>
    public const string TwoFactorAlreadyEnabled = "two-factor-already-enabled";

    /// <summary>409: 2FA is off (nothing to confirm, disable, or make codes for).</summary>
    public const string TwoFactorNotEnabled = "two-factor-not-enabled";

    /// <summary>409: <c>/me/2fa/confirm</c> before <c>/me/2fa/start</c>.</summary>
    public const string TwoFactorNotStarted = "two-factor-not-started";

    /// <summary>409: SMS 2FA needs a phone number on the profile.</summary>
    public const string PhoneNumberMissing = "phone-number-missing";

    /// <summary>409: the phone number receives the SMS sign-in codes; turn 2FA off before changing it.</summary>
    public const string PhoneUsedForTwoFactor = "phone-used-for-two-factor";
}

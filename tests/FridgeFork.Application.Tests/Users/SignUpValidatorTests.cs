using FridgeFork.Application.Users;
using FridgeFork.Application.Users.Account;
using FridgeFork.Application.Users.Registration;
using FridgeFork.Application.Users.Security;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Users;

/// <summary>
/// The self-service sign-up rules (FluentValidation, no DB): the four consents and the document version, the phone,
/// the avatar preset whitelist and the password rules, for both sign-up requests, the profile and the 2FA/avatar/plan inputs.
/// Property names of the consents are JSON paths (<c>consents.privacy</c>); the others are the C# names (the API camel-cases them).
/// </summary>
public sealed class SignUpValidatorTests
{
    private static readonly ConsentsDto AllAccepted = new(true, true, true, true, LegalDocuments.CurrentVersion);

    private static RegisterRequest Valid() => new(
        Email: "cook@example.com",
        Password: "Correct-Horse-9!",
        DisplayName: "Cook Tester",
        Phone: "+359 (88) 123-4567",
        AddressLine: null,
        City: "Sofia",
        PostCode: null,
        CountryCode: "bg",
        AvatarPresetId: "tomato",
        Plan: PlanChoice.ProYearly,
        Consents: AllAccepted,
        Language: Language.En,
        TurnstileToken: "token");

    private static ExternalRegisterRequest ValidExternal() => new(
        Ticket: "ticket",
        DisplayName: "Cook Tester",
        Phone: "+359881234567",
        AddressLine: null,
        City: null,
        PostCode: null,
        CountryCode: "FI",
        AvatarPresetId: null,
        Plan: PlanChoice.Free,
        Consents: AllAccepted,
        Language: Language.Fi,
        TurnstileToken: "token");

    private static string[] Properties(FluentValidation.Results.ValidationResult result) =>
        [.. result.Errors.Select(e => e.PropertyName).Distinct()];

    private static string[] Failures(RegisterRequest request) => Properties(new RegisterRequestValidator().Validate(request));

    [Fact]
    public void AValidRequest_Passes() =>
        new RegisterRequestValidator().Validate(Valid()).IsValid.ShouldBeTrue();

    [Fact]
    public void AValidExternalRequest_Passes() =>
        new ExternalRegisterRequestValidator().Validate(ValidExternal()).IsValid.ShouldBeTrue();

    // ---- consents

    [Theory]
    [InlineData("terms")]
    [InlineData("conduct")]
    [InlineData("contentLicence")]
    [InlineData("privacy")]
    public void EachConsentFalse_IsRejected_AndOnlyThatOne(string consent)
    {
        var consents = consent switch
        {
            "terms" => AllAccepted with { Terms = false },
            "conduct" => AllAccepted with { Conduct = false },
            "contentLicence" => AllAccepted with { ContentLicence = false },
            _ => AllAccepted with { Privacy = false },
        };

        Failures(Valid() with { Consents = consents }).ShouldBe([$"consents.{consent}"]);
        Properties(new ExternalRegisterRequestValidator().Validate(ValidExternal() with { Consents = consents }))
            .ShouldBe([$"consents.{consent}"]);
    }

    [Fact]
    public void NoConsentAtAll_ReportsAllFour()
    {
        var none = new ConsentsDto(false, false, false, false, LegalDocuments.CurrentVersion);

        Failures(Valid() with { Consents = none }).ShouldBe(
            ["consents.terms", "consents.conduct", "consents.contentLicence", "consents.privacy"], ignoreOrder: true);
    }

    [Theory]
    [InlineData("")]
    [InlineData("2020-01-01")]
    [InlineData("2026-11-05")]
    [InlineData("2026-11-13 ")]
    [InlineData("2026-11-06")]
    [InlineData("2026-11-13")]
    [InlineData("latest")]
    public void AWrongDocumentVersion_IsRejected(string version) =>
        Failures(Valid() with { Consents = AllAccepted with { Version = version } }).ShouldBe(["consents.version"]);

    [Fact]
    public void MissingConsents_AreRejected_WithoutThrowing() =>
        Failures(Valid() with { Consents = null! }).ShouldBe(["Consents"]);

    [Fact]
    public void TheCurrentVersion_IsTheDocumentedOne() => LegalDocuments.CurrentVersion.ShouldBe("2026-11-13.2");

    // ---- phone

    [Theory]
    [InlineData("+359 (88) 123-4567")]
    [InlineData("+359881234567")]
    [InlineData("0888 123 456")]
    [InlineData("1234567")]
    [InlineData("+358 40 123 4567")]
    public void AGoodPhone_Passes(string phone) =>
        Failures(Valid() with { Phone = phone }).ShouldBeEmpty();

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("123456")]            // 6 digits
    [InlineData("(--) -- -")]         // right characters, no digits
    [InlineData("++359881234567")]
    [InlineData("+359 88 123 4567 ext 5")]
    [InlineData("359-88-123-45-67-89-01-23")] // 20+ characters
    [InlineData("<script>")]
    public void ABadPhone_IsRejected(string phone) =>
        Failures(Valid() with { Phone = phone }).ShouldBe(["Phone"]);

    // The pattern ends in \z, not $: a trailing line feed (or CRLF) is not a phone number (defect fixed in application-api).
    [Theory]
    [InlineData("+359881234567\n")]
    [InlineData("0888 123 456\n")]
    [InlineData("+359881234567\r\n")]
    public void APhoneWithATrailingLineFeed_IsRejected(string phone) =>
        Failures(Valid() with { Phone = phone }).ShouldBe(["Phone"]);

    [Theory]
    [InlineData("+359 (88) 123-4567", "+359881234567")]
    [InlineData("0888 123 456", "0888123456")]
    [InlineData("  +358 40 123 4567 ", "+358401234567")]
    public void ThePhone_IsStoredAsPlusAndDigits(string input, string stored) =>
        PhoneNumbers.Normalize(input).ShouldBe(stored);

    // ---- avatar preset

    [Theory]
    [InlineData("pizza")]
    [InlineData("Tomato")]      // case-sensitive
    [InlineData("")]
    [InlineData("../tomato")]
    [InlineData("chef hat")]
    public void AnUnknownPreset_IsRejected(string preset) =>
        Failures(Valid() with { AvatarPresetId = preset }).ShouldBe(["AvatarPresetId"]);

    [Fact]
    public void NoPreset_IsFine() => Failures(Valid() with { AvatarPresetId = null }).ShouldBeEmpty();

    // ---- password

    [Theory]
    [InlineData("")]
    [InlineData("Short1!a")]                // 8 characters
    [InlineData("alllowercase1!")]          // no upper case
    [InlineData("ALLUPPERCASE1!")]          // no lower case
    [InlineData("NoDigitsHere!!")]          // no digit
    [InlineData("NoSymbols12345")]          // no symbol
    public void AWeakPassword_IsRejected(string password) =>
        Failures(Valid() with { Password = password }).ShouldContain("Password");

    [Fact]
    public void ATooLongPassword_IsRejected() =>
        Failures(Valid() with { Password = new string('a', 100) + "A1!" + new string('b', 30) }).ShouldContain("Password");

    // ---- the rest of the request

    [Theory]
    [InlineData("")]
    [InlineData("not-an-email")]
    [InlineData("a@")]
    public void ABadEmail_IsRejected(string email) =>
        Failures(Valid() with { Email = email }).ShouldContain("Email");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankName_IsRejected(string name) =>
        Failures(Valid() with { DisplayName = name }).ShouldContain("DisplayName");

    [Fact]
    public void ALongName_IsRejected() =>
        Failures(Valid() with { DisplayName = new string('x', ProfileLimits.MaxDisplayNameLength + 1) }).ShouldBe(["DisplayName"]);

    [Fact]
    public void ANameWithATrailingLineFeed_IsRejected() =>
        Failures(Valid() with { DisplayName = "Cook Tester\n" }).ShouldContain("DisplayName");

    [Theory]
    [InlineData("B")]
    [InlineData("BGR")]
    [InlineData("1G")]
    public void ABadCountryCode_IsRejected(string country) =>
        Failures(Valid() with { CountryCode = country }).ShouldBe(["CountryCode"]);

    // The country is required at sign-up (both requests): a missing, empty or blank code is rejected, on its own.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void AMissingCountry_IsRejected_OnBothSignUpRequests(string? country)
    {
        Failures(Valid() with { CountryCode = country! }).ShouldBe(["CountryCode"]);
        Properties(new ExternalRegisterRequestValidator().Validate(ValidExternal() with { CountryCode = country! }))
            .ShouldBe(["CountryCode"]);
    }

    [Theory]
    [InlineData("B")]
    [InlineData("BGR")]
    [InlineData("1G")]
    [InlineData("bg\n")]
    public void ABadCountry_IsRejected_OnTheExternalRequestToo(string country) =>
        Properties(new ExternalRegisterRequestValidator().Validate(ValidExternal() with { CountryCode = country }))
            .ShouldBe(["CountryCode"]);

    [Theory]
    [InlineData("bg")]
    [InlineData("BG")]
    [InlineData("fi")]
    public void AGoodCountry_PassesOnBothSignUpRequests(string country)
    {
        Failures(Valid() with { CountryCode = country }).ShouldBeEmpty();
        new ExternalRegisterRequestValidator().Validate(ValidExternal() with { CountryCode = country }).IsValid.ShouldBeTrue();
    }

    // The profile keeps the country optional: existing accounts and admins may have none.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void TheProfileUpdate_StillAllowsNoCountry(string? country) =>
        new UpdateProfileRequestValidator().Validate(new UpdateProfileRequest("Cook", "+359881234567", null, null, null, country))
            .IsValid.ShouldBeTrue();

    // The country code pattern ends in \z too: "bg\n" is rejected, on sign-up and on the profile (same rules).
    [Theory]
    [InlineData("bg\n")]
    [InlineData("BG\n")]
    [InlineData("bg\r\n")]
    public void ACountryCodeWithATrailingLineFeed_IsRejected(string country) =>
        Failures(Valid() with { CountryCode = country }).ShouldBe(["CountryCode"]);

    [Fact]
    public void TheProfileUpdate_RejectsATrailingLineFeedInPhoneAndCountry()
    {
        var validator = new UpdateProfileRequestValidator();

        Properties(validator.Validate(new UpdateProfileRequest("Cook", "+359881234567\n", null, null, null, null)))
            .ShouldBe(["Phone"]);
        Properties(validator.Validate(new UpdateProfileRequest("Cook", "+359881234567", null, null, null, "bg\n")))
            .ShouldBe(["CountryCode"]);
    }

    [Fact]
    public void TheOptionalAddressFields_AreLengthChecked()
    {
        var request = Valid() with
        {
            AddressLine = new string('a', ProfileLimits.MaxAddressLineLength + 1),
            City = new string('c', ProfileLimits.MaxCityLength + 1),
            PostCode = new string('1', ProfileLimits.MaxPostCodeLength + 1),
        };

        Failures(request).ShouldBe(["AddressLine", "City", "PostCode"], ignoreOrder: true);
    }

    [Fact]
    public void ALanguageIsRequired() => Failures(Valid() with { Language = null }).ShouldContain("Language");

    [Fact]
    public void AnUndefinedPlan_IsRejected() => Failures(Valid() with { Plan = (PlanChoice)99 }).ShouldContain("Plan");

    [Fact]
    public void TheTurnstileTokenIsRequired() => Failures(Valid() with { TurnstileToken = "" }).ShouldContain("TurnstileToken");

    [Fact]
    public void AnExternalRequest_NeedsATicket() =>
        Properties(new ExternalRegisterRequestValidator().Validate(ValidExternal() with { Ticket = "" })).ShouldBe(["Ticket"]);

    [Fact]
    public void ARequest_NeverPrintsItsSecretsOrPersonalData()
    {
        var text = Valid().ToString();

        text.ShouldNotContain("Correct-Horse-9!");
        text.ShouldNotContain("cook@example.com");
        text.ShouldNotContain("1234567");
    }

    // ---- the profile, plan, avatar and 2FA inputs

    [Fact]
    public void TheProfileUpdate_UsesTheSameNameAndPhoneRules()
    {
        var validator = new UpdateProfileRequestValidator();

        validator.Validate(new UpdateProfileRequest("Cook", "+359881234567", null, null, null, null)).IsValid.ShouldBeTrue();
        Properties(validator.Validate(new UpdateProfileRequest("", "abc", null, null, null, "B")))
            .ShouldBe(["DisplayName", "Phone", "CountryCode"], ignoreOrder: true);
    }

    [Theory]
    [InlineData(PlanChoice.Free, true)]
    [InlineData(PlanChoice.ProMonthly, true)]
    [InlineData(PlanChoice.ProYearly, true)]
    [InlineData((PlanChoice)7, false)]
    public void ThePlanRequest_AcceptsOnlyKnownPlans(PlanChoice plan, bool valid) =>
        new PlanRequestRequestValidator().Validate(new PlanRequestRequest(plan)).IsValid.ShouldBe(valid);

    [Theory]
    [InlineData("chef-hat", true)]
    [InlineData("tomato", true)]
    [InlineData("pizza", false)]
    [InlineData("", false)]
    public void TheAvatarPresetRequest_UsesTheWhitelist(string preset, bool valid) =>
        new SetAvatarPresetRequestValidator().Validate(new SetAvatarPresetRequest(preset)).IsValid.ShouldBe(valid);

    [Fact]
    public void AnEmptyUpload_IsRejected_ANonEmptyOneIsNot()
    {
        var validator = new UploadAvatarCommandValidator();

        validator.Validate(new UploadAvatarCommand(new MemoryStream([1, 2, 3]), 3)).IsValid.ShouldBeTrue();
        Properties(validator.Validate(new UploadAvatarCommand(Stream.Null, 0))).ShouldBe(["file"]);
    }

    [Theory]
    [InlineData("123456", true)]
    [InlineData("12345", false)]
    [InlineData("1234567", false)]
    [InlineData("12345a", false)]
    [InlineData("", false)]
    public void TheTotpCodeRequest_NeedsSixDigits(string code, bool valid) =>
        new TotpCodeRequestValidator().Validate(new TotpCodeRequest(code)).IsValid.ShouldBe(valid);

    [Theory]
    [InlineData("123456", null, true)]
    [InlineData("ABCDE-12345", null, true)]
    [InlineData(null, "Correct-Horse-9!", true)]
    [InlineData("123456", "Correct-Horse-9!", false)]  // both
    [InlineData(null, null, false)]                    // neither
    [InlineData("", "", false)]
    [InlineData("12", null, false)]                    // not a code
    public void DisablingTwoFactor_NeedsExactlyOneOfCodeAndPassword(string? code, string? password, bool valid) =>
        new DisableTwoFactorRequestValidator().Validate(new DisableTwoFactorRequest(code, password)).IsValid.ShouldBe(valid);
}

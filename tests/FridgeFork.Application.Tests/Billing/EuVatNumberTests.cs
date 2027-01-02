using FridgeFork.Application.Abstractions.Billing;

namespace FridgeFork.Application.Tests.Billing;

/// <summary><see cref="EuVatNumber"/>: the prefix and format per member state, normalization and reverse charge.</summary>
public sealed class EuVatNumberTests
{
    [Theory]
    [InlineData("DE123456789", "DE")]
    [InlineData("BG123456789", "BG")]
    [InlineData("BG1234567890", "BG")]
    [InlineData("FI12345678", "FI")]
    [InlineData("EL123456789", "GR")]
    [InlineData("ATU12345678", "AT")]
    [InlineData("NL123456789B01", "NL")]
    [InlineData("IE1234567WA", "IE")]
    [InlineData("FRXX123456789", "FR")]
    [InlineData("ESA12345678", "ES")]
    [InlineData("DE123456789", "de")]
    public void AValidNumber_OfItsCountry_IsAccepted(string number, string country) =>
        EuVatNumber.IsValid(number, country).ShouldBeTrue();

    [Theory]
    [InlineData("DE12345678", "DE")]    // one digit short
    [InlineData("DE1234567890", "DE")]  // one digit long
    [InlineData("123456789", "DE")]     // no prefix
    [InlineData("GR123456789", "GR")]   // Greece is EL
    [InlineData("AT12345678", "AT")]    // no U
    [InlineData("FRIO123456789", "FR")] // I and O are not used
    [InlineData("DE123456789", "BG")]   // another country
    [InlineData("FI12345678", "DE")]
    [InlineData("DE123456789", "US")]
    [InlineData("GB123456789", "GB")]
    [InlineData("DE123456789", null)]
    [InlineData("DE123456789\n", "DE")]
    public void AWrongNumber_ForTheCountry_IsRefused(string number, string? country) =>
        EuVatNumber.IsValid(number, country).ShouldBeFalse();

    [Theory]
    [InlineData(" de 123.456-789 ", "DE123456789")]
    [InlineData("el/123 456 789", "EL123456789")]
    [InlineData("atu 1234 5678", "ATU12345678")]
    [InlineData("   ", null)]
    [InlineData(" . - / ", null)]
    [InlineData(null, null)]
    public void Normalize_UpperCases_AndDropsSeparators(string? typed, string? stored) =>
        EuVatNumber.Normalize(typed).ShouldBe(stored);

    [Theory]
    [InlineData("DE", true)]
    [InlineData("GR", true)]
    [InlineData("FI", false)] // the seller's own country
    [InlineData("US", false)]
    [InlineData(null, false)]
    public void ReverseCharge_IsForEuCompaniesOutsideFinland(string? country, bool expected) =>
        EuVatNumber.AllowsReverseCharge(country).ShouldBe(expected);

    [Fact]
    public void EveryMemberState_HasAnExample_ThatItAccepts()
    {
        string[] members = ["AT", "BE", "BG", "CY", "CZ", "DE", "DK", "EE", "ES", "FI", "FR", "GR", "HR", "HU", "IE", "IT", "LT", "LU", "LV", "MT", "NL", "PL", "PT", "RO", "SE", "SI", "SK"];

        members.Length.ShouldBe(27);
        foreach (var country in members)
        {
            var example = EuVatNumber.Example(country).ShouldNotBeNull(country);
            EuVatNumber.IsValid(example, country).ShouldBeTrue(country);
            EuVatNumber.IsValidInAnyMemberState(example).ShouldBeTrue(country);
        }
    }
}

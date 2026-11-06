using FridgeFork.Application.Users.Auth;

namespace FridgeFork.Application.Tests.Users;

/// <summary>The shapes of second-factor codes: 6-digit TOTP codes and Identity's <c>XXXXX-XXXXX</c> recovery codes.</summary>
public sealed class TwoFactorCodesTests
{
    [Fact]
    public void ThereAreTenRecoveryCodes() => TwoFactorCodes.RecoveryCodeCount.ShouldBe(10);

    [Theory]
    [InlineData("123456", true)]
    [InlineData("000000", true)]
    [InlineData("12345", false)]
    [InlineData("1234567", false)]
    [InlineData("12345a", false)]
    [InlineData("12 456", false)]
    [InlineData("١٢٣٤٥٦", false)]       // Arabic-Indic digits are not ASCII digits
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsTotp_NeedsExactlySixAsciiDigits(string? code, bool expected) => TwoFactorCodes.IsTotp(code).ShouldBe(expected);

    [Theory]
    [InlineData("ABCDE-12345", true)]
    [InlineData("abcde-12345", true)]
    [InlineData("ABCDE12345", true)]      // the dash is optional
    [InlineData("1234567890", true)]      // ten digits are a valid shape (a TOTP is not)
    [InlineData("ABCD-123456", false)]    // dash in the wrong place
    [InlineData("ABCDE-1234", false)]
    [InlineData("ABCDE-123456", false)]
    [InlineData("ABCDE_12345", false)]
    [InlineData("ABCDE 12345", false)]
    [InlineData("ABCDE-12-45", false)]
    [InlineData("123456", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsRecoveryCode_AcceptsTenLettersOrDigits_WithAnOptionalMiddleDash(string? code, bool expected) =>
        TwoFactorCodes.IsRecoveryCode(code).ShouldBe(expected);

    [Theory]
    [InlineData("123456", true)]
    [InlineData("ABCDE-12345", true)]
    [InlineData("abcde12345", true)]
    [InlineData("12345", false)]
    [InlineData("hello", false)]
    [InlineData(null, false)]
    public void IsWellFormed_IsEitherShape(string? code, bool expected) => TwoFactorCodes.IsWellFormed(code).ShouldBe(expected);

    [Theory]
    [InlineData("abcde-12345", "ABCDE-12345")]
    [InlineData("abcde12345", "ABCDE-12345")]
    [InlineData("ABCDE-12345", "ABCDE-12345")]
    [InlineData("aBcDe1-2345", "ABCDE-12345")]
    public void NormalizeRecoveryCode_GivesIdentitysStoredForm(string input, string expected) =>
        TwoFactorCodes.NormalizeRecoveryCode(input).ShouldBe(expected);

    [Fact]
    public void NormalizeRecoveryCode_LeavesAWrongLengthAlone() => TwoFactorCodes.NormalizeRecoveryCode("abc").ShouldBe("ABC");
}

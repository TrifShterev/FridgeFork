using System.Globalization;
using FridgeFork.Application.Admin.Organizations;

namespace FridgeFork.Application.Tests.Billing;

/// <summary>The <c>vatNumber</c> field of the organization form: which values pass, and the error in bg, en and fi.</summary>
public sealed class OrganizationVatNumberValidationTests
{
    private static List<string> VatErrors(string? vatNumber, string? country, string culture = "en")
    {
        var before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            var result = new OrganizationWriteRequestValidator().Validate(new OrganizationWriteRequest("Acme", "R-1", country, vatNumber));
            return [.. result.Errors.Where(e => string.Equals(e.PropertyName, "VatNumber", StringComparison.OrdinalIgnoreCase)).Select(e => e.ErrorMessage)];
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "US")]
    [InlineData("  ", null)]
    [InlineData("de 123 456 789", "DE")]
    public void ABlankOrFittingNumber_HasNoError(string? vatNumber, string? country) =>
        VatErrors(vatNumber, country).ShouldBeEmpty();

    [Theory]
    [InlineData("bg", "US", "само фирма от държава в ЕС")]
    [InlineData("en", "US", "Only a company in an EU country")]
    [InlineData("fi", "US", "vain EU-maassa")]
    [InlineData("bg", "BG", "Очакван вид: BG123456789")]
    [InlineData("en", "BG", "Expected form: BG123456789")]
    [InlineData("fi", "BG", "Odotettu muoto: BG123456789")]
    [InlineData("en", null, "Only a company in an EU country")]
    public void AWrongNumber_IsExplained_InTheRequestLanguage(string culture, string? country, string expected) =>
        VatErrors("DE123456789", country, culture).ShouldHaveSingleItem().ShouldContain(expected);
}

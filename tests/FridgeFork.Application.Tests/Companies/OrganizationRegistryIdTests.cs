using FridgeFork.Application.Abstractions.Companies;

namespace FridgeFork.Application.Tests.Companies;

/// <summary>The one normalization both the validators and the persistence store use for the registry id's uniqueness.</summary>
public sealed class OrganizationRegistryIdTests
{
    [Theory]
    [InlineData("2757634-1", "27576341")]
    [InlineData("27576341", "27576341")]
    [InlineData("bg 123.456.789", "BG123456789")]
    [InlineData("  fi-2757634.1  ", "FI27576341")]
    [InlineData("e2e-0001", "E2E0001")]
    [InlineData("\t12 34\n", "1234")]
    public void Normalize_UpperCases_AndDropsSpacesDashesAndDots(string typed, string expected) =>
        OrganizationRegistryId.Normalize(typed).ShouldBe(expected);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-.- .")]
    public void Normalize_OfOnlySeparators_IsEmpty(string typed) =>
        OrganizationRegistryId.Normalize(typed).ShouldBeEmpty();

    [Fact]
    public void Normalize_Null_Throws() =>
        Should.Throw<ArgumentNullException>(() => OrganizationRegistryId.Normalize(null!));

    [Fact]
    public void TwoSpellingsOfTheSameId_Collide()
    {
        OrganizationRegistryId.Normalize("2757634-1").ShouldBe(OrganizationRegistryId.Normalize("2757634 1"));
        OrganizationRegistryId.Normalize("2757634-1").ShouldBe(OrganizationRegistryId.Normalize("27576341"));
    }

    [Fact]
    public void Normalize_KeepsOtherCharacters_Untouched() =>
        OrganizationRegistryId.Normalize("a/b_c").ShouldBe("A/B_C");
}

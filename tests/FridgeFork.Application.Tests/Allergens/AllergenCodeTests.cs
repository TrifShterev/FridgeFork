using FridgeFork.Application.Translation;
using FridgeFork.Domain.Catalogue;

namespace FridgeFork.Application.Tests.Allergens;

/// <summary>The allergen code vocabulary is the enum, camelCased, in bit order.</summary>
public sealed class AllergenCodeTests
{
    [Fact]
    public void All_IsEveryEnumMemberExceptNone_InCamelCase_InBitOrder()
    {
        var expected = Enum.GetValues<Allergen>()
            .Where(a => a != Allergen.None)
            .OrderBy(a => (long)a)
            .Select(a => char.ToLowerInvariant(a.ToString()[0]) + a.ToString()[1..])
            .ToArray();

        ClassificationVocabulary.AllergenCode.All.ShouldBe(expected);
        ClassificationVocabulary.AllergenCode.All.Count.ShouldBe(14 + 6 + 8);
        ClassificationVocabulary.AllergenCode.All.ShouldContain("brazilNut");
    }

    [Fact]
    public void ToCodes_ThenTryParse_RoundTrips_EveryFlag()
    {
        foreach (var flag in Enum.GetValues<Allergen>().Where(a => a != Allergen.None))
        {
            var code = ClassificationVocabulary.AllergenCode.ToCode(flag);
            ClassificationVocabulary.AllergenCode.TryParse(code, out var back).ShouldBeTrue(code);
            back.ShouldBe(flag);
        }

        var all = AllergenMasks.All;
        var codes = ClassificationVocabulary.AllergenCode.ToCodes(all);
        codes.ShouldBe(ClassificationVocabulary.AllergenCode.All);
        codes.Aggregate(Allergen.None, (acc, c) => ClassificationVocabulary.AllergenCode.TryParse(c, out var f) ? acc | f : acc).ShouldBe(all);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Milk")]
    [InlineData("none")]
    [InlineData("peanut")]
    public void TryParse_IsExactAndCaseSensitive(string? code)
    {
        ClassificationVocabulary.AllergenCode.TryParse(code, out var flag).ShouldBeFalse();
        flag.ShouldBe(Allergen.None);
    }

    [Fact]
    public void ToCodes_OfNone_IsEmpty() => ClassificationVocabulary.AllergenCode.ToCodes(Allergen.None).ShouldBeEmpty();
}

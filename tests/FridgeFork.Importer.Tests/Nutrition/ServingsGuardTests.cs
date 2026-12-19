using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Loading;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>Which serving counts a re-import must leave alone (nutrition plan section 5.6).</summary>
public sealed class ServingsGuardTests
{
    [Theory]
    [InlineData(ServingsSource.Source, false)]
    [InlineData(ServingsSource.AiEstimated, false)]
    [InlineData(ServingsSource.SourceText, true)]
    [InlineData(ServingsSource.AiVerified, true)]
    [InlineData(ServingsSource.AiCorrected, true)]
    [InlineData(ServingsSource.Admin, true)]
    public void IsProtected_OnlyForCheckedOrDeliberateValues(ServingsSource source, bool expected) =>
        ServingsGuard.IsProtected(source).ShouldBe(expected);

    [Fact]
    public void EveryServingsSource_IsDecided()
    {
        // A new enum value must be classified on purpose: this fails when one is added without updating the table above.
        Enum.GetValues<ServingsSource>().Length.ShouldBe(6);
    }
}

using FridgeFork.Importer.Servings;

namespace FridgeFork.Importer.Tests.Servings;

/// <summary>The gotvach "default" scope of <c>verify-servings</c>: source portions missing or outside 1 to 50.</summary>
public sealed class ServingsScopeTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(50, false)]
    [InlineData(51, true)]
    public void IsDefaultScope_IsTrueOnlyOutsideOneToFifty(int? portions, bool expected) =>
        ServingsCandidates.IsDefaultScope(portions).ShouldBe(expected);
}

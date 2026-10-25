namespace FridgeFork.Application.Tests;

/// <summary>
/// Placeholder until the Phase 2 engines land (MatchingEngine, MenuBuilder, CatalogueIndex, ScaleServings).
/// Proves the project builds, references Application and runs under the test platform.
/// </summary>
public sealed class SanityTests
{
    [Fact]
    public void ApplicationAssembly_IsLoadable_AndNamedAsExpected()
    {
        var assembly = typeof(AssemblyMarker).Assembly;

        assembly.GetName().Name.ShouldBe("FridgeFork.Application");
    }
}

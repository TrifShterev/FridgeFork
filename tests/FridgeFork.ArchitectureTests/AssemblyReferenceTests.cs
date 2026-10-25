using System.Reflection;

namespace FridgeFork.ArchitectureTests;

/// <summary>
/// The dependency rule on the compiled assemblies' metadata references.
/// </summary>
public sealed class AssemblyReferenceTests
{
    // The directory of the running Microsoft.NETCore.App shared framework: the BCL and nothing else.
    // ASP.NET Core and Microsoft.Extensions.* ship in Microsoft.AspNetCore.App, a different directory.
    private static readonly string BclDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;

    private static IReadOnlyList<string> ReferencedNames(Assembly assembly) =>
        [.. assembly.GetReferencedAssemblies().Select(a => a.Name!)];

    private static bool IsBcl(string assemblyName) =>
        File.Exists(Path.Combine(BclDirectory, assemblyName + ".dll"));

    [Fact]
    public void Domain_ReferencesOnlyTheBcl()
    {
        var nonBcl = ReferencedNames(Layers.Domain).Where(name => !IsBcl(name)).ToList();

        nonBcl.ShouldBeEmpty("Domain may reference the BCL only (no EF Core, ASP.NET Core, Identity or other layers).");
    }

    [Fact]
    public void Application_ReferencesNoFridgeForkAssemblyButDomain()
    {
        var fridgeFork = ReferencedNames(Layers.Application)
            .Where(name => Forbidden.Matches(name, "FridgeFork"))
            .ToList();

        fridgeFork.ShouldBeSubsetOf([Layers.DomainName]);
    }

    [Fact]
    public void Application_ReferencesNoEfCoreSqlOrAspNetCoreAssemblies()
    {
        var offending = ReferencedNames(Layers.Application)
            .Where(name => Forbidden.MatchesAny(name, Forbidden.Persistence)
                || Forbidden.MatchesAny(name, Forbidden.AspNetCore)
                || name.Equals(Forbidden.GenericHost, StringComparison.OrdinalIgnoreCase))
            .ToList();

        offending.ShouldBeEmpty();
    }

    [Fact]
    public void Infrastructure_DoesNotReferenceApiOrImporter()
    {
        ReferencedNames(Layers.Infrastructure).ShouldNotContain(Layers.ApiName);
        ReferencedNames(Layers.Infrastructure).ShouldNotContain(Layers.ImporterName);
    }

    [Theory]
    [InlineData(Layers.ApiName, Layers.ImporterName)]
    [InlineData(Layers.ImporterName, Layers.ApiName)]
    public void CompositionRoots_DoNotReferenceEachOther(string from, string to)
    {
        ReferencedNames(Layers.ByName(from)).ShouldNotContain(to);
    }

    [Theory]
    [InlineData(Layers.DomainName)]
    [InlineData(Layers.ApplicationName)]
    [InlineData(Layers.InfrastructureName)]
    [InlineData(Layers.ApiName)]
    [InlineData(Layers.ImporterName)]
    public void ProductionAssembly_DoesNotReferenceTestAssemblies(string layer)
    {
        var testAssemblies = ReferencedNames(Layers.ByName(layer))
            .Where(name => name.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".IntegrationTests", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("xunit", StringComparison.OrdinalIgnoreCase))
            .ToList();

        testAssemblies.ShouldBeEmpty();
    }

    [Fact]
    public void BclProbe_RecognisesBclAndRejectsAspNetCore()
    {
        // Guards the guard: if the BCL directory lookup broke, Domain_ReferencesOnlyTheBcl would pass vacuously
        // or fail for the wrong reason.
        IsBcl("System.Runtime").ShouldBeTrue();
        IsBcl("Microsoft.AspNetCore.Http.Abstractions").ShouldBeFalse();
        IsBcl("Microsoft.EntityFrameworkCore").ShouldBeFalse();
    }
}

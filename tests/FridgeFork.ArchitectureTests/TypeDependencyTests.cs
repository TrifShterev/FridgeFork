using System.Reflection;
using NetArchTest.Rules;

namespace FridgeFork.ArchitectureTests;

/// <summary>
/// The dependency rule at type level (NetArchTest inspects every type's signatures and IL).
/// </summary>
public sealed class TypeDependencyTests
{
    private static void ShouldNotDependOnAny(Assembly assembly, params string[] dependencies)
    {
        var result = Types.InAssembly(assembly)
            .ShouldNot()
            .HaveDependencyOnAny(dependencies)
            .GetResult();

        var failing = result.FailingTypeNames ?? [];
        result.IsSuccessful.ShouldBeTrue(
            $"{assembly.GetName().Name} types depend on [{string.Join(", ", dependencies)}]: {string.Join(", ", failing)}");
    }

    [Fact]
    public void Domain_DependsOnNoOtherLayerOrFramework()
    {
        ShouldNotDependOnAny(
            Layers.Domain,
            [
                Layers.ApplicationName, Layers.InfrastructureName, Layers.ApiName, Layers.ImporterName,
                "Microsoft.Extensions", .. Forbidden.Persistence, .. Forbidden.AspNetCore,
            ]);
    }

    [Fact]
    public void Application_DependsOnNoInfrastructureEfCoreOrAspNetCore()
    {
        ShouldNotDependOnAny(
            Layers.Application,
            [
                Layers.InfrastructureName, Layers.ApiName, Layers.ImporterName,
                .. Forbidden.Persistence, .. Forbidden.AspNetCore,
            ]);
    }

    [Fact]
    public void Infrastructure_DependsOnNeitherApiNorImporter()
    {
        ShouldNotDependOnAny(Layers.Infrastructure, Layers.ApiName, Layers.ImporterName);
    }

    [Fact]
    public void Api_DoesNotDependOnImporter()
    {
        ShouldNotDependOnAny(Layers.Api, Layers.ImporterName);
    }

    [Fact]
    public void Importer_DoesNotDependOnApi()
    {
        ShouldNotDependOnAny(Layers.Importer, Layers.ApiName);
    }

    [Fact]
    public void NetArchTest_DetectsADependency_SoTheRulesAreNotVacuous()
    {
        var result = Types.InAssembly(typeof(TypeDependencyTests).Assembly)
            .That().HaveName(nameof(HttpDependencyProbe))
            .Should().HaveDependencyOn("System.Net.Http")
            .GetResult();

        result.IsSuccessful.ShouldBeTrue();
        Types.InAssembly(Layers.Domain).GetTypes().ShouldContain(t => t.Name == "AssemblyMarker");
    }

    // A type with a known dependency, used only by the probe test above.
    internal sealed class HttpDependencyProbe
    {
        public HttpClient? Client { get; init; }
    }
}

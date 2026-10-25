namespace FridgeFork.ArchitectureTests;

/// <summary>
/// The dependency rule at the project level: what each .csproj declares and what NuGet resolved for it.
/// This catches references that the compiler would drop from metadata because no type uses them yet.
/// </summary>
public sealed class ProjectReferenceTests
{
    public static TheoryData<string, string[]> AllowedProjectReferences => new()
    {
        { Layers.DomainName, [] },
        { Layers.ApplicationName, [Layers.DomainName] },
        { Layers.InfrastructureName, [Layers.ApplicationName, Layers.DomainName] },
        { Layers.ApiName, [Layers.ApplicationName, Layers.InfrastructureName, Layers.DomainName] },
        { Layers.ImporterName, [Layers.ApplicationName, Layers.InfrastructureName, Layers.DomainName] },
    };

    [Theory]
    [MemberData(nameof(AllowedProjectReferences))]
    public void Project_ReferencesOnlyAllowedProjects(string project, string[] allowed)
    {
        var file = ProjectFile.Load(project);

        var disallowed = file.ProjectReferences.Except(allowed, StringComparer.OrdinalIgnoreCase).ToList();

        disallowed.ShouldBeEmpty($"{project} has project references outside the dependency rule.");
    }

    [Theory]
    [InlineData(Layers.ApiName)]
    [InlineData(Layers.ImporterName)]
    public void CompositionRoot_ReferencesApplicationAndInfrastructure(string project)
    {
        var file = ProjectFile.Load(project);

        file.ProjectReferences.ShouldContain(Layers.ApplicationName);
        file.ProjectReferences.ShouldContain(Layers.InfrastructureName);
    }

    [Fact]
    public void Domain_DeclaresNoPackagesOrFrameworkReferences()
    {
        var file = ProjectFile.Load(Layers.DomainName);

        file.PackageReferences.ShouldBeEmpty();
        file.FrameworkReferences.ShouldBeEmpty();
    }

    [Fact]
    public void Domain_ResolvesNoPackagesOrSharedFrameworks()
    {
        ProjectFile.ResolvedPackages(Layers.DomainName).ShouldBeEmpty();
        ProjectFile.ResolvedFrameworkReferences(Layers.DomainName)
            .Where(f => !f.Equals("Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase))
            .ShouldBeEmpty();
    }

    [Fact]
    public void Application_DoesNotReferenceTheAspNetCoreSharedFramework()
    {
        ProjectFile.Load(Layers.ApplicationName).FrameworkReferences.ShouldBeEmpty();
        ProjectFile.ResolvedFrameworkReferences(Layers.ApplicationName)
            .ShouldNotContain("Microsoft.AspNetCore.App", StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Application_ResolvedPackageGraph_HasNoEfCoreSqlOrAspNetCore()
    {
        // Transitive too: a "harmless" package that drags EF Core into Application breaks the rule.
        var offending = ProjectFile.ResolvedPackages(Layers.ApplicationName)
            .Where(p => Forbidden.MatchesAny(p, Forbidden.Persistence)
                || Forbidden.MatchesAny(p, Forbidden.AspNetCore)
                || p.Equals(Forbidden.GenericHost, StringComparison.OrdinalIgnoreCase))
            .ToList();

        offending.ShouldBeEmpty();
    }

    [Fact]
    public void AssetsReader_SeesInfrastructurePersistenceStack_SoTheRulesAreNotVacuous()
    {
        // Guards the guard: Infrastructure is where EF Core and the ASP.NET Core framework are allowed,
        // so the readers must find them there.
        ProjectFile.ResolvedPackages(Layers.InfrastructureName).ShouldContain("Microsoft.EntityFrameworkCore");
        ProjectFile.ResolvedFrameworkReferences(Layers.InfrastructureName).ShouldContain("Microsoft.AspNetCore.App");
        ProjectFile.Load(Layers.InfrastructureName).ProjectReferences.ShouldContain(Layers.ApplicationName);
    }

    [Theory]
    [InlineData(Layers.DomainName)]
    [InlineData(Layers.ApplicationName)]
    [InlineData(Layers.InfrastructureName)]
    public void OnlyApiAndImporter_AreCompositionRoots(string library)
    {
        var file = ProjectFile.Load(library);

        file.IsExecutable.ShouldBeFalse($"{library} must be a class library (Sdk '{file.Sdk}', OutputType '{file.OutputType}').");
    }

    [Theory]
    [InlineData(Layers.ApiName)]
    [InlineData(Layers.ImporterName)]
    public void CompositionRoot_IsAnExecutable(string project)
    {
        ProjectFile.Load(project).IsExecutable.ShouldBeTrue();
    }
}

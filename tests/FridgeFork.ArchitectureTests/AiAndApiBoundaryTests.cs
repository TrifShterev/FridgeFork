using NetArchTest.Rules;

namespace FridgeFork.ArchitectureTests;

/// <summary>
/// The SnapMyFridge boundaries (plan section 20; AGENTS rules 3 and 9): the composition root has no EF Core and no AI client
/// calls, and only <c>Infrastructure/Ai</c> reaches an AI provider.
/// </summary>
public sealed class AiAndApiBoundaryTests
{
    /// <summary>The provider hosts a request may only be built in <c>Infrastructure/Ai</c>.</summary>
    private static readonly string[] ProviderHosts = ["openrouter.ai", "generativelanguage.googleapis.com"];

    private static void ShouldNotDependOn(System.Reflection.Assembly assembly, params string[] dependencies)
    {
        var result = Types.InAssembly(assembly)
            .ShouldNot()
            .HaveDependencyOnAny(dependencies)
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(
            $"{assembly.GetName().Name} types depend on [{string.Join(", ", dependencies)}]: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Api_UsesNoEntityFrameworkOrSqlClientTypes()
    {
        // Endpoints bind, validate, call one handler and map. Persistence is reached through the Application ports.
        ShouldNotDependOn(Layers.Api, "Microsoft.EntityFrameworkCore", "Microsoft.Data.SqlClient", "System.Data.SqlClient", "Dapper");
    }

    [Fact]
    public void Api_CallsNoAiClient_NorTheProviderNamespaces()
    {
        // Api may register the AI through AddAi() (the root namespace) but never call a provider client itself.
        ShouldNotDependOn(
            Layers.Api,
            "FridgeFork.Infrastructure.Ai.Fake",
            "FridgeFork.Infrastructure.Ai.Gemini",
            "FridgeFork.Infrastructure.Ai.OpenRouter");
    }

    [Fact]
    public void Api_ReferencesNoAiClientInterface()
    {
        // The AI ports are called only from Application handlers; an endpoint reaches them through a handler.
        ShouldNotDependOn(Layers.Api, "FridgeFork.Application.Translation.Wire");
    }

    [Fact]
    public void Application_ContainsNoAiProviderClient()
    {
        ShouldNotDependOn(
            Layers.Application,
            "FridgeFork.Infrastructure.Ai.Fake",
            "FridgeFork.Infrastructure.Ai.Gemini",
            "FridgeFork.Infrastructure.Ai.OpenRouter");
    }

    [Fact]
    public void OnlyInfrastructureAi_NamesAProviderHost()
    {
        // The rule is textual on purpose: a host in a string is exactly how a second client would be added.
        var offenders = ProductionSources()
            .Where(path => !path.Replace('\\', '/').Contains("/FridgeFork.Infrastructure/Ai/", StringComparison.Ordinal))
            .Where(path => ProviderHosts.Any(host => File.ReadAllText(path).Contains(host, StringComparison.OrdinalIgnoreCase)))
            .Select(path => Path.GetRelativePath(Layers.RepoRoot, path))
            .ToList();

        offenders.ShouldBeEmpty("only src/FridgeFork.Infrastructure/Ai may name an AI provider host");
    }

    [Fact]
    public void ProviderHostsAreFound_SoTheTextRuleIsNotVacuous()
    {
        // The OpenRouter and Gemini clients really do name their hosts, inside Infrastructure/Ai.
        var inside = ProductionSources()
            .Where(path => path.Replace('\\', '/').Contains("/FridgeFork.Infrastructure/Ai/", StringComparison.Ordinal))
            .Where(path => ProviderHosts.Any(host => File.ReadAllText(path).Contains(host, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        inside.ShouldNotBeEmpty();
    }

    /// <summary>The production C# sources (not the build output).</summary>
    private static IEnumerable<string> ProductionSources() =>
        Directory.EnumerateFiles(Path.Combine(Layers.RepoRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
}

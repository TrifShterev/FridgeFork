using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Routing;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FridgeFork.Importer.Tests.Ai;

/// <summary>
/// The importer reads the AI configuration from the target database but never seeds it (only the API does). The wiring is built the
/// way the pipeline builds it: persistence first, then <c>AddAi</c>. No database is opened and no AI call is made.
/// </summary>
public sealed class AiRoutingWiringTests
{
    private static ServiceProvider Build(bool persistenceFirst = true)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Ai:Provider"] = "OpenRouter",
            ["Ai:OpenRouter:ApiKey"] = "not-a-real-key",
            ["ConnectionStrings:FridgeFork"] = "Server=.;Database=FridgeFork_NeverOpened;Integrated Security=true;TrustServerCertificate=true",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        if (persistenceFirst)
        {
            services.AddPersistence(configuration);
            services.AddAi(configuration);
        }
        else
        {
            services.AddAi(configuration);
            services.AddPersistence(configuration);
        }

        return services.BuildServiceProvider();
    }

    [Fact]
    public void WithPersistenceFirst_TheRouterReadsTheDatabaseStore_AndTheImporterDoesNotSeed()
    {
        using var provider = Build();
        using var scope = provider.CreateScope();

        provider.GetRequiredService<IAiRouteProvider>().ShouldBeOfType<AiRouteProvider>();
        scope.ServiceProvider.GetRequiredService<IAiConfigStore>().ShouldBeOfType<AiConfigStore>();
        provider.GetRequiredService<IOptions<AiRoutingOptions>>().Value.SeedIfEmpty.ShouldBeFalse();
        provider.GetRequiredService<IOptions<AiRoutingOptions>>().Value.EffectiveSource.ShouldBe(AiCallSource.Importer);
    }

    [Fact]
    public void ResolvingTheRouter_OpensNoDatabase()
    {
        // The store is read lazily on the first route lookup: building and resolving must not touch the (non-existent) database.
        using var provider = Build();

        Should.NotThrow(() => provider.GetRequiredService<IAiRouteProvider>());
    }

    [Theory]
    [InlineData("Pipeline/PipelineRunner.cs")]
    [InlineData("Csv/CsvImportRunner.cs")]
    public void TheImporterRunners_RegisterPersistenceBeforeAi_AndNeverSetSeedIfEmpty(string file)
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "FridgeFork.Importer", file));

        var persistence = text.IndexOf("AddPersistence(", StringComparison.Ordinal);
        var ai = text.IndexOf("AddAi(", StringComparison.Ordinal);

        persistence.ShouldBeGreaterThan(-1);
        ai.ShouldBeGreaterThan(persistence, "AddPersistence must run before AddAi so the router finds the store");
        text.ShouldNotContain("SeedIfEmpty");
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "FridgeFork.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("FridgeFork.sln not found above the test output.");
    }
}

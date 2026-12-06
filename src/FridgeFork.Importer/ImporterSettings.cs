using System.Reflection;
using Microsoft.Extensions.Configuration;

namespace FridgeFork.Importer;

/// <summary>
/// Configuration for the importer: appsettings.json next to the executable, then user-secrets,
/// then environment variables prefixed <c>FRIDGEFORK_</c> (e.g. <c>FRIDGEFORK_ConnectionStrings__Target</c>).
/// </summary>
internal sealed class ImporterSettings
{
    private readonly IConfiguration _configuration;

    private ImporterSettings(IConfiguration configuration) => _configuration = configuration;

    public static ImporterSettings Load()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddUserSecrets(Assembly.GetExecutingAssembly(), optional: true)
            .AddEnvironmentVariables("FRIDGEFORK_")
            .Build();

        return new ImporterSettings(configuration);
    }

    /// <summary>The full configuration (the <c>Ai</c> section is read by <c>AddAi()</c>).</summary>
    public IConfiguration Configuration => _configuration;

    /// <summary>
    /// Where pipeline state lives between stages: <c>Importer:StagingDirectory</c>, default <c>.local/importer</c>
    /// under the repository root (git-ignored).
    /// </summary>
    public string StagingDirectory =>
        _configuration["Importer:StagingDirectory"] is { Length: > 0 } configured
            ? Path.GetFullPath(configured)
            : Path.Combine(RepositoryRoot(), ".local", "importer");

    /// <summary>The configuration plus <c>ConnectionStrings:FridgeFork</c> = the Target connection (what <c>AddPersistence()</c> reads), so the AI router can read the AI configuration from the target database.</summary>
    public IConfiguration PersistenceConfiguration =>
        new ConfigurationBuilder().AddConfiguration(_configuration)
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:FridgeFork"] = _configuration.GetConnectionString("Target") })
            .Build();

    public string SourceConnectionString => Require("Source");

    public string TargetConnectionString => Require("Target");

    /// <summary>The e2e database (FridgeFork_E2E) used by the seed verb.</summary>
    public string E2eConnectionString => Require("E2E");

    private string Require(string name)
    {
        var value = _configuration.GetConnectionString(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"The connection string 'ConnectionStrings:{name}' is not configured.");
        }

        return value;
    }

    /// <summary>The repository root (the folder holding FridgeFork.sln), searched upwards from the current directory.</summary>
    public static string RepositoryRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "FridgeFork.sln")))
                {
                    return dir.FullName;
                }
            }
        }

        return Directory.GetCurrentDirectory();
    }
}

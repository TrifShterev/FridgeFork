using System.Reflection;

namespace FridgeFork.ArchitectureTests;

/// <summary>
/// The production layers and where their compiled assembly and project file live.
/// </summary>
internal static class Layers
{
    public const string DomainName = "FridgeFork.Domain";
    public const string ApplicationName = "FridgeFork.Application";
    public const string InfrastructureName = "FridgeFork.Infrastructure";
    public const string ApiName = "FridgeFork.Api";
    public const string ImporterName = "FridgeFork.Importer";

    public static readonly string[] All = [DomainName, ApplicationName, InfrastructureName, ApiName, ImporterName];

    public static Assembly Domain => typeof(FridgeFork.Domain.AssemblyMarker).Assembly;

    public static Assembly Application => typeof(FridgeFork.Application.AssemblyMarker).Assembly;

    public static Assembly Infrastructure => typeof(FridgeFork.Infrastructure.AssemblyMarker).Assembly;

    // Api and Importer both declare a top-level Program, so they are loaded by name.
    public static Assembly Api => Assembly.Load(new AssemblyName(ApiName));

    public static Assembly Importer => Assembly.Load(new AssemblyName(ImporterName));

    public static Assembly ByName(string name) => name switch
    {
        DomainName => Domain,
        ApplicationName => Application,
        InfrastructureName => Infrastructure,
        ApiName => Api,
        ImporterName => Importer,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown layer."),
    };

    public static string RepoRoot { get; } = FindRepoRoot();

    public static string ProjectDirectory(string name) => Path.Combine(RepoRoot, "src", name);

    public static string ProjectFile(string name) => Path.Combine(ProjectDirectory(name), name + ".csproj");

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "FridgeFork.sln")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException(
            $"FridgeFork.sln not found above '{AppContext.BaseDirectory}'. Run the tests from the repository.");
    }
}

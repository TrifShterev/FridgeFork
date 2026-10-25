using System.Text.Json;
using System.Xml.Linq;

namespace FridgeFork.ArchitectureTests;

/// <summary>
/// What a production project declares (its .csproj) and what NuGet resolved for it (obj/project.assets.json,
/// which includes transitive packages).
/// </summary>
internal sealed record ProjectFile(
    string Name,
    string Sdk,
    string? OutputType,
    IReadOnlySet<string> ProjectReferences,
    IReadOnlySet<string> PackageReferences,
    IReadOnlySet<string> FrameworkReferences)
{
    public bool IsExecutable =>
        string.Equals(OutputType, "Exe", StringComparison.OrdinalIgnoreCase)
        || string.Equals(OutputType, "WinExe", StringComparison.OrdinalIgnoreCase)
        || Sdk.Equals("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase);

    public static ProjectFile Load(string name)
    {
        var path = Layers.ProjectFile(name);
        File.Exists(path).ShouldBeTrue($"Project file not found: {path}");

        var root = XDocument.Load(path).Root!;
        var items = root.Descendants().ToList();

        static HashSet<string> Includes(IEnumerable<XElement> elements, string itemName, Func<string, string> map) =>
            elements
                .Where(e => e.Name.LocalName == itemName)
                .Select(e => (string?)e.Attribute("Include"))
                .OfType<string>()
                .Select(map)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return new ProjectFile(
            name,
            (string?)root.Attribute("Sdk") ?? string.Empty,
            items.FirstOrDefault(e => e.Name.LocalName == "OutputType")?.Value.Trim(),
            Includes(items, "ProjectReference", include => Path.GetFileNameWithoutExtension(include.Replace('\\', '/'))),
            Includes(items, "PackageReference", include => include),
            Includes(items, "FrameworkReference", include => include));
    }

    /// <summary>
    /// Every NuGet package in the project's restored graph, direct and transitive.
    /// </summary>
    public static IReadOnlySet<string> ResolvedPackages(string name) =>
        ReadAssets(name, assets => assets.RootElement.GetProperty("libraries")
            .EnumerateObject()
            .Where(library => library.Value.GetProperty("type").GetString() == "package")
            .Select(library => library.Name.Split('/')[0])
            .ToHashSet(StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Shared frameworks the project targets besides Microsoft.NETCore.App (e.g. Microsoft.AspNetCore.App).
    /// </summary>
    public static IReadOnlySet<string> ResolvedFrameworkReferences(string name) =>
        ReadAssets(name, assets =>
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var framework in assets.RootElement.GetProperty("project").GetProperty("frameworks").EnumerateObject())
            {
                if (framework.Value.TryGetProperty("frameworkReferences", out var references))
                {
                    result.UnionWith(references.EnumerateObject().Select(r => r.Name));
                }
            }

            return result;
        });

    private static T ReadAssets<T>(string name, Func<JsonDocument, T> read)
    {
        var path = Path.Combine(Layers.ProjectDirectory(name), "obj", "project.assets.json");
        File.Exists(path).ShouldBeTrue($"Restore output not found: {path}. Run `dotnet restore FridgeFork.sln` first.");

        using var assets = JsonDocument.Parse(File.ReadAllText(path));
        return read(assets);
    }
}

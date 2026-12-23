using FridgeFork.Application.Nutrition;

namespace FridgeFork.Infrastructure.Persistence;

/// <summary>
/// The yield factors of the final-weight estimate, read from <c>db/catalogue/cooking-yields.json</c>. The file is embedded in this assembly
/// (db/ is not deployed) by the <c>EmbeddedResource</c> item of FridgeFork.Infrastructure.csproj.
/// </summary>
public static class CookingYieldTableLoader
{
    public const string ResourceName = "FridgeFork.Nutrition.CookingYields.json";

    public static CookingYieldTable Load()
    {
        using var stream = typeof(CookingYieldTableLoader).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(
                $"The embedded resource '{ResourceName}' is missing from {typeof(CookingYieldTableLoader).Assembly.GetName().Name}. " +
                $"FridgeFork.Infrastructure.csproj must embed db/catalogue/cooking-yields.json with LogicalName=\"{ResourceName}\".");
        using var reader = new StreamReader(stream);
        return CookingYieldTable.Parse(reader.ReadToEnd());
    }
}

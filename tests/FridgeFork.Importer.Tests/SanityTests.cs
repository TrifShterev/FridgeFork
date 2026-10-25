using System.Reflection;

namespace FridgeFork.Importer.Tests;

/// <summary>
/// Placeholder until domain-data's mapping code lands (Wave 1.3): quantity parser, instruction
/// splitter, name normaliser and the idempotent `load`. Proves the project builds and can load the importer.
/// </summary>
public sealed class SanityTests
{
    [Fact]
    public void ImporterAssembly_IsLoadable_AndIsAConsoleEntryPoint()
    {
        var assembly = Assembly.Load(new AssemblyName("FridgeFork.Importer"));

        assembly.EntryPoint.ShouldNotBeNull();
    }
}

namespace FridgeFork.ArchitectureTests;

/// <summary>
/// The manual vision benchmark (tests/FridgeFork.Vision.Benchmark) makes real AI calls. It must stay out of the solution, so
/// dotnet test and CI never build or run it, and it must keep its environment switch.
/// </summary>
public sealed class VisionBenchmarkIsolationTests
{
    private const string ProjectFolder = "FridgeFork.Vision.Benchmark";
    private const string EnableVariable = "FRIDGEFORK_VISION_BENCHMARK";

    private static string RepoRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FridgeFork.sln")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new DirectoryNotFoundException("FridgeFork.sln was not found above the test output.");
        }
    }

    [Fact]
    public void TheBenchmark_IsNotInTheSolution()
    {
        var solution = File.ReadAllText(Path.Combine(RepoRoot, "FridgeFork.sln"));

        solution.ShouldNotContain(ProjectFolder);
    }

    [Fact]
    public void TheBenchmark_RefusesToRun_WithoutTheEnvironmentSwitch()
    {
        var program = File.ReadAllText(Path.Combine(RepoRoot, "tests", ProjectFolder, "Program.cs"));

        program.ShouldContain(EnableVariable);
        program.ShouldContain("!= \"1\"");
    }

    [Fact]
    public void TheBenchmark_HasItsOwnBuildProps_SoTheTestPropsDoNotApply()
    {
        var props = File.ReadAllText(Path.Combine(RepoRoot, "tests", ProjectFolder, "Directory.Build.props"));

        props.ShouldNotContain("IsTestProject");
        props.ShouldNotContain("PackageReference");
        props.ShouldContain("Directory.Build.props");
    }
}

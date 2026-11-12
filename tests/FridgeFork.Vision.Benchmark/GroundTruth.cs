using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FridgeFork.Vision.Benchmark;

/// <summary>One photo of <c>ground-truth.json</c>. <c>File</c> is relative to the dataset folder.</summary>
internal sealed class GroundTruthImage
{
    public string File { get; set; } = "";

    public string Scene { get; set; } = "";

    public string SceneKind { get; set; } = "";

    public bool HasFood { get; set; }

    public List<TruthItem> Items { get; set; } = [];
}

/// <summary>One labelled product. <c>Certainty</c> is <c>clear</c> or <c>partial</c>.</summary>
internal sealed class TruthItem
{
    public string Name { get; set; } = "";

    public List<string> Aliases { get; set; } = [];

    public string Certainty { get; set; } = "clear";
}

internal sealed class GroundTruthFile
{
    public int Version { get; set; }

    public List<GroundTruthImage> Images { get; set; } = [];
}

/// <summary>Reads the labels, applies the filters, and checks that every selected photo is on disk before any call is made.</summary>
internal static class GroundTruthLoader
{
    public const string FileName = "ground-truth.json";

    /// <summary>The scene kinds in report order.</summary>
    public static readonly IReadOnlyList<string> SceneKindOrder =
        ["home_table", "home_fridge_open", "package", "shop", "close_up", "toy", "closed_or_kitchen", "other"];

    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    public static async Task<IReadOnlyList<GroundTruthImage>> LoadAsync(
        string datasetDir,
        string? filesGlob,
        int? subset,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(datasetDir, FileName);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"The dataset file is missing: {path}");
        }

        // A stream read copes with the UTF-8 byte order mark that the labelling tool wrote.
        GroundTruthFile? file;
        await using (var stream = File.OpenRead(path))
        {
            file = await JsonSerializer.DeserializeAsync<GroundTruthFile>(stream, ReadOptions, cancellationToken);
        }

        if (file is null || file.Images.Count == 0)
        {
            throw new InvalidDataException($"{path} has no images.");
        }

        Validate(file.Images);

        IEnumerable<GroundTruthImage> selected = file.Images;
        if (filesGlob is not null)
        {
            var pattern = GlobToRegex(filesGlob);
            selected = selected.Where(image => pattern.IsMatch(image.File.Replace('\\', '/')));
        }

        var list = selected.ToList();
        if (subset is { } perScene)
        {
            list = FirstPerSceneKind(list, perScene);
        }

        if (list.Count == 0)
        {
            throw new InvalidDataException("No image matches the filters (--files / --subset).");
        }

        var missing = list.Where(image => !File.Exists(Path.Combine(datasetDir, image.File))).Select(image => image.File).ToList();
        if (missing.Count > 0)
        {
            throw new FileNotFoundException($"{missing.Count} selected photo(s) are missing, for example {missing[0]}.");
        }

        return list;
    }

    /// <summary>The first <paramref name="perSceneKind"/> images of each scene kind, in ground-truth order (deterministic).</summary>
    public static List<GroundTruthImage> FirstPerSceneKind(IReadOnlyList<GroundTruthImage> images, int perSceneKind)
    {
        var taken = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new List<GroundTruthImage>();
        foreach (var image in images)
        {
            taken.TryGetValue(image.SceneKind, out var count);
            if (count < perSceneKind)
            {
                result.Add(image);
                taken[image.SceneKind] = count + 1;
            }
        }

        return result;
    }

    /// <summary>A small glob: <c>*</c> (no slash), <c>**/</c> (any folders), <c>?</c>. Case-insensitive, forward slashes.</summary>
    public static Regex GlobToRegex(string glob)
    {
        var normalised = glob.Replace('\\', '/');
        var pattern = new StringBuilder("\\A");
        for (var i = 0; i < normalised.Length; i++)
        {
            var c = normalised[i];
            if (c == '*' && i + 1 < normalised.Length && normalised[i + 1] == '*')
            {
                pattern.Append(".*");
                i++;
                if (i + 1 < normalised.Length && normalised[i + 1] == '/')
                {
                    i++;
                }
            }
            else if (c == '*')
            {
                pattern.Append("[^/]*");
            }
            else if (c == '?')
            {
                pattern.Append("[^/]");
            }
            else
            {
                pattern.Append(Regex.Escape(c.ToString()));
            }
        }

        pattern.Append("\\z");
        return new Regex(pattern.ToString(), RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    }

    private static void Validate(IEnumerable<GroundTruthImage> images)
    {
        foreach (var image in images)
        {
            if (string.IsNullOrWhiteSpace(image.File) || string.IsNullOrWhiteSpace(image.SceneKind))
            {
                throw new InvalidDataException("An image in the ground truth has no file or no sceneKind.");
            }

            foreach (var item in image.Items)
            {
                if (string.IsNullOrWhiteSpace(item.Name))
                {
                    throw new InvalidDataException($"{image.File}: an item has no name.");
                }

                if (item.Certainty is not ("clear" or "partial"))
                {
                    throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"{image.File}: certainty '{item.Certainty}' is not clear or partial."));
                }
            }
        }
    }
}

/// <summary>Finds the repository root (the folder with FridgeFork.sln), so default paths work from any working folder.</summary>
internal static class RepoPaths
{
    public static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FridgeFork.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("FridgeFork.sln was not found above the current folder. Run the benchmark from inside the repository.");
    }
}

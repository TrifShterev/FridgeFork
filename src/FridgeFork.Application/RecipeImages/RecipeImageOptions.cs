using FridgeFork.Application.Abstractions.Storage;
using FridgeFork.Application.Translation;

namespace FridgeFork.Application.RecipeImages;

/// <summary>
/// The <c>RecipeImages</c> configuration section: the background worker that finds a CC0 stock photo for every recipe
/// without one. It is off by default (<see cref="Enabled"/>), off in the Testing environment and on in Development; in
/// production it stays off until it runs as a single-replica job.
/// </summary>
public sealed class RecipeImageOptions
{
    public const string SectionName = "RecipeImages";

    /// <summary>Runs the worker at all.</summary>
    public bool Enabled { get; set; }

    /// <summary>Recipes looked at per cycle step and sent to the picker in one call (1..20).</summary>
    public int BatchSize { get; set; } = 20;

    /// <summary>Candidate photos shortlisted per recipe (1..10).</summary>
    public int ShortlistSize { get; set; } = 5;

    /// <summary>The least shortlist score (0..1: the share of the title's weight that the photo covers) to be a candidate.</summary>
    public double MinShortlistScore { get; set; } = 0.5;

    /// <summary>The pause after each download, to be polite to the photo source.</summary>
    public TimeSpan ThrottleDelay { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>The sleep when the queue is empty: nothing pending, or only recipes the picker left undecided in this run.</summary>
    public TimeSpan IdleInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>The sleep when a run stopped at <see cref="MaxRecipesPerRun"/> with work probably left (default 30 minutes).</summary>
    public TimeSpan RunCooldown { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>A recipe marked NoMatch or Failed is searched again after this long.</summary>
    public TimeSpan RetryNoMatchAfter { get; set; } = TimeSpan.FromDays(30);

    /// <summary>The most recipes handled per run (a run that stops here sleeps <see cref="RunCooldown"/>).</summary>
    public int MaxRecipesPerRun { get; set; } = 500;

    /// <summary>The FoodiesFeed source.</summary>
    public FoodiesFeedOptions FoodiesFeed { get; set; } = new();

    /// <summary>The stock-photo search APIs (Pixabay; later Pexels and Openverse).</summary>
    public PhotoSearchOptions Search { get; set; } = new();

    /// <summary>
    /// Every host the downloader may fetch image files from (the SSRF allow list): the FoodiesFeed hosts, plus the hosts of each
    /// search source that is in use (<see cref="PhotoSearchOptions.Enabled"/> and the source configured: Pixabay with its key,
    /// Wikimedia with <see cref="WikimediaOptions.Enabled"/>).
    /// </summary>
    public IReadOnlyList<string> AllowedDownloadHosts()
    {
        var hosts = new List<string>(FoodiesFeed?.AllowedImageHosts ?? []);
        if (Search is { Enabled: true, Pixabay: { IsConfigured: true } pixabay })
        {
            hosts.AddRange(pixabay.AllowedImageHosts ?? []);
        }

        if (Search is { Enabled: true, Wikimedia: { Enabled: true } wikimedia })
        {
            hosts.AddRange(wikimedia.EffectiveAllowedImageHosts());
        }

        return [.. hosts.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];
    }
}

/// <summary>The names of the photo search sources (<see cref="IPhotoSearchSource.Name"/>, <c>RecipeImages:Search:Order</c>).</summary>
public static class PhotoSearchSourceNames
{
    public const string Pixabay = "pixabay";

    public const string Wikimedia = "wikimedia";

    /// <summary>Every source name the code knows, in the default order (a planned one is added here when it is built).</summary>
    public static IReadOnlyList<string> All { get; } = [Pixabay, Wikimedia];

    /// <summary>
    /// The search source a photo slug comes from, by its "{source}-" prefix (<c>wikimedia-123</c> → "wikimedia"); null for a
    /// slug of no search source (a FoodiesFeed photo).
    /// </summary>
    public static string? OfSlug(string? slug) =>
        string.IsNullOrEmpty(slug)
            ? null
            : All.FirstOrDefault(name => slug.Length > name.Length + 1
                && slug.StartsWith(name, StringComparison.Ordinal)
                && slug[name.Length] == '-');
}

/// <summary>
/// The <c>RecipeImages:Search</c> section: stock-photo search APIs that add candidates to the FoodiesFeed shortlist. Off by
/// default; on in Development. Pixabay is used only when its API key is configured (user-secrets or an environment
/// variable, never the repo); Wikimedia Commons needs no key and is used when <see cref="WikimediaOptions.Enabled"/>.
/// </summary>
public sealed class PhotoSearchOptions
{
    /// <summary>Searches at all.</summary>
    public bool Enabled { get; set; }

    /// <summary>The most candidates one source adds per recipe (1..10), after re-scoring against the title.</summary>
    public int PerSourceMax { get; set; } = 5;

    /// <summary>The least re-scored shortlist score (0..1) for a search hit to be a candidate.</summary>
    public double MinScore { get; set; } = 0.35;

    /// <summary>
    /// The order the sources are asked in (names from <see cref="PhotoSearchSourceNames"/>; repeats ignored). Empty means
    /// every configured source in the default order ("pixabay", "wikimedia"). Kept empty in code because the configuration binder appends
    /// to an array default instead of replacing it.
    /// </summary>
    public string[] Order { get; set; } = [];

    /// <summary>Pixabay.</summary>
    public PixabayOptions Pixabay { get; set; } = new();

    /// <summary>Wikimedia Commons.</summary>
    public WikimediaOptions Wikimedia { get; set; } = new();

    /// <summary>The effective source order: <see cref="Order"/> without repeats, or every known source when it is empty.</summary>
    public IReadOnlyList<string> EffectiveOrder() =>
        Order is { Length: > 0 }
            ? [.. Order.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)]
            : PhotoSearchSourceNames.All;
}

/// <summary>The <c>RecipeImages:Search:Pixabay</c> section.</summary>
public sealed class PixabayOptions
{
    /// <summary>The API key (user-secrets <c>RecipeImages:Search:Pixabay:ApiKey</c>; never in the repo, never logged). Unset: the source is not registered.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Requests allowed per <see cref="Window"/> (1..100; Pixabay allows 100 per 60 s).</summary>
    public int RequestsPerWindow { get; set; } = 90;

    /// <summary>The sliding window of <see cref="RequestsPerWindow"/>.</summary>
    public TimeSpan Window { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The most photos downloaded from Pixabay per UTC day (Pixabay forbids systematic mass downloads).</summary>
    public int MaxDownloadsPerDay { get; set; } = 1500;

    /// <summary>The only hosts Pixabay page and image URLs may be on (https only): the SSRF guard. Set in appsettings.json.</summary>
    public string[] AllowedImageHosts { get; set; } = [];

    /// <summary>True when an API key is set.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);
}

/// <summary>
/// The <c>RecipeImages:Search:Wikimedia</c> section: Wikimedia Commons file search (no API key; only freely licensed files
/// usable commercially are kept: CC0, public domain, CC BY, CC BY-SA).
/// </summary>
public sealed class WikimediaOptions
{
    /// <summary>The host of the original files (one of <see cref="DefaultImageHosts"/>).</summary>
    public const string DefaultImageHost = "upload.wikimedia.org";

    /// <summary>The host the API's <c>thumburl</c> points to (one of <see cref="DefaultImageHosts"/>).</summary>
    public const string ThumbImageHost = "thumb.wikimedia.org";

    /// <summary>The image hosts used when <see cref="AllowedImageHosts"/> is empty: the originals and the thumbnails.</summary>
    public static IReadOnlyList<string> DefaultImageHosts { get; } = [DefaultImageHost, ThumbImageHost];

    /// <summary>Registers and uses the source (off by default; on in Development).</summary>
    public bool Enabled { get; set; }

    /// <summary>Requests allowed per <see cref="Window"/> (1..200).</summary>
    public int RequestsPerWindow { get; set; } = 60;

    /// <summary>The sliding window of <see cref="RequestsPerWindow"/>.</summary>
    public TimeSpan Window { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The most photos downloaded from Wikimedia per UTC day.</summary>
    public int MaxDownloadsPerDay { get; set; } = 2000;

    /// <summary>
    /// The only hosts Wikimedia image files may be on (https only): the SSRF guard. Empty means
    /// <see cref="DefaultImageHosts"/> (kept empty in code because the configuration binder appends to an array default).
    /// </summary>
    public string[] AllowedImageHosts { get; set; } = [];

    /// <summary>
    /// The User-Agent sent to Wikimedia, for the API and for image downloads from its hosts (its policy asks for a descriptive
    /// one with contact information; the owner may add a contact here later). Never a personal name or e-mail in the repo.
    /// </summary>
    public string UserAgent { get; set; } = "FridgeForkImageBot/1.0";

    /// <summary>The image hosts in effect: <see cref="AllowedImageHosts"/>, or <see cref="DefaultImageHosts"/> when it is empty.</summary>
    public IReadOnlyList<string> EffectiveAllowedImageHosts() =>
        AllowedImageHosts is { Length: > 0 } hosts
            ? [.. hosts.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim())]
            : DefaultImageHosts;
}

/// <summary>The <c>RecipeImages:FoodiesFeed</c> section.</summary>
public sealed class FoodiesFeedOptions
{
    /// <summary>The https address of the sitemap index.</summary>
    public string SitemapIndexUrl { get; set; } = "https://www.foodiesfeed.com/sitemap.xml";

    /// <summary>Only page URLs under this path of the site host are photos.</summary>
    public string PhotoPagePathPrefix { get; set; } = "/free-food-photo/";

    /// <summary>The only hosts image files are downloaded from (https only): the SSRF guard.</summary>
    public string[] AllowedImageHosts { get; set; } = [];

    /// <summary>The honest User-Agent of the bot (no personal contact data).</summary>
    public string UserAgent { get; set; } = "FridgeForkImageBot/1.0";

    /// <summary>How long a loaded photo catalogue is used before it is fetched again.</summary>
    public TimeSpan CatalogTtl { get; set; } = TimeSpan.FromHours(12);

    /// <summary>The largest image file accepted, in bytes.</summary>
    public long MaxImageBytes { get; set; } = 20 * 1024 * 1024;

    /// <summary>The time limit of one request to the source.</summary>
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>Checks <see cref="RecipeImageOptions"/> (used with <c>ValidateOnStart</c>).</summary>
public static class RecipeImageOptionsValidator
{
    /// <summary>The problems of <paramref name="options"/>; empty when valid.</summary>
    public static IReadOnlyList<string> Validate(RecipeImageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = new List<string>();

        if (options.BatchSize is < 1 or > PhotoPickLimits.MaxBatchRecipes)
        {
            errors.Add($"RecipeImages:BatchSize must be between 1 and {PhotoPickLimits.MaxBatchRecipes}.");
        }

        if (options.ShortlistSize is < 1 or > PhotoPickLimits.MaxCandidates)
        {
            errors.Add($"RecipeImages:ShortlistSize must be between 1 and {PhotoPickLimits.MaxCandidates}.");
        }

        if (double.IsNaN(options.MinShortlistScore) || options.MinShortlistScore is < 0 or > 1)
        {
            errors.Add("RecipeImages:MinShortlistScore must be between 0 and 1.");
        }

        if (options.ThrottleDelay < TimeSpan.Zero)
        {
            errors.Add("RecipeImages:ThrottleDelay must not be negative.");
        }

        if (options.IdleInterval <= TimeSpan.Zero || options.IdleInterval > TimeSpan.FromDays(30))
        {
            errors.Add("RecipeImages:IdleInterval must be positive and at most 30 days.");
        }

        if (options.RunCooldown <= TimeSpan.Zero || options.RunCooldown > TimeSpan.FromDays(30))
        {
            errors.Add("RecipeImages:RunCooldown must be positive and at most 30 days.");
        }

        if (options.RetryNoMatchAfter <= TimeSpan.Zero)
        {
            errors.Add("RecipeImages:RetryNoMatchAfter must be positive.");
        }

        if (options.MaxRecipesPerRun < 1)
        {
            errors.Add("RecipeImages:MaxRecipesPerRun must be positive.");
        }

        var source = options.FoodiesFeed;
        if (source is null)
        {
            errors.Add("RecipeImages:FoodiesFeed is missing.");
            return errors;
        }

        if (!Uri.TryCreate(source.SitemapIndexUrl, UriKind.Absolute, out var sitemap) || sitemap.Scheme != Uri.UriSchemeHttps)
        {
            errors.Add("RecipeImages:FoodiesFeed:SitemapIndexUrl must be an absolute https URL.");
        }

        if (string.IsNullOrWhiteSpace(source.PhotoPagePathPrefix) || !source.PhotoPagePathPrefix.StartsWith('/'))
        {
            errors.Add("RecipeImages:FoodiesFeed:PhotoPagePathPrefix must start with '/'.");
        }

        if (source.AllowedImageHosts is not { Length: > 0 } || source.AllowedImageHosts.Any(h => string.IsNullOrWhiteSpace(h) || h.Contains('/', StringComparison.Ordinal)))
        {
            errors.Add("RecipeImages:FoodiesFeed:AllowedImageHosts must list at least one host name (no scheme or path).");
        }

        if (string.IsNullOrWhiteSpace(source.UserAgent))
        {
            errors.Add("RecipeImages:FoodiesFeed:UserAgent must not be empty.");
        }

        if (source.CatalogTtl <= TimeSpan.Zero)
        {
            errors.Add("RecipeImages:FoodiesFeed:CatalogTtl must be positive.");
        }

        if (source.MaxImageBytes < 1 || source.MaxImageBytes > ImageLimits.MaxRecipePhotoBytes)
        {
            errors.Add($"RecipeImages:FoodiesFeed:MaxImageBytes must be between 1 and {ImageLimits.MaxRecipePhotoBytes}.");
        }

        if (source.RequestTimeout <= TimeSpan.Zero)
        {
            errors.Add("RecipeImages:FoodiesFeed:RequestTimeout must be positive.");
        }

        ValidateSearch(options.Search, errors);
        return errors;
    }

    private static void ValidateSearch(PhotoSearchOptions? search, List<string> errors)
    {
        if (search is null)
        {
            errors.Add("RecipeImages:Search is missing.");
            return;
        }

        if (search.PerSourceMax is < 1 or > PhotoPickLimits.MaxCandidates)
        {
            errors.Add($"RecipeImages:Search:PerSourceMax must be between 1 and {PhotoPickLimits.MaxCandidates}.");
        }

        if (double.IsNaN(search.MinScore) || search.MinScore is < 0 or > 1)
        {
            errors.Add("RecipeImages:Search:MinScore must be between 0 and 1.");
        }

        if ((search.Order ?? []).Any(n => !PhotoSearchSourceNames.All.Contains(n?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase)))
        {
            errors.Add($"RecipeImages:Search:Order may only list {string.Join(", ", PhotoSearchSourceNames.All)}.");
        }

        var pixabay = search.Pixabay;
        if (pixabay is null)
        {
            errors.Add("RecipeImages:Search:Pixabay is missing.");
            return;
        }

        if (pixabay.RequestsPerWindow is < 1 or > 100)
        {
            errors.Add("RecipeImages:Search:Pixabay:RequestsPerWindow must be between 1 and 100.");
        }

        if (pixabay.Window <= TimeSpan.Zero || pixabay.Window > TimeSpan.FromHours(1))
        {
            errors.Add("RecipeImages:Search:Pixabay:Window must be positive and at most 1 hour.");
        }

        if (pixabay.MaxDownloadsPerDay < 0)
        {
            errors.Add("RecipeImages:Search:Pixabay:MaxDownloadsPerDay must not be negative.");
        }

        var hosts = pixabay.AllowedImageHosts ?? [];
        if (hosts.Any(h => string.IsNullOrWhiteSpace(h) || h.Contains('/', StringComparison.Ordinal) || h.Contains(':', StringComparison.Ordinal)))
        {
            errors.Add("RecipeImages:Search:Pixabay:AllowedImageHosts must list host names only (no scheme, port or path).");
        }

        if (search.Enabled && pixabay.IsConfigured && hosts.Length == 0)
        {
            errors.Add("RecipeImages:Search:Pixabay:AllowedImageHosts must list at least one host when the Pixabay key is set.");
        }

        ValidateWikimedia(search.Wikimedia, errors);
    }

    private static void ValidateWikimedia(WikimediaOptions? wikimedia, List<string> errors)
    {
        if (wikimedia is null)
        {
            errors.Add("RecipeImages:Search:Wikimedia is missing.");
            return;
        }

        if (wikimedia.RequestsPerWindow is < 1 or > 200)
        {
            errors.Add("RecipeImages:Search:Wikimedia:RequestsPerWindow must be between 1 and 200.");
        }

        if (wikimedia.Window <= TimeSpan.Zero || wikimedia.Window > TimeSpan.FromHours(1))
        {
            errors.Add("RecipeImages:Search:Wikimedia:Window must be positive and at most 1 hour.");
        }

        if (wikimedia.MaxDownloadsPerDay < 0)
        {
            errors.Add("RecipeImages:Search:Wikimedia:MaxDownloadsPerDay must not be negative.");
        }

        if ((wikimedia.AllowedImageHosts ?? []).Any(h => string.IsNullOrWhiteSpace(h) || h.Contains('/', StringComparison.Ordinal) || h.Contains(':', StringComparison.Ordinal)))
        {
            errors.Add("RecipeImages:Search:Wikimedia:AllowedImageHosts must list host names only (no scheme, port or path).");
        }

        if (string.IsNullOrWhiteSpace(wikimedia.UserAgent) || wikimedia.UserAgent.Length > 200 || wikimedia.UserAgent.Any(char.IsControl))
        {
            errors.Add("RecipeImages:Search:Wikimedia:UserAgent must be a single line of 1 to 200 characters.");
        }
    }
}

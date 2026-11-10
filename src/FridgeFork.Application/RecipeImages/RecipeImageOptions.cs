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

        return errors;
    }
}

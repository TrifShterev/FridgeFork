namespace FridgeFork.Application.RecipeImages;

/// <summary>
/// The stock-photo catalogue (port; implemented by <c>Infrastructure/Storage/FoodiesFeed</c> from the public image
/// sitemap). Singleton. Streams every usable photo: https image URLs on an allowed host and page URLs on the configured site
/// only. Throws on a transport failure; the caller retries with back-off.
/// </summary>
public interface IPhotoCatalogSource
{
    /// <summary>Streams the photos of the catalogue.</summary>
    IAsyncEnumerable<StockPhoto> StreamPhotosAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Downloads one photo file with a hard size limit (port; implemented by <c>Infrastructure/Storage/FoodiesFeed</c>).
/// Singleton.
/// </summary>
public interface IPhotoDownloader
{
    /// <summary>
    /// Downloads <paramref name="imageUrl"/> into memory. Throws <see cref="PhotoDownloadException"/> for an address that is
    /// not allowed (not https, host not allowed), a response that is not an image, or one larger than
    /// <paramref name="maxBytes"/> (by its declared length or while reading); <see cref="PhotoSourceThrottledException"/> when
    /// the image host answered 429 (never retried; Retry-After honoured, default 60 s, at most 1 h); other failures surface
    /// as the transport's exceptions. The caller disposes the returned stream.
    /// </summary>
    Task<Stream> DownloadAsync(Uri imageUrl, long maxBytes, CancellationToken cancellationToken);
}

/// <summary>
/// A stock-photo search API (port; Pixabay and Wikimedia Commons are implemented in <c>Infrastructure/Storage/PhotoSearch</c>;
/// Pexels and Openverse are planned siblings). Singleton. A source is registered only when it is configured (Pixabay: its API
/// key is set; Wikimedia: <c>Search:Wikimedia:Enabled</c>), so the worker may see zero sources.
/// <list type="bullet">
/// <item>Only photos whose page and image URLs are plain https on the source's allowed hosts are returned; every
/// <see cref="StockPhoto.Slug"/> passes <see cref="StockPhotoSlugs.IsValid"/> and is prefixed with the source name
/// (<c>pixabay-123</c>), every <see cref="StockPhoto.Title"/> is at most 200 characters and every
/// <see cref="StockPhoto.Attribution"/> at most <see cref="StockPhotoAttribution.MaxLength"/>.</item>
/// <item>Throws <see cref="PhotoSourceThrottledException"/> when the source answered 429, when its local request budget is
/// used up, or when its daily download cap (<see cref="PhotoSourceBudget"/>) is reached: the caller skips the source until
/// <see cref="PhotoSourceThrottledException.RetryAfter"/> has passed. Other failures surface as the transport's
/// exceptions.</item>
/// </list>
/// </summary>
public interface IPhotoSearchSource
{
    /// <summary>The source's short lower-case name, as used in <c>RecipeImages:Search:Order</c> (e.g. "pixabay").</summary>
    string Name { get; }

    /// <summary>Searches photos for <paramref name="query"/>; at most <paramref name="max"/> results, best first. Empty for a blank query.</summary>
    Task<IReadOnlyList<StockPhoto>> SearchAsync(string query, int max, CancellationToken ct);
}

/// <summary>A photo source refused work for now (HTTP 429 from its API or image host, the local request budget, or the daily download cap).</summary>
public sealed class PhotoSourceThrottledException : Exception
{
    /// <summary>The default wait when the source gave none.</summary>
    public static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromSeconds(60);

    public PhotoSourceThrottledException()
        : this(DefaultRetryAfter)
    {
    }

    public PhotoSourceThrottledException(string message)
        : this(message, DefaultRetryAfter)
    {
    }

    public PhotoSourceThrottledException(string message, Exception innerException)
        : base(message, innerException)
    {
        RetryAfter = DefaultRetryAfter;
    }

    public PhotoSourceThrottledException(TimeSpan retryAfter)
        : this("The photo source is throttled.", retryAfter)
    {
    }

    public PhotoSourceThrottledException(string message, TimeSpan retryAfter)
        : base(message)
    {
        RetryAfter = retryAfter > TimeSpan.Zero ? retryAfter : TimeSpan.FromSeconds(1);
    }

    /// <summary>How long the caller must leave the source alone (always positive).</summary>
    public TimeSpan RetryAfter { get; }
}

/// <summary>A download that the downloader refused or could not accept (not an error of the transport).</summary>
public sealed class PhotoDownloadException : Exception
{
    public PhotoDownloadException()
    {
    }

    public PhotoDownloadException(string message)
        : base(message)
    {
    }

    public PhotoDownloadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

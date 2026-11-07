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
    /// <paramref name="maxBytes"/> (by its declared length or while reading); other failures surface as the transport's
    /// exceptions. The caller disposes the returned stream.
    /// </summary>
    Task<Stream> DownloadAsync(Uri imageUrl, long maxBytes, CancellationToken cancellationToken);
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

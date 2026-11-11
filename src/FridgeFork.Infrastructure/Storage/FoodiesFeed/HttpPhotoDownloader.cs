using System.Net.Http.Headers;
using FridgeFork.Application.RecipeImages;

namespace FridgeFork.Infrastructure.Storage.FoodiesFeed;

/// <summary>
/// <see cref="IPhotoDownloader"/> over the "foodiesfeed" HTTP client. Only https URLs on an allowed image host are fetched
/// (checked again after any redirect); the response must be <c>image/*</c>; the size limit is enforced from
/// <c>Content-Length</c> and again while copying into memory, so a lying or missing length cannot make it read more;
/// reading the body has its own time limit. The allowed hosts are the union of the FoodiesFeed hosts and those of every
/// search source in use (<see cref="RecipeImageOptions.AllowedDownloadHosts"/>). Singleton.
/// </summary>
public sealed class HttpPhotoDownloader(IHttpClientFactory clients, RecipeImageOptions options) : IPhotoDownloader
{
    private readonly IReadOnlyList<string> _allowedHosts = options.AllowedDownloadHosts();

    public async Task<Stream> DownloadAsync(Uri imageUrl, long maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(imageUrl);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 1);

        var allowedHosts = _allowedHosts;
        if (!FoodiesFeedUrlRules.IsAllowedImageUrl(imageUrl, allowedHosts))
        {
            throw new PhotoDownloadException("The image address is not https on an allowed host.");
        }

        using var client = clients.CreateClient(FoodiesFeedSitemapSource.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, imageUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        if (!FoodiesFeedUrlRules.IsAllowedImageUrl(response.RequestMessage?.RequestUri, allowedHosts))
        {
            throw new PhotoDownloadException("The image request was redirected to a host that is not allowed.");
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is null || !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            throw new PhotoDownloadException("The response is not an image.");
        }

        var declared = response.Content.Headers.ContentLength;
        if (declared > maxBytes)
        {
            throw new PhotoDownloadException("The image is larger than the limit.");
        }

        using var bodyTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bodyTimeout.CancelAfter(TimeSpan.FromTicks(options.FoodiesFeed.RequestTimeout.Ticks * 4));

        var buffer = new MemoryStream(declared is > 0 ? (int)Math.Min(declared.Value, maxBytes) : 0);
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(bodyTimeout.Token);
            var chunk = new byte[81920];
            long total = 0;
            int read;
            while ((read = await body.ReadAsync(chunk, bodyTimeout.Token)) > 0)
            {
                total += read;
                if (total > maxBytes)
                {
                    throw new PhotoDownloadException("The image is larger than the limit.");
                }

                buffer.Write(chunk, 0, read);
            }

            buffer.Position = 0;
            return buffer;
        }
        catch
        {
            await buffer.DisposeAsync();
            throw;
        }
    }
}

using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using FridgeFork.Application.Abstractions.Storage;
using FridgeFork.Application.Users;

namespace FridgeFork.Infrastructure.Storage;

/// <summary>
/// <see cref="IImageStore"/> on the local file system (Development and tests): one file per key under the root folder.
/// Keys are re-checked with <see cref="MediaKeys.IsValid"/> and the resolved path must stay inside the root, so a key can
/// never walk out of it. Writes go to a temporary file first and are then moved into place.
/// </summary>
public sealed class FileSystemImageStore(string rootDirectory) : IImageStore
{
    private readonly string _root = Path.GetFullPath(rootDirectory);

    public async Task PutAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken)
    {
        var path = PathOf(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllBytesAsync(temp, content.ToArray(), cancellationToken);
        File.Move(temp, path, overwrite: true);
    }

    public Task<StoredImage?> OpenAsync(string key, CancellationToken cancellationToken)
    {
        var path = PathOf(key);
        if (!File.Exists(path))
        {
            return Task.FromResult<StoredImage?>(null);
        }

        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024, FileOptions.Asynchronous);
        return Task.FromResult<StoredImage?>(new StoredImage(stream, MediaKeys.ContentTypeOf(key), stream.Length));
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        var path = PathOf(key);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    private string PathOf(string key)
    {
        if (!MediaKeys.IsValid(key))
        {
            throw new ArgumentException("Invalid media key.", nameof(key));
        }

        var path = Path.GetFullPath(Path.Combine(_root, key.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Invalid media key.", nameof(key));
        }

        return path;
    }
}

/// <summary>
/// <see cref="IImageStore"/> on Cloudflare R2 through its S3-compatible API (AWS SDK, region <c>auto</c>, path-style,
/// checksums only when required, as R2 expects). Objects are private: the API serves them through <c>GET /media/{key}</c>.
/// Not yet exercised against a live bucket; the FileSystem store is the tested default.
/// </summary>
public sealed class R2ImageStore(IAmazonS3 client, string bucket) : IImageStore
{
    public static IAmazonS3 CreateClient(R2Options options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var serviceUrl = options.ServiceUrl ?? new Uri($"https://{options.AccountId}.r2.cloudflarestorage.com");
        var config = new AmazonS3Config
        {
            ServiceURL = serviceUrl.AbsoluteUri,
            ForcePathStyle = true,
            AuthenticationRegion = "auto",
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };
        return new AmazonS3Client(new BasicAWSCredentials(options.AccessKeyId, options.SecretAccessKey), config);
    }

    public async Task PutAsync(string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken)
    {
        Check(key);
        using var stream = new MemoryStream(content.ToArray(), writable: false);
        await client.PutObjectAsync(
            new PutObjectRequest
            {
                BucketName = bucket,
                Key = key,
                InputStream = stream,
                ContentType = contentType,
                DisablePayloadSigning = true,
                AutoCloseStream = false,
            },
            cancellationToken);
    }

    public async Task<StoredImage?> OpenAsync(string key, CancellationToken cancellationToken)
    {
        Check(key);
        try
        {
            var response = await client.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = key }, cancellationToken);
            return new StoredImage(response.ResponseStream, MediaKeys.ContentTypeOf(key), response.ContentLength);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        Check(key);
        await client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = key }, cancellationToken);
    }

    private static void Check(string key)
    {
        if (!MediaKeys.IsValid(key))
        {
            throw new ArgumentException("Invalid media key.", nameof(key));
        }
    }
}

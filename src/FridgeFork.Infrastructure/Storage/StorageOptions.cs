namespace FridgeFork.Infrastructure.Storage;

/// <summary>
/// The <c>Storage</c> configuration section. <c>Storage:Provider</c> = <c>FileSystem</c> (default; Development and tests)
/// or <c>R2</c> (Cloudflare R2 over its S3-compatible API; the keys come from user-secrets / environment variables,
/// never the repo).
/// </summary>
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    public StorageProvider Provider { get; set; } = StorageProvider.FileSystem;

    /// <summary>
    /// The folder of the FileSystem store: absolute, or relative to the repo root (the folder holding
    /// <c>FridgeFork.sln</c>; else the content root). Default <c>.local/storage</c> (git-ignored).
    /// </summary>
    public string? RootDirectory { get; set; }

    /// <summary>The R2 bucket and keys (<c>Storage:R2:*</c>).</summary>
    public R2Options R2 { get; set; } = new();
}

/// <summary>Where images are stored.</summary>
public enum StorageProvider
{
    FileSystem = 0,
    R2 = 1,
}

/// <summary>The <c>Storage:R2</c> section (Cloudflare dashboard → R2 → Manage API tokens: Object Read &amp; Write on one bucket).</summary>
public sealed class R2Options
{
    /// <summary>The Cloudflare account id: the endpoint is <c>https://{AccountId}.r2.cloudflarestorage.com</c>.</summary>
    public string? AccountId { get; set; }

    /// <summary>The bucket name.</summary>
    public string? Bucket { get; set; }

    /// <summary>The API token's access key id (<c>Storage__R2__AccessKeyId</c>).</summary>
    public string? AccessKeyId { get; set; }

    /// <summary>The API token's secret (<c>Storage__R2__SecretAccessKey</c>).</summary>
    public string? SecretAccessKey { get; set; }

    /// <summary>Optional endpoint override (e.g. a jurisdiction endpoint); default from <see cref="AccountId"/>.</summary>
    public Uri? ServiceUrl { get; set; }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Bucket)
        && !string.IsNullOrWhiteSpace(AccessKeyId)
        && !string.IsNullOrWhiteSpace(SecretAccessKey)
        && (ServiceUrl is not null || !string.IsNullOrWhiteSpace(AccountId));
}

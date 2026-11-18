using FridgeFork.Application.Abstractions.Storage;
using FridgeFork.Infrastructure.Email;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Storage;

/// <summary>The application-api DI seam for <c>Infrastructure/Storage</c>.</summary>
public static class StorageServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IImageProcessor"/> (SkiaSharp) and <see cref="IImageStore"/> by <c>Storage:Provider</c>:
    /// <c>FileSystem</c> (default; <c>.local/storage</c> under the repo root) or <c>R2</c> (requires <c>Storage:R2:*</c>;
    /// checked at start-up). Both are singletons, created when first used: registering touches no file and no network.
    /// </summary>
    public static IServiceCollection AddStorage(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        services.AddOptions<StorageOptions>()
            .Bind(configuration.GetSection(StorageOptions.SectionName))
            .Validate(o => Enum.IsDefined(o.Provider), "Storage:Provider must be FileSystem or R2.")
            .Validate(o => o.Provider != StorageProvider.R2 || o.R2.IsConfigured,
                "Storage:Provider is R2 but Storage:R2 (AccountId or ServiceUrl, Bucket, AccessKeyId, SecretAccessKey) is incomplete.")
            .ValidateOnStart();

        // One processor serves both ports (avatars / recipe photos, and SnapMyFridge photos, which never leave memory).
        services.TryAddSingleton<SkiaImageProcessor>();
        services.TryAddSingleton<IImageProcessor>(provider => provider.GetRequiredService<SkiaImageProcessor>());
        services.TryAddSingleton<IScanPhotoProcessor>(provider => provider.GetRequiredService<SkiaImageProcessor>());
        services.TryAddSingleton<IImageStore>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<StorageOptions>>().Value;
            return options.Provider == StorageProvider.R2
                ? new R2ImageStore(R2ImageStore.CreateClient(options.R2), options.R2.Bucket!)
                : new FileSystemImageStore(ResolveRoot(options.RootDirectory, environment.ContentRootPath));
        });

        return services;
    }

    /// <summary>The FileSystem root: absolute as configured, else under the repo root (default <c>.local/storage</c>).</summary>
    public static string ResolveRoot(string? configured, string contentRoot) =>
        EmailServiceCollectionExtensions.ResolvePickupDirectory(
            string.IsNullOrWhiteSpace(configured) ? Path.Combine(".local", "storage") : configured,
            contentRoot);
}

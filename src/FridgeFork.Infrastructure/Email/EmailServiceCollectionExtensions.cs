using FridgeFork.Application.Abstractions.Email;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Email;

/// <summary>The application-api DI seam for <c>Infrastructure/Email</c>.</summary>
public static class EmailServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IEmailSender"/> (singleton) by <c>Email:Mode</c>: <c>Pickup</c> →
    /// <see cref="PickupFolderEmailSender"/>, <c>None</c> (default) → <see cref="NullEmailSender"/>. The mode is read when
    /// the sender is first resolved (so test hosts can override it); registering touches no file.
    /// </summary>
    public static IServiceCollection AddEmail(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<EmailOptions>()
            .Bind(configuration.GetSection(EmailOptions.SectionName))
            .Validate(o => Enum.IsDefined(o.Mode), "Email:Mode must be None or Pickup.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.From) && o.From.AsSpan().IndexOfAny('\r', '\n') < 0, "Email:From must be one line.")
            .ValidateOnStart();

        services.TryAddSingleton<IEmailSender>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<EmailOptions>>().Value;
            return options.Mode switch
            {
                EmailMode.Pickup => new PickupFolderEmailSender(
                    ResolvePickupDirectory(options.PickupDirectory, environment.ContentRootPath),
                    options.From,
                    provider.GetRequiredService<TimeProvider>(),
                    provider.GetRequiredService<ILogger<PickupFolderEmailSender>>()),
                _ => new NullEmailSender(provider.GetRequiredService<ILogger<NullEmailSender>>()),
            };
        });

        return services;
    }

    /// <summary>
    /// The pickup folder: <paramref name="configured"/> when absolute; otherwise under the repo root (the nearest folder
    /// above <paramref name="contentRoot"/> holding <c>FridgeFork.sln</c>, else the content root), default
    /// <c>.local/mail</c>.
    /// </summary>
    public static string ResolvePickupDirectory(string? configured, string contentRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentRoot);
        if (!string.IsNullOrWhiteSpace(configured) && Path.IsPathFullyQualified(configured))
        {
            return Path.GetFullPath(configured);
        }

        var root = FindRepoRoot(contentRoot) ?? contentRoot;
        return Path.GetFullPath(Path.Combine(root, string.IsNullOrWhiteSpace(configured) ? Path.Combine(".local", "mail") : configured));
    }

    private static string? FindRepoRoot(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "FridgeFork.sln")))
            {
                return dir.FullName;
            }
        }

        return null;
    }
}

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
    /// Registers <see cref="IEmailSender"/> (singleton) by <c>Email:Mode</c>: <c>Smtp</c> → <see cref="SmtpEmailSender"/>
    /// (Purelymail in production), <c>Pickup</c> → <see cref="PickupFolderEmailSender"/>, <c>None</c> (default) →
    /// <see cref="NullEmailSender"/>. The mode is read when the sender is first resolved (so test hosts can override it);
    /// registering touches no file or network. Start-up fails when the options are invalid, e.g. <c>Smtp</c> without
    /// <c>Email:Smtp:Host</c>, <c>UserName</c> or <c>Password</c>.
    /// </summary>
    public static IServiceCollection AddEmail(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<EmailOptions>()
            .Bind(configuration.GetSection(EmailOptions.SectionName))
            .Validate(o => Enum.IsDefined(o.Mode), "Email:Mode must be None, Pickup or Smtp.")
            .Validate(o => IsSingleLine(o.From) && System.Net.Mail.MailAddress.TryCreate(o.From, out _),
                "Email:From must be one line holding an e-mail address (optionally 'Name <address>').")
            .Validate(o => o.Mode != EmailMode.Smtp || IsSingleLine(o.Smtp.Host),
                "Email:Smtp:Host is required when Email:Mode is Smtp.")
            .Validate(o => o.Mode != EmailMode.Smtp || IsSingleLine(o.Smtp.UserName),
                "Email:Smtp:UserName is required when Email:Mode is Smtp (user-secrets or Email__Smtp__UserName).")
            .Validate(o => o.Mode != EmailMode.Smtp || !string.IsNullOrWhiteSpace(o.Smtp.Password),
                "Email:Smtp:Password is required when Email:Mode is Smtp (user-secrets or Email__Smtp__Password).")
            .Validate(o => o.Mode != EmailMode.Smtp || (o.Smtp.Port is > 0 and <= 65535 && Enum.IsDefined(o.Smtp.Security)),
                "Email:Smtp:Port must be 1-65535 and Email:Smtp:Security SslOnConnect or StartTls.")
            .Validate(o => o.Mode != EmailMode.Smtp || o.Smtp.TimeoutSeconds is >= 1 and <= 300,
                "Email:Smtp:TimeoutSeconds must be 1-300.")
            .ValidateOnStart();

        services.TryAddSingleton<IEmailSender>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<EmailOptions>>().Value;
            return options.Mode switch
            {
                EmailMode.Smtp => new SmtpEmailSender(
                    options.From,
                    options.Smtp,
                    provider.GetRequiredService<ILogger<SmtpEmailSender>>()),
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

    private static bool IsSingleLine(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.AsSpan().IndexOfAny('\r', '\n') < 0;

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

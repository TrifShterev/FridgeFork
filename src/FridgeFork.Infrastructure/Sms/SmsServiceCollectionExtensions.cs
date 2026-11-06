using FridgeFork.Application.Abstractions.Notifications;
using FridgeFork.Infrastructure.Email;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Sms;

/// <summary>The application-api DI seam for <c>Infrastructure/Sms</c>.</summary>
public static class SmsServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="ISmsSender"/> (singleton) by <c>Sms:Mode</c>: <c>File</c> → <see cref="FileSmsSender"/>
    /// (<c>.local/sms/</c>), <c>None</c> (default) → <see cref="NullSmsSender"/>. The mode is read when the sender is first
    /// resolved (so test hosts can override it, or replace <see cref="ISmsSender"/> with a fake); registering touches no file.
    /// </summary>
    public static IServiceCollection AddSms(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<SmsOptions>()
            .Bind(configuration.GetSection(SmsOptions.SectionName))
            .Validate(o => Enum.IsDefined(o.Mode), "Sms:Mode must be None or File.")
            .ValidateOnStart();

        services.TryAddSingleton<ISmsSender>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<SmsOptions>>().Value;
            return options.Mode switch
            {
                SmsMode.File => new FileSmsSender(
                    EmailServiceCollectionExtensions.ResolvePickupDirectory(
                        string.IsNullOrWhiteSpace(options.Directory) ? Path.Combine(".local", "sms") : options.Directory,
                        environment.ContentRootPath),
                    provider.GetRequiredService<TimeProvider>(),
                    provider.GetRequiredService<ILogger<FileSmsSender>>()),
                _ => new NullSmsSender(provider.GetRequiredService<ILogger<NullSmsSender>>()),
            };
        });

        return services;
    }
}

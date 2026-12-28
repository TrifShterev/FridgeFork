using Azure.Core;
using Azure.Identity;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Auth.DataProtection;

/// <summary>
/// The <c>DataProtection</c> configuration section: how the key ring in the database (<c>DataProtectionKeys</c>) is
/// encrypted. Neither value is a secret.
/// </summary>
public sealed class KeyRingOptions
{
    public const string SectionName = "DataProtection";

    /// <summary>
    /// The Key Vault key that encrypts the key ring, <c>https://{vault}.vault.azure.net/keys/{name}</c>
    /// (<c>DataProtection__KeyVaultKeyId</c>). Leave the version out: new keys then use the newest version after a rotation,
    /// and older ones keep the version they were encrypted with. Required outside Development and Testing, where the keys
    /// are stored unencrypted when it is unset. The app's identity needs the key permissions get, wrapKey and unwrapKey.
    /// </summary>
    public string? KeyVaultKeyId { get; set; }

    /// <summary>
    /// The client id of a user-assigned managed identity (<c>DataProtection__ManagedIdentityClientId</c>). Unset = the app's
    /// system-assigned identity.
    /// </summary>
    public string? ManagedIdentityClientId { get; set; }

    /// <summary>True for an absolute <c>https://{vault}/keys/{name}[/{version}]</c> URL.</summary>
    public static bool IsValidKeyId(string? keyId) =>
        Uri.TryCreate(keyId, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Query.Length == 0
        && uri.Fragment.Length == 0
        && uri.AbsolutePath.Trim('/').Split('/') is ["keys", { Length: > 0 }] or ["keys", { Length: > 0 }, { Length: > 0 }];
}

/// <summary>
/// The one Data Protection configuration of the API. Everything that protects a token shares it: password-reset and
/// e-mail confirmation links, sign-in challenges, the external sign-in cookie and tickets, renewal links and Business
/// checkout links. The keys live in the database, so those tokens survive a restart and work on every replica.
/// </summary>
public static class DataProtectionKeyRing
{
    /// <summary>Part of every key's purpose: changing it invalidates every issued token.</summary>
    public const string ApplicationName = "FridgeFork";

    /// <summary>
    /// Keeps the key ring in <see cref="FridgeForkDbContext"/> and, when <see cref="KeyRingOptions.KeyVaultKeyId"/> is set,
    /// encrypts it with that Key Vault key through the managed identity. Nothing is read or called while registering;
    /// <see cref="AuthStartupCheck"/> fails start-up when the encryption is missing outside Development/Testing.
    /// </summary>
    internal static void AddDataProtectionKeyRing(this IServiceCollection services, IConfiguration configuration)
    {
        var builder = services.AddDataProtection()
            .SetApplicationName(ApplicationName)
            .PersistKeysToDbContext<FridgeForkDbContext>();

        var options = configuration.GetSection(KeyRingOptions.SectionName).Get<KeyRingOptions>() ?? new KeyRingOptions();
        if (!string.IsNullOrWhiteSpace(options.KeyVaultKeyId))
        {
            builder.ProtectKeysWithAzureKeyVault(options.KeyVaultKeyId.Trim(), _ => Credential(options.ManagedIdentityClientId));
        }
    }

    /// <summary>
    /// Replaces the framework's key ring preload with <see cref="DataProtectionKeyRingWarmup"/>. The framework reads the ring
    /// synchronously inside host start-up: a database that is waking up would keep the server closed for minutes (the
    /// retries of <see cref="FridgeForkSqlServer"/>), and the build-time OpenAPI run would call the database. Call it after
    /// everything that adds Data Protection itself (<c>AddAuthentication()</c> does), or the preload comes back.
    /// </summary>
    internal static void UseBackgroundKeyRingWarmup(this IServiceCollection services)
    {
        var frameworkAssembly = typeof(KeyManagementOptions).Assembly;
        for (var i = services.Count - 1; i >= 0; i--)
        {
            if (services[i] is { IsKeyedService: false } service
                && service.ServiceType == typeof(IHostedService)
                && service.ImplementationType?.Assembly == frameworkAssembly)
            {
                services.RemoveAt(i);
            }
        }

        services.AddHostedService<DataProtectionKeyRingWarmup>();
    }

    /// <summary>Throws when the configured key is not a Key Vault key URL, or (when required) when the key ring is not encrypted.</summary>
    internal static void Check(IServiceProvider services, bool encryptionRequired)
    {
        var keyId = services.GetRequiredService<IConfiguration>().GetSection(KeyRingOptions.SectionName).Get<KeyRingOptions>()?.KeyVaultKeyId;
        if (!string.IsNullOrWhiteSpace(keyId) && !KeyRingOptions.IsValidKeyId(keyId.Trim()))
        {
            throw new InvalidOperationException("DataProtection:KeyVaultKeyId must be a Key Vault key URL (https://{vault}.vault.azure.net/keys/{name}).");
        }

        // The effective options, not the setting: this is what the key manager really uses.
        if (encryptionRequired && services.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlEncryptor is null)
        {
            throw new InvalidOperationException(
                "DataProtection:KeyVaultKeyId is not configured. Outside Development and Testing the Data Protection keys must be encrypted with a Key Vault key.");
        }
    }

    private static TokenCredential Credential(string? clientId) =>
        new ManagedIdentityCredential(string.IsNullOrWhiteSpace(clientId)
            ? ManagedIdentityId.SystemAssigned
            : ManagedIdentityId.FromUserAssignedClientId(clientId.Trim()));
}

/// <summary>
/// Loads the key ring (and creates the first key) after start-up, so the first visitor does not wait for it and a missing
/// Key Vault permission shows in the log at once. It never blocks or crashes the host: a failure is logged and retried with
/// back-off (2 s doubling to 60 s). Requests that need the ring earlier load it themselves. Does nothing inside the
/// build-time OpenAPI run.
/// </summary>
internal sealed partial class DataProtectionKeyRingWarmup(
    IDataProtectionProvider dataProtection,
    TimeProvider timeProvider,
    ILogger<DataProtectionKeyRingWarmup> logger) : BackgroundService
{
    private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (AuthStartupCheck.IsOpenApiGeneration)
        {
            return;
        }

        var delay = FirstDelay;
        for (var attempt = 1; !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                // Loading is synchronous in the framework: it gets its own thread, and a stopping host does not wait for it.
                await Task.Run(LoadKeyRing, stoppingToken).WaitAsync(stoppingToken);
                LogLoaded(logger, attempt);
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A failed load must never stop the host; it is logged and retried.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogFailed(logger, ex, attempt, delay.TotalSeconds);
            }

            try
            {
                await Task.Delay(delay, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxDelay.Ticks));
        }
    }

    /// <summary>Protecting anything needs the current key, so it loads the ring and creates the first key.</summary>
    private void LoadKeyRing() => _ = dataProtection.CreateProtector("FridgeFork.KeyRingWarmup").Protect([0]);

    [LoggerMessage(Level = LogLevel.Information, Message = "Data Protection key ring loaded (attempt {Attempt})")]
    private static partial void LogLoaded(ILogger logger, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Data Protection key ring load failed (attempt {Attempt}); retrying in {DelaySeconds} s")]
    private static partial void LogFailed(ILogger logger, Exception exception, int attempt, double delaySeconds);
}

using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Infrastructure.Auth;
using FridgeFork.Infrastructure.Auth.Turnstile;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary>
/// The real API pipeline (FridgeFork.Api's Program) in-process, in a fixed ASP.NET Core environment.
/// One subclass per environment so each can be an xUnit class fixture (they need a parameterless constructor).
/// None of these touch a database; database-backed factories will take the
/// <see cref="Database.SqlServerFixture"/> connection string once AddPersistence() lands.
/// </summary>
public abstract class ApiFactory(string environment) : WebApplicationFactory<Program>
{
    public string EnvironmentName { get; } = environment;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(EnvironmentName);
        // Keep the test output readable: request logs and lifetime chatter are noise here; warnings still show.
        builder.UseSetting("Serilog:MinimumLevel:Default", "Warning");
        if (EnvironmentName == ApiEnvironments.Production)
        {
            // A Production host refuses to start while a required setting is missing or still has a local-only default
            // (DeploymentSettingsCheck). Every value is a dummy that points nowhere.
            foreach (var (key, value) in TestSettings.Production())
            {
                builder.UseSetting(key, value);
            }

            // No worker runs, and nothing may leave the process: the real Turnstile and SMTP clients are replaced.
            builder.ConfigureTestServices(services =>
            {
                services.RemoveOwnHostedServices(keep: nameof(AuthStartupCheck));
                services.RemoveAll<ITurnstileVerifier>();
                services.AddSingleton<ITurnstileVerifier, FakeTurnstileVerifier>();
                services.RemoveAll<IEmailSender>();
                services.AddSingleton<IEmailSender, CapturingEmailSender>();
            });
        }
        else if (EnvironmentName == ApiEnvironments.Development)
        {
            // appsettings.Development.json names the developer's own database, which these tests must never touch.
            builder.UseSetting("ConnectionStrings:FridgeFork", TestSettings.UnreachableDatabase);
            builder.ConfigureTestServices(services => services.RemoveOwnHostedServices(keep: nameof(AuthStartupCheck)));
        }
    }
}

/// <summary>The environment the integration and E2E runs use.</summary>
public sealed class TestingApiFactory() : ApiFactory(ApiEnvironments.Testing);

/// <summary>Local development (Vite dev-server CORS origin, Scalar UI).</summary>
public sealed class DevelopmentApiFactory() : ApiFactory(ApiEnvironments.Development);

/// <summary>Deployed configuration (no OpenAPI or Scalar, HSTS on).</summary>
public sealed class ProductionApiFactory() : ApiFactory(ApiEnvironments.Production);

/// <summary>
/// Testing environment on a real Kestrel listener (dynamic port) instead of TestServer, for behaviour that only
/// the real server shows, such as the <c>Server</c> response header.
/// </summary>
public sealed class KestrelApiFactory : ApiFactory
{
    public KestrelApiFactory()
        : base(ApiEnvironments.Testing)
    {
        UseKestrel(0);
    }
}

/// <summary>Settings for hosts that must not reach anything outside the test process.</summary>
public static class TestSettings
{
    /// <summary>Port 1 of loopback: every connection is refused.</summary>
    public const string UnreachableDatabase =
        "Server=tcp:127.0.0.1,1;Database=none;User Id=x;Password=x;Encrypt=false;Connect Timeout=1;ConnectRetryCount=0";

    /// <summary>A complete set of Production settings with dummy values: the deployment check finds nothing.</summary>
    public static Dictionary<string, string?> Production() => new()
    {
        ["Auth:Jwt:SigningKey"] = TestSecrets.SigningKey,
        ["Turnstile:SecretKey"] = "dummy",
        ["DataProtection:KeyVaultKeyId"] = "https://ff-dummy-000.vault.azure.net/keys/k",
        ["ConnectionStrings:FridgeFork"] = UnreachableDatabase,
        ["Cors:AllowedOrigins:0"] = "https://fridgefork.test",
        ["App:PublicWebBaseUrl"] = "https://fridgefork.app",
        ["Billing:Provider"] = "Stripe",
        ["Ai:Provider"] = "OpenRouter",
        ["Ai:OpenRouter:ApiKey"] = "dummy",
        ["Storage:Provider"] = "R2",
        ["Storage:R2:Bucket"] = "dummy",
        ["Storage:R2:AccountId"] = "dummy",
        ["Storage:R2:AccessKeyId"] = "dummy",
        ["Storage:R2:SecretAccessKey"] = "dummy",
        ["Email:Mode"] = "Smtp",
        ["Email:Smtp:UserName"] = "dummy",
        ["Email:Smtp:Password"] = "dummy",
    };

    /// <summary>Removes the hosted services of FridgeFork's own assemblies (workers, warm-ups), except <paramref name="keep"/>.</summary>
    public static void RemoveOwnHostedServices(this IServiceCollection services, params string[] keep)
    {
        foreach (var descriptor in services
                     .Where(d => !d.IsKeyedService && d.ServiceType == typeof(IHostedService)
                         && d.ImplementationType is { } type
                         && type.Assembly.GetName().Name!.StartsWith("FridgeFork.", StringComparison.Ordinal)
                         && !keep.Contains(type.Name))
                     .ToList())
        {
            services.Remove(descriptor);
        }
    }
}

/// <summary>Throw-away test values. Not secrets: generated per process.</summary>
public static class TestSecrets
{
    /// <summary>Base64 of 48 random bytes, for <c>Auth:Jwt:SigningKey</c>.</summary>
    public static readonly string SigningKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48));
}

public static class ApiEnvironments
{
    public const string Testing = "Testing";
    public const string Development = "Development";
    public const string Production = "Production";
}

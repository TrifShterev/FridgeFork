using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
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
    // Program.cs assigns a static Serilog bootstrap logger (Log.Logger) and AddSerilog(...) freezes it during
    // Build(). Two hosts building at the same time race on that static and one fails with
    // "The logger is already frozen". Serialising host creation keeps parallel test classes safe.
    // Reported to application-api; drop this lock once Program no longer freezes a shared static logger.
    private static readonly Lock HostCreationLock = new();

    public string EnvironmentName { get; } = environment;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(EnvironmentName);
        // Keep the test output readable: request logs and lifetime chatter are noise here; warnings still show.
        builder.UseSetting("Serilog:MinimumLevel:Default", "Warning");
        if (EnvironmentName == ApiEnvironments.Production)
        {
            // A Production host refuses to start without a JWT signing key and a Turnstile provider choice.
            builder.UseSetting("Auth:Jwt:SigningKey", TestSecrets.SigningKey);
            builder.UseSetting("Turnstile:Provider", "Fake");
        }
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        lock (HostCreationLock)
        {
            return base.CreateHost(builder);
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

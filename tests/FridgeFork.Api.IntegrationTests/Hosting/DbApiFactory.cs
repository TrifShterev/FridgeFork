using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Application.Abstractions.Email;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary>
/// The system clock plus an offset the test can move forward: <see cref="Advance"/> makes the API believe time passed
/// (admin idle expiry, lockout end, audit timestamps). Access-token signatures and Identity's TOTP window keep using
/// the real clock, so a test can age a session without invalidating its JWT.
/// </summary>
public sealed class MutableTimeProvider : TimeProvider
{
    private long _offsetTicks;
    private long _frozenTicks;

    public void Advance(TimeSpan by) => Interlocked.Add(ref _offsetTicks, by.Ticks);

    /// <summary>
    /// Stops the clock at the current whole second: from now on only <see cref="Advance"/> moves it, so a test can sit
    /// exactly on a time limit.
    /// </summary>
    public void Freeze()
    {
        var now = DateTimeOffset.UtcNow.Ticks;
        Interlocked.Exchange(ref _frozenTicks, now - (now % TimeSpan.TicksPerSecond));
    }

    public override DateTimeOffset GetUtcNow()
    {
        var frozen = Interlocked.Read(ref _frozenTicks);
        var now = frozen == 0 ? DateTimeOffset.UtcNow : new DateTimeOffset(frozen, TimeSpan.Zero);
        return now + TimeSpan.FromTicks(Interlocked.Read(ref _offsetTicks));
    }
}

/// <summary>
/// The real API in the Testing environment over a real SQL Server (<see cref="SqlServerFixture"/>): migrated schema,
/// Identity, the fake Turnstile and AI providers, a movable clock, an ops key and the web origin for the refresh
/// endpoint's Origin check. Extra configuration (e.g. a low rate limit, <c>Launch:Public</c>) comes in as
/// <paramref name="settings"/>.
/// </summary>
public sealed class DbApiFactory(
    SqlServerFixture database,
    IReadOnlyDictionary<string, string?>? settings = null,
    Action<IServiceCollection>? configureServices = null) : ApiFactory(ApiEnvironments.Testing)
{
    /// <summary>The deploy pipeline's key (at least 32 characters) for <c>X-Ops-Key</c>.</summary>
    public const string OpsKey = "ops-key-for-the-integration-tests-0123456789";

    /// <summary>An allowed web origin (<c>Cors:AllowedOrigins</c>), as the browser sends it on the refresh call.</summary>
    public const string WebOrigin = "http://localhost:4173";

    public MutableTimeProvider Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("ConnectionStrings:FridgeFork", database.ApiConnectionString);
        builder.UseSetting("Auth:OpsKey", OpsKey);
        builder.UseSetting("Cors:AllowedOrigins:0", WebOrigin);
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<CapturingEmailSender>();
            services.AddSingleton<IEmailSender>(provider => provider.GetRequiredService<CapturingEmailSender>());
            configureServices?.Invoke(services);
        });
    }
}

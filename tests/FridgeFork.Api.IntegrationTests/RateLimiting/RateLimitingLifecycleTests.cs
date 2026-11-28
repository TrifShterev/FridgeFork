using System.Globalization;
using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.RateLimiting;

/// <summary>
/// The app's own request limiter (a DI singleton plus its middleware) behaves like ASP.NET Core's: <c>DisableRateLimiting</c>
/// is never limited, an unknown policy name is a loud error, and stopping a host while requests are being refused is clean.
/// And the reason it replaced the framework's middleware: a disposed host must be collectable (the framework's limiter kept a
/// 100 ms timer loop alive that rooted every host, about 6 MB each). The endpoints are mapped by the test host only.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class RateLimitingLifecycleTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string AuthPolicy = "auth"; // RateLimits.Auth

    private static IReadOnlyDictionary<string, string?> Limit(int auth) => new Dictionary<string, string?>
    {
        ["RateLimits:Auth:PermitLimit"] = auth.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>Maps /__test/limited (auth policy), /__test/exempt (auth policy and DisableRateLimiting) and /__test/unknown.</summary>
    private static void MapTestEndpoints(IServiceCollection services) =>
        services.AddTransient<IStartupFilter, TestEndpointsFilter>();

    private sealed class TestEndpointsFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            var routes = (IEndpointRouteBuilder)(app.Properties.TryGetValue("__EndpointRouteBuilder", out var b) ? b! : throw new InvalidOperationException("keys: " + string.Join(", ", app.Properties.Keys)));
            routes.MapGet("/__test/limited", () => "ok").RequireRateLimiting(AuthPolicy);
            routes.MapGet("/__test/exempt", () => "ok").RequireRateLimiting(AuthPolicy).DisableRateLimiting();
            routes.MapGet("/__test/unknown", () => "ok").RequireRateLimiting("no-such-policy");
        };
    }

    [Fact]
    public async Task AnEndpoint_WithDisableRateLimiting_IsNeverLimited_WhileItsSiblingIs()
    {
        await StartAsync(settings: Limit(auth: 2), configureServices: MapTestEndpoints);

        for (var i = 0; i < 2; i++)
        {
            using var allowed = await App.GetAsync("/__test/limited");
            allowed.StatusCode.ShouldBe(HttpStatusCode.OK, $"limited request {i + 1}");
        }

        using var refused = await App.GetAsync("/__test/limited");
        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);

        for (var i = 0; i < 10; i++)
        {
            using var exempt = await App.GetAsync("/__test/exempt");
            exempt.StatusCode.ShouldBe(HttpStatusCode.OK, $"exempt request {i + 1}");
        }
    }

    [Fact]
    public async Task AnUnknownPolicyName_IsA500ProblemDetails_NotAPassThrough()
    {
        await StartAsync(configureServices: MapTestEndpoints);

        using var response = await App.GetAsync("/__test/unknown");

        await response.ShouldBeProblemAsync(HttpStatusCode.InternalServerError, "server-error");
    }

    [Fact]
    public async Task DisposingAHost_WhileRequestsAreThrottled_RaisesNoObjectDisposedException()
    {
        await StartAsync(settings: Limit(auth: 1), configureServices: MapTestEndpoints);
        using (var first = await App.GetAsync("/__test/limited"))
        {
            first.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        for (var i = 0; i < 5; i++)
        {
            using var refused = await App.GetAsync("/__test/limited");
            refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        }

        // Requests still in flight while the host goes away must not fail because the limiter or a lease was disposed. The test
        // server and the HTTP client may legitimately refuse once they are stopping; anything else is a failure.
        var problems = new System.Collections.Concurrent.ConcurrentBag<string>();
        var inFlight = Enumerable.Range(0, 20).Select(async _ =>
        {
            try
            {
                using var response = await App.GetAsync("/__test/limited");
                if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.TooManyRequests))
                {
                    problems.Add("status " + (int)response.StatusCode);
                }
            }
            catch (ObjectDisposedException e) when (e.ObjectName is not null && (e.ObjectName.Contains("TestServer", StringComparison.Ordinal) || e.ObjectName.Contains("HttpClient", StringComparison.Ordinal)))
            {
                // The test infrastructure is stopping.
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
            {
                // The server may refuse once it is stopping.
            }
            catch (ObjectDisposedException e)
            {
                problems.Add(e.ToString());
            }
        }).ToList();

        var dispose = App.DisposeAsync().AsTask();
        await Task.WhenAll(inFlight.Append(dispose));

        problems.ShouldBeEmpty();
    }

    [Fact]
    public async Task DisposedHosts_AreCollectable_TheRateLimiterDoesNotKeepThemAlive()
    {
        var hosts = new List<WeakReference>();
        for (var i = 0; i < 4; i++)
        {
            hosts.Add(await StartOneHostAsync());
        }

        for (var attempt = 0; attempt < 5 && hosts.Count(h => h.IsAlive) > 1; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Delay(100, TestContext.Current.CancellationToken); // lets a pending timer/threadpool continuation release its reference
        }

        // One may still be referenced by this method's stack; the framework limiter kept all four.
        hosts.Count(h => h.IsAlive).ShouldBeLessThanOrEqualTo(1, "disposed API hosts must be collectable");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private async Task<WeakReference> StartOneHostAsync()
    {
        var app = await TestApp.StartAsync(Database, configureServices: MapTestEndpoints);
        using (var response = await app.GetAsync("/__test/limited"))
        {
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var reference = new WeakReference(app.Factory);
        await app.DisposeAsync();
        return reference;
    }
}

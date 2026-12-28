using System.Net;
using FridgeFork.Api.Http;
using FridgeFork.Api.IntegrationTests.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// The real client IP and scheme behind Cloudflare and the Container Apps ingress (T1.2). TestServer has no TCP peer, so a
/// start-up filter sets it from a test header, ahead of the whole pipeline, and reports what the pipeline ended up with.
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class TrustedProxyTests
{
    private const string Ingress = "100.100.0.7";
    private const string Edge = "162.158.10.10";
    private const string Visitor = "203.0.113.50";
    private const string Worker = "2a06:98c0:3600::103";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class PeerFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, following) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(context.Request.Headers["X-Test-Peer"].ToString());
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers["X-Seen-Ip"] = context.Connection.RemoteIpAddress?.ToString();
                    context.Response.Headers["X-Seen-Scheme"] = context.Request.Scheme;
                    context.Response.Headers["X-Seen-Host"] = context.Request.Host.Value;
                    return Task.CompletedTask;
                });
                await following(context);
            });
            next(app);
        };
    }

    private static WebApplicationFactory<Program> Host(bool enabled, params (string Key, string Value)[] settings) =>
        new GuestTestingApiFactory().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ForwardedHeaders:Enabled", enabled ? "true" : "false");
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IStartupFilter, PeerFilter>();
                // The sign-in state is protected with the key ring, which lives in the database this host does not have.
                services.AddSingleton<IDataProtectionProvider, EphemeralDataProtectionProvider>();
            });
        });

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, string peer, string? forwardedFor, string path = "/api/v1/site-status", string? proto = null, string? forwardedHost = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("X-Test-Peer", peer);
        if (forwardedFor is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);
        }

        if (proto is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", proto);
        }

        if (forwardedHost is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-Host", forwardedHost);
        }

        return await client.SendAsync(request, Token);
    }

    [Theory]
    [InlineData(Ingress, $"{Visitor}, {Edge}", Visitor)]                  // the trusted chain
    [InlineData("::ffff:100.100.0.7", $"{Visitor}, {Edge}", Visitor)]     // IPv4-mapped peer
    [InlineData("198.51.100.9", $"{Visitor}, {Edge}", "198.51.100.9")]    // untrusted peer: header ignored
    [InlineData(Ingress, "1.2.3.4, 198.51.100.9", "198.51.100.9")]        // a direct call to the ingress with a made-up entry
    [InlineData(Ingress, $"1.2.3.4, {Worker}, {Edge}", Worker)]           // through a Worker: nothing left of it is read
    public async Task TheClientIp_ComesFromTheTrustedPartOfTheChain(string peer, string forwardedFor, string expected)
    {
        using var host = Host(enabled: true);
        using var client = host.CreateClient();

        using var response = await SendAsync(client, peer, forwardedFor);

        response.Header("X-Seen-Ip").ShouldBe(expected);
    }

    [Fact]
    public async Task Disabled_TheHeadersChangeNothing()
    {
        using var host = Host(enabled: false);
        using var client = host.CreateClient();

        using var response = await SendAsync(client, Ingress, $"{Visitor}, {Edge}", proto: "https");

        response.Header("X-Seen-Ip").ShouldBe(Ingress);
        response.Header("X-Seen-Scheme").ShouldBe("http");
    }

    [Fact]
    public async Task EachVisitorHasItsOwnRateLimitPartition()
    {
        using var host = Host(enabled: true, ("RateLimits:Contact:PermitLimit", "1"));
        using var client = host.CreateClient();

        async Task<HttpStatusCode> ContactAsync(string visitor)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/contact")
            {
                Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json"),
            };
            request.Headers.TryAddWithoutValidation("X-Test-Peer", Ingress);
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", $"{visitor}, {Edge}");
            using var response = await client.SendAsync(request, Token);
            return response.StatusCode;
        }

        var first = await ContactAsync(Visitor);
        var second = await ContactAsync(Visitor);
        var other = await ContactAsync("203.0.113.51");

        first.ShouldNotBe(HttpStatusCode.TooManyRequests);
        second.ShouldBe(HttpStatusCode.TooManyRequests);
        other.ShouldNotBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task XForwardedProto_FromATrustedPeer_GivesHsts_AndAnHttpsRedirectUri_AndTheHostHeaderIsIgnored()
    {
        using var host = Host(
            enabled: true,
            ("Auth:External:Google:ClientId", "test-google-id"),
            ("Auth:External:Google:ClientSecret", "test-google-secret"));
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("http://api.fridgefork.test"),
            AllowAutoRedirect = false,
        });

        using var status = await SendAsync(client, Ingress, $"{Visitor}, {Edge}", proto: "https", forwardedHost: "evil.example");
        using var start = await SendAsync(
            client, Ingress, $"{Visitor}, {Edge}", "/api/v1/auth/external/google/start?lang=en", "https", "evil.example");
        using var untrusted = await SendAsync(client, "198.51.100.9", null, proto: "https");

        status.Header("X-Seen-Scheme").ShouldBe("https");
        status.Header("X-Seen-Host").ShouldBe("api.fridgefork.test");
        status.Header("Strict-Transport-Security").ShouldNotBeNull();
        start.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        start.Headers.Location!.Query.ShouldContain(Uri.EscapeDataString("https://api.fridgefork.test/api/v1/auth/external/google/callback"));
        untrusted.Header("X-Seen-Scheme").ShouldBe("http");
        untrusted.Header("Strict-Transport-Security").ShouldBeNull();
    }

    [Fact]
    public void AnInvalidNetwork_StopsStartUp()
    {
        using var host = Host(enabled: true, ("ForwardedHeaders:KnownNetworks:Ingress:0", "not-a-network"));

        // Program logs the reason and exits, so the test host only sees that no server started.
        Should.Throw<InvalidOperationException>(() => host.CreateClient());

        var options = new TrustedProxyOptions { Enabled = true, KnownNetworks = new() { ["Ingress"] = ["not-a-network"] } };
        Should.Throw<InvalidOperationException>(() => TrustedProxies.Create(options)).Message.ShouldContain("not-a-network");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void EnabledWithoutAnyNetwork_Throws(string? entry)
    {
        var options = new TrustedProxyOptions
        {
            Enabled = true,
            KnownNetworks = entry is null ? [] : new() { ["Ingress"] = [entry] },
        };

        Should.Throw<InvalidOperationException>(() => TrustedProxies.Create(options)).Message.ShouldContain("at least one network");
    }
}

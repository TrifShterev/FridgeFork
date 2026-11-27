using System.Net;
using FridgeFork.Api.IntegrationTests.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// TestServer never writes a <c>Server</c> header, so the "no Server header" rule is only meaningful on the real
/// Kestrel listener (Program sets <c>AddServerHeader = false</c>).
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class KestrelServerHeaderTests(KestrelApiFactory factory) : IClassFixture<KestrelApiFactory>
{
    [Fact]
    public async Task Health_OnKestrel_HasNoServerHeader()
    {
        factory.StartServer();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        // Guard: the request really went through a Kestrel socket, not TestServer.
        factory.Services.GetRequiredService<IServer>().GetType().Name.ShouldBe("KestrelServerImpl");
        client.BaseAddress.ShouldNotBeNull().Port.ShouldNotBe(80);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.Server.ShouldBeEmpty();
        response.Header("X-Content-Type-Options").ShouldBe("nosniff");
    }
}

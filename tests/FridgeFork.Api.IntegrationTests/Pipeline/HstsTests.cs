using FridgeFork.Api.IntegrationTests.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FridgeFork.Api.IntegrationTests.Pipeline;

/// <summary>
/// HSTS (1 year, includeSubDomains) outside Development. The HSTS middleware skips plain HTTP and localhost,
/// so the request goes over https to a non-local host name.
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class ProductionHstsTests(ProductionApiFactory factory) : IClassFixture<ProductionApiFactory>
{
    [Fact]
    public async Task HttpsRequest_GetsStrictTransportSecurity()
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://api.fridgefork.test"),
        });

        using var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        var hsts = response.Header("Strict-Transport-Security");
        hsts.ShouldNotBeNull();
        hsts.ShouldContain("max-age=31536000");
        hsts.ShouldContain("includeSubDomains");
    }
}

[Trait("DbGroup", "NonDb")]
public sealed class DevelopmentHstsTests(DevelopmentApiFactory factory) : IClassFixture<DevelopmentApiFactory>
{
    [Fact]
    public async Task HttpsRequest_GetsNoStrictTransportSecurity()
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://api.fridgefork.test"),
        });

        using var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        response.Header("Strict-Transport-Security").ShouldBeNull();
    }
}

using System.Security.Cryptography;
using FridgeFork.Api.IntegrationTests.Hosting;
using Microsoft.AspNetCore.Hosting;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>Settings of the providers that must stop start-up. No database.</summary>
public sealed class ExternalProviderStartupTests
{
    private static void Apple(IWebHostBuilder builder, string key)
    {
        builder.UseSetting("Auth:External:Apple:ClientId", "com.fridgefork.web");
        builder.UseSetting("Auth:External:Apple:TeamId", "TEAM123456");
        builder.UseSetting("Auth:External:Apple:KeyId", "KEY1234567");
        builder.UseSetting("Auth:External:Apple:PrivateKey", key);
    }

    [Theory]
    [InlineData(ApiEnvironments.Development)]
    [InlineData(ApiEnvironments.Production)]
    public void TheFakeProvider_OutsideTesting_StopsStartUp(string environment)
    {
        ApiFactory host = environment == ApiEnvironments.Development ? new DevelopmentApiFactory() : new ProductionApiFactory();
        using var factory = host.WithWebHostBuilder(builder => builder.UseSetting("Auth:External:Fake", "true"));

        Should.Throw<InvalidOperationException>(() => factory.CreateClient());
    }

    [Fact]
    public void AGoodAppleKey_Starts()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var factory = new TestingApiFactory().WithWebHostBuilder(builder => Apple(builder, ecdsa.ExportPkcs8PrivateKeyPem()));

        using var client = factory.CreateClient();

        client.ShouldNotBeNull();
    }

    [Theory]
    [InlineData("not-a-key")]
    [InlineData("-----BEGIN PRIVATE KEY-----\\nAAAA\\n-----END PRIVATE KEY-----")]
    public void ABadAppleKey_StopsStartUp(string key)
    {
        using var factory = new TestingApiFactory().WithWebHostBuilder(builder => Apple(builder, key));

        var failure = Should.Throw<Exception>(() => factory.CreateClient());

        failure.ToString().ShouldNotContain(key);
    }
}

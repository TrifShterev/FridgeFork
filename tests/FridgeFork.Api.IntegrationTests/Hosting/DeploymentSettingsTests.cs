using System.Collections.Concurrent;
using Serilog.Core;
using Serilog.Events;
using System.Diagnostics;
using System.Net;
using FridgeFork.Api.Hosting;
using FridgeFork.Application.Billing;
using FridgeFork.Application.Users;
using FridgeFork.Infrastructure.Payments;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary>
/// The start-up checks of a deployed host (T1.4): <c>DeploymentSettingsCheck</c>, the fake payment webhook, the Development
/// only photo worker and the background key ring load. No database, nothing leaves the process.
/// </summary>
[Trait("DbGroup", "NonDb")]
public sealed class DeploymentSettingsTests
{
    private const string Secret = "s3cr3t-value-that-must-not-appear-anywhere-0123456789";

    /// <summary>A Testing host (so start-up does not run the check) holding Production's settings plus the changes.</summary>
    private sealed class SettingsHost(params (string Key, string Value)[] changes) : ApiFactory(ApiEnvironments.Testing)
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            foreach (var (key, value) in TestSettings.Production())
            {
                builder.UseSetting(key, value);
            }

            // appsettings.Testing.json switches these; state Production's values.
            builder.UseSetting("Turnstile:Provider", "");
            foreach (var (key, value) in changes)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(services => services.RemoveOwnHostedServices());
        }
    }

    private static IReadOnlyList<string> Problems(params (string Key, string Value)[] changes)
    {
        using var host = new SettingsHost(changes);
        return DeploymentSettingsCheck.FindProblems(host.Services);
    }

    [Fact]
    public void ACompleteSet_HasNoProblem() => Problems().ShouldBeEmpty();

    [Theory]
    [InlineData("ConnectionStrings:FridgeFork", "", "ConnectionStrings:FridgeFork")]
    [InlineData("Cors:AllowedOrigins:0", "", "Cors:AllowedOrigins")]
    [InlineData("Billing:Provider", "Fake", "Billing:Provider")]
    [InlineData("Ai:Provider", "Fake", "Ai:Provider")]
    [InlineData("Storage:Provider", "FileSystem", "Storage:Provider")]
    [InlineData("Email:Mode", "None", "Email:Mode")]
    [InlineData("Email:Mode", "Pickup", "Email:Mode")]
    [InlineData("Turnstile:Provider", "Fake", "Turnstile:Provider")]
    [InlineData("Auth:OpsKey", "0123456789012345678901234567890", "Auth:OpsKey")] // 31 characters
    public void EachSettingAlone_IsNamedOnce(string key, string value, string named)
    {
        var problem = Problems((key, value)).ShouldHaveSingleItem();

        problem.ShouldContain(named);
    }

    [Fact]
    public void AnOpsKeyOf32Characters_IsAccepted() =>
        Problems(("Auth:OpsKey", "01234567890123456789012345678901")).ShouldBeEmpty();

    [Fact]
    public void StripeWithoutKeys_IsFineWhileCheckoutIsOff() =>
        Problems(("Billing:CheckoutEnabled", "false")).ShouldBeEmpty();

    [Fact]
    public void StripeWithoutKeys_AndCheckoutOn_NamesBothKeys()
    {
        var problems = Problems(("Billing:CheckoutEnabled", "true"));

        problems.Count.ShouldBe(2);
        problems.ShouldContain(p => p.Contains("Billing:Stripe:SecretKey", StringComparison.Ordinal));
        problems.ShouldContain(p => p.Contains("Billing:Stripe:WebhookSecret", StringComparison.Ordinal));
    }

    [Fact]
    public void ABlankedLookupKey_IsNamed_WhenCheckoutIsOn()
    {
        var price = typeof(RegionLookupKeys).GetProperties()[0].Name;

        var problem = Problems(
            ("Billing:CheckoutEnabled", "true"),
            ("Billing:Stripe:SecretKey", Secret),
            ("Billing:Stripe:WebhookSecret", Secret),
            ($"Billing:Stripe:LookupKeys:Bulgaria:{price}", " ")).ShouldHaveSingleItem();

        problem.ShouldContain($"Billing:Stripe:LookupKeys:Bulgaria:{price}");
    }

    [Fact]
    public void AllTogether_AreAllReported_WithoutAnyConfiguredValue()
    {
        var problems = Problems(
            ("ConnectionStrings:FridgeFork", ""),
            ("Cors:AllowedOrigins:0", ""),
            ("Billing:Provider", "Fake"),
            ("Ai:Provider", "Fake"),
            ("Ai:OpenRouter:ApiKey", Secret),
            ("Storage:Provider", "FileSystem"),
            ("Email:Mode", "Pickup"),
            ("Email:Smtp:Password", Secret),
            ("Turnstile:Provider", "Fake"),
            ("Turnstile:SecretKey", Secret),
            ("Auth:OpsKey", "short-secret-ops-key"));

        problems.Count.ShouldBe(8);
        var text = string.Join("\n", problems);
        text.ShouldNotContain(Secret);
        text.ShouldNotContain("short-secret-ops-key");
    }

    [Fact]
    public void AProductionHost_WithUnsafeSettings_RefusesToStart()
    {
        using var factory = new ProductionApiFactory().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Ai:Provider", "Fake");
            builder.UseSetting("Email:Mode", "None");
        });

        // Program logs the problems and exits, so the test host only sees that no server started. What the message says
        // is covered by the FindProblems tests; ProductionApiFactory without these two changes starts.
        Should.Throw<InvalidOperationException>(() => factory.CreateClient());
    }

    // ---------------------------------------------------------------- the fake payment webhook

    private sealed class NamedEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "FridgeFork.Api";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Testing", true)]
    [InlineData("Production", false)]
    [InlineData("Staging", false)]
    [InlineData(null, false)]
    public void TheFakeGateway_AcceptsAWellSignedWebhook_OnlyInDevelopmentAndTesting(string? environment, bool accepted)
    {
        var gateway = new FakePaymentGateway(
            new BillingOptions(), new PlansOptions(), TimeProvider.System,
            environment is null ? null : new NamedEnvironment(environment));
        var delivery = gateway.CreateDelivery("evt_1", "invoice.paid", "in_1");

        if (accepted)
        {
            gateway.ParseWebhook(delivery.Body, delivery.Signature).ShouldNotBeNull();
        }
        else
        {
            Should.Throw<Exception>(() => gateway.ParseWebhook(delivery.Body, delivery.Signature))
                .GetType().Name.ShouldBe("WebhookSignatureException");
        }
    }

    // ---------------------------------------------------------------- hosted services

    private static string[] HostedServicesOf(IServiceCollection services) =>
        [.. services.Where(d => !d.IsKeyedService && d.ServiceType == typeof(IHostedService))
            .Select(d => d.ImplementationType?.Name ?? "?")];

    [Theory]
    [InlineData("Testing", false)]
    [InlineData("Production", false)]
    [InlineData("Development", true)]
    public void ThePhotoBackfillWorker_IsRegisteredInDevelopmentOnly(string environment, bool registered)
    {
        using var host = new UntouchedHost(environment);
        _ = host.Services;

        host.Hosted.Contains("RecipeImageBackfillWorker").ShouldBe(registered);
    }

    /// <summary>Records the registered hosted services of an environment, then removes them so none runs.</summary>
    private sealed class UntouchedHost(string environment) : WebApplicationFactory<Program>
    {
        public string[] Hosted { get; private set; } = [];

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("Serilog:MinimumLevel:Default", "Warning");
            foreach (var (key, value) in TestSettings.Production())
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(services =>
            {
                Hosted = HostedServicesOf(services);
                services.RemoveOwnHostedServices();
            });
        }
    }

    [Fact]
    public async Task TheKeyRingIsLoadedInTheBackground_SoAnUnreachableDatabaseDoesNotDelayStartUp()
    {
        string[] hosted = [];
        using var factory = new TestingApiFactory().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:FridgeFork", TestSettings.UnreachableDatabase);
            builder.ConfigureTestServices(services => hosted = HostedServicesOf(services));
        });
        var watch = Stopwatch.StartNew();

        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        // The framework's preload retries an unreachable database for minutes.
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(30));
        hosted.ShouldContain("DataProtectionKeyRingWarmup");
        hosted.ShouldNotContain("DataProtectionHostedService");
    }

    private sealed class CapturingSink : ILogEventSink
    {
        public ConcurrentQueue<LogEvent> Events { get; } = new();

        public void Emit(LogEvent logEvent) => Events.Enqueue(logEvent);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("https://api.example.test", false)]
    public void WithoutAnApiBaseUrl_AProductionHostStarts_AndWarns(string apiBaseUrl, bool warns)
    {
        var sink = new CapturingSink();
        using var factory = new ProductionApiFactory().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("App:PublicApiBaseUrl", apiBaseUrl);
            builder.ConfigureTestServices(services => services.AddSingleton<ILogEventSink>(sink));
        });

        using var client = factory.CreateClient();

        var warnings = sink.Events.Where(e => e.Level == LogEventLevel.Warning && e.MessageTemplate.Text.Contains("App:PublicApiBaseUrl", StringComparison.Ordinal));
        warnings.Count().ShouldBe(warns ? 1 : 0);
    }

    [Theory]
    [InlineData("api.example.test")]
    [InlineData("https://api.example.test/?x=1")]
    public void AnInvalidApiBaseUrl_StopsTheStart(string apiBaseUrl)
    {
        using var factory = new ProductionApiFactory().WithWebHostBuilder(builder => builder.UseSetting("App:PublicApiBaseUrl", apiBaseUrl));

        // The same host starts with a valid URL (above), so the value alone stops it.
        Should.Throw<Exception>(() => factory.CreateClient());
    }
}

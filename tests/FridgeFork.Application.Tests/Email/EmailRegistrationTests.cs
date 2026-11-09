using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Infrastructure.Email;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace FridgeFork.Application.Tests.Email;

/// <summary>
/// <c>AddEmail()</c>: the transport chosen by <c>Email:Mode</c> and the start-up validation. The options use
/// <c>ValidateOnStart()</c>, which registers an <see cref="IStartupValidator"/> the host runs before it starts; these tests
/// run those validators. Resolving the Smtp transport builds the object only: no connection is made and nothing is sent.
/// </summary>
public sealed class EmailRegistrationTests
{
    private static readonly string ContentRoot = Path.Combine(Path.GetTempPath(), "fridgefork-email-tests");

    private static Dictionary<string, string?> SmtpSettings() => new()
    {
        ["Email:Mode"] = "Smtp",
        ["Email:Smtp:Host"] = "smtp.purelymail.com",
        ["Email:Smtp:UserName"] = "info@fridgefork.com",
        ["Email:Smtp:Password"] = "not-a-real-password",
    };

    /// <summary>The host environment AddEmail reads (only the content root matters here).</summary>
    private sealed class TestEnvironment(string contentRoot) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";

        public string ApplicationName { get; set; } = "FridgeFork.Api";

        public string ContentRootPath { get; set; } = contentRoot;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static ServiceProvider Build(IDictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings!).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddEmail(configuration, new TestEnvironment(ContentRoot));
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    /// <summary>Runs the start-up checks, as the host does before it starts (the options' <c>ValidateOnStart</c>).</summary>
    private static void StartUp(ServiceProvider provider)
    {
        var validators = provider.GetServices<IStartupValidator>().ToList();
        validators.ShouldNotBeEmpty("AddEmail() registers its options with ValidateOnStart()");
        foreach (var validator in validators)
        {
            validator.Validate();
        }
    }

    // ---------------------------------------------------------------- Smtp

    [Fact]
    public void Smtp_WithHostUserNameAndPassword_StartsAndResolvesTheSmtpTransport()
    {
        using var provider = Build(SmtpSettings());

        StartUp(provider);

        provider.GetRequiredService<IEmailSender>().ShouldBeOfType<SmtpEmailSender>();
    }

    [Theory]
    [InlineData("Email:Smtp:Host", null)]
    [InlineData("Email:Smtp:Host", "")]
    [InlineData("Email:Smtp:Host", "   ")]
    [InlineData("Email:Smtp:UserName", null)]
    [InlineData("Email:Smtp:UserName", "")]
    [InlineData("Email:Smtp:UserName", "   ")]
    [InlineData("Email:Smtp:Password", null)]
    [InlineData("Email:Smtp:Password", "")]
    [InlineData("Email:Smtp:Password", "   ")]
    public void Smtp_WithAMissingOrBlankRequiredSetting_FailsStartUp(string key, string? value)
    {
        var settings = SmtpSettings();
        settings[key] = value;
        using var provider = Build(settings);

        Should.Throw<OptionsValidationException>(() => StartUp(provider));
    }

    [Theory]
    [InlineData("Email:Smtp:Port", "0")]
    [InlineData("Email:Smtp:Port", "70000")]
    [InlineData("Email:Smtp:TimeoutSeconds", "0")]
    [InlineData("Email:Smtp:TimeoutSeconds", "301")]
    public void Smtp_WithAnOutOfRangeNumber_FailsStartUp(string key, string value)
    {
        var settings = SmtpSettings();
        settings[key] = value;
        using var provider = Build(settings);

        Should.Throw<OptionsValidationException>(() => StartUp(provider));
    }

    // ---------------------------------------------------------------- Pickup and None

    [Fact]
    public void Pickup_StartsAndResolvesTheFolderTransport_WithTheConfiguredDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "fridgefork-pickup-" + Guid.NewGuid().ToString("N"));
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Email:Mode"] = "Pickup",
            ["Email:PickupDirectory"] = directory,
        });

        StartUp(provider);

        var sender = provider.GetRequiredService<IEmailSender>().ShouldBeOfType<PickupFolderEmailSender>();
        sender.Directory.ShouldBe(Path.GetFullPath(directory));
        Directory.Exists(directory).ShouldBeFalse("registering creates no folder; only a send does");
    }

    [Fact]
    public void None_IsTheDefault_StartsWithNoEmailSection_AndDropsMail()
    {
        using var provider = Build(new Dictionary<string, string?>());

        StartUp(provider);

        provider.GetRequiredService<IEmailSender>().ShouldBeOfType<NullEmailSender>();
    }

    [Fact]
    public void None_DoesNotCareAboutTheSmtpSettings()
    {
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Email:Mode"] = "None",
            ["Email:Smtp:Password"] = null,
        });

        StartUp(provider);

        provider.GetRequiredService<IEmailSender>().ShouldBeOfType<NullEmailSender>();
    }

    [Fact]
    public void Pickup_DoesNotCareAboutTheSmtpSettings()
    {
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Email:Mode"] = "Pickup",
            ["Email:PickupDirectory"] = Path.Combine(Path.GetTempPath(), "fridgefork-pickup-" + Guid.NewGuid().ToString("N")),
            ["Email:Smtp:Host"] = null,
        });

        StartUp(provider);

        provider.GetRequiredService<IEmailSender>().ShouldBeOfType<PickupFolderEmailSender>();
    }

    // ---------------------------------------------------------------- From

    [Theory]
    [InlineData("not-an-address")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("FridgeFork <info@fridgefork.com>\r\nBcc: spy@example.com")]
    public void AnInvalidFrom_FailsStartUp_InEveryMode(string from)
    {
        using var provider = Build(new Dictionary<string, string?>
        {
            ["Email:Mode"] = "None",
            ["Email:From"] = from,
        });

        Should.Throw<OptionsValidationException>(() => StartUp(provider));
    }

    [Fact]
    public void AnInvalidFrom_FailsStartUp_InSmtpMode()
    {
        var settings = SmtpSettings();
        settings["Email:From"] = "info at fridgefork";
        using var provider = Build(settings);

        Should.Throw<OptionsValidationException>(() => StartUp(provider));
    }

    [Fact]
    public void TheDefaultFrom_IsTheSiteAddress()
    {
        using var provider = Build(SmtpSettings());

        StartUp(provider);

        provider.GetRequiredService<IOptions<EmailOptions>>().Value.From.ShouldBe("FridgeFork <info@fridgefork.com>");
    }
}

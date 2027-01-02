using FridgeFork.Application.Billing;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Billing;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Auth;
using FridgeFork.Infrastructure.Auth.Sessions;
using FridgeFork.Infrastructure.Email;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Storage;
using Microsoft.Extensions.Options;

namespace FridgeFork.Api.Hosting;

/// <summary>
/// Stops start-up outside Development and Testing while a setting still has a default that is only right locally (a fake
/// provider, no e-mail, files on disk) or a required one is missing. All problems are named in one message, never their values.
/// <para>
/// It runs before the module checks, which stay with their owners: <see cref="AuthStartupCheck"/> (JWT key, Turnstile secret, Key
/// Vault key) and the options validators (<c>ValidateOnStart</c>). Configuration only: no database, network or Key Vault call.
/// </para>
/// </summary>
internal static partial class DeploymentSettingsCheck
{
    /// <summary>Throws when a setting is unsafe or missing. Settings are read after the host is built, so test hosts can override them.</summary>
    public static WebApplication CheckDeploymentSettings(this WebApplication app)
    {
        if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing") || AuthStartupCheck.IsOpenApiGeneration)
        {
            return app;
        }

        var problems = FindProblems(app.Services);
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                $"The API cannot start in the environment '{app.Environment.EnvironmentName}'. Settings to correct ({problems.Count}):"
                + string.Concat(problems.Select(problem => $"{Environment.NewLine}  - {problem}"))
                + $"{Environment.NewLine}As environment variables, write '__' instead of ':'. See docs/deploy/settings.md.");
        }

        if (string.IsNullOrEmpty(app.Services.GetRequiredService<IOptions<AuthOptions>>().Value.OpsKey))
        {
            LogNoOpsKey(app.Logger);
        }

        // From the configuration, not the bound options: an invalid value is reported by their validator when the host starts.
        if (string.IsNullOrWhiteSpace(app.Configuration[$"{AppOptions.SectionName}:{nameof(AppOptions.PublicApiBaseUrl)}"]))
        {
            LogNoApiBaseUrl(app.Logger);
        }

        return app;
    }

    /// <summary>One line per problem, naming the setting but never its value. Empty when the settings are fit for a public host.</summary>
    internal static IReadOnlyList<string> FindProblems(IServiceProvider services)
    {
        var problems = new List<string>();
        var configuration = services.GetRequiredService<IConfiguration>();

        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString(FridgeForkSqlServer.ConnectionStringName)))
        {
            problems.Add($"ConnectionStrings:{FridgeForkSqlServer.ConnectionStringName} is missing.");
        }

        var origins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        if (origins.All(string.IsNullOrWhiteSpace))
        {
            problems.Add("Cors:AllowedOrigins is empty: set Cors:AllowedOrigins:0 to the web app's origin.");
        }

        AddBillingProblems(services.GetRequiredService<BillingOptions>(), problems);

        if (Read<AiOptions>(services, problems)?.Provider == AiProvider.Fake)
        {
            problems.Add("Ai:Provider must not be Fake (the default): users would get made-up translations and scans.");
        }

        if (Read<StorageOptions>(services, problems)?.Provider == StorageProvider.FileSystem)
        {
            problems.Add("Storage:Provider must not be FileSystem (the default): photos would be lost. Use R2.");
        }

        if (Read<EmailOptions>(services, problems)?.Mode is EmailMode.None or EmailMode.Pickup)
        {
            problems.Add("Email:Mode must not be None (the default) or Pickup: no e-mail would be sent. Use Smtp.");
        }

        if (Read<TurnstileOptions>(services, problems)?.Provider == TurnstileProvider.Fake)
        {
            problems.Add("Turnstile:Provider must not be Fake: it lets every bot through. Leave it unset.");
        }

        if (Read<AuthOptions>(services, problems)?.OpsKey is { Length: > 0 and < HttpCurrentUser.MinOpsKeyLength })
        {
            problems.Add($"Auth:OpsKey is shorter than {HttpCurrentUser.MinOpsKeyLength} characters, so the scheduled jobs would be refused.");
        }

        return problems;
    }

    private static void AddBillingProblems(BillingOptions billing, List<string> problems)
    {
        if (billing.Provider == BillingProvider.Fake)
        {
            problems.Add("Billing:Provider must not be Fake (the default): its webhook secret is public. Use Stripe; the Stripe keys may follow later.");
        }

        if (!billing.CheckoutEnabled)
        {
            return;
        }

        const string Needed = "is missing, and Billing:CheckoutEnabled is true.";
        if (string.IsNullOrWhiteSpace(billing.Stripe.SecretKey))
        {
            problems.Add($"Billing:Stripe:SecretKey {Needed}");
        }

        if (string.IsNullOrWhiteSpace(billing.Stripe.WebhookSecret))
        {
            problems.Add($"Billing:Stripe:WebhookSecret {Needed}");
        }

        // Every property of RegionLookupKeys is the lookup key of one price on sale.
        var lookupKeys = billing.Stripe.LookupKeys ?? new StripeLookupKeys();
        foreach (var region in Enum.GetValues<PriceRegion>())
        {
            var prices = lookupKeys.For(region);
            problems.AddRange(typeof(RegionLookupKeys).GetProperties()
                .Where(price => string.IsNullOrWhiteSpace(price.GetValue(prices) as string))
                .Select(price => $"Billing:Stripe:LookupKeys:{region}:{price.Name} {Needed}"));
        }
    }

    /// <summary>
    /// The options as the app sees them. When the module's own validator rejects them, its messages join the list and the
    /// result is null.
    /// </summary>
    private static T? Read<T>(IServiceProvider services, List<string> problems)
        where T : class
    {
        try
        {
            return services.GetRequiredService<IOptions<T>>().Value;
        }
        catch (OptionsValidationException ex)
        {
            problems.AddRange(ex.Failures);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Auth:OpsKey is not set: the scheduled jobs (/api/v1/ops/jobs/*) refuse every call")]
    private static partial void LogNoOpsKey(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "App:PublicApiBaseUrl is not set: the Business checkout and prepaid payment links in e-mails use the web address, which must then answer /api too")]
    private static partial void LogNoApiBaseUrl(ILogger logger);
}

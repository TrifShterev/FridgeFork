using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Ai;

/// <summary>Which client serves <c>IStructuredAiClient</c>.</summary>
public enum AiProvider
{
    /// <summary>The deterministic offline fake. The default everywhere: tests, CI, local dev, OpenAPI generation.</summary>
    Fake = 0,

    /// <summary>The real Gemini REST API. It needs <c>Ai:Model</c> and <c>Ai:Gemini:ApiKey</c> to be set explicitly.</summary>
    Gemini = 1,
}

/// <summary>
/// The <c>Ai</c> configuration section. Real calls happen only when <c>Ai:Provider</c> is explicitly <c>Gemini</c>.
/// The key belongs in user-secrets or environment variables, never in appsettings or the repo.
/// </summary>
public sealed class AiOptions
{
    public const string SectionName = "Ai";

    /// <summary><c>Ai:Provider</c>: Fake (default) or Gemini.</summary>
    public AiProvider Provider { get; set; } = AiProvider.Fake;

    /// <summary><c>Ai:Model</c>: the Gemini model id, e.g. a Flash-Lite id. There is deliberately no default.</summary>
    public string? Model { get; set; }

    /// <summary><c>Ai:Gemini:*</c>.</summary>
    public GeminiOptions Gemini { get; set; } = new();
}

/// <summary>The <c>Ai:Gemini</c> section. Defaults are sized for the free tier.</summary>
public sealed class GeminiOptions
{
    /// <summary><c>Ai:Gemini:ApiKey</c>: sent only in the <c>x-goog-api-key</c> header, never logged.</summary>
    public string? ApiKey { get; set; }

    public Uri BaseUrl { get; set; } = new("https://generativelanguage.googleapis.com/v1beta/");

    /// <summary>A low temperature keeps translations consistent.</summary>
    public double Temperature { get; set; } = 0.2;

    /// <summary>
    /// The thinking-token budget (0 turns thinking off on models that allow it). When null, nothing is sent and
    /// the model default applies.
    /// </summary>
    public int? ThinkingBudget { get; set; }

    /// <summary>A hard cap on output tokens per call. Each request's own hint is capped by this value.</summary>
    public int MaxOutputTokens { get; set; } = 32_768;

    /// <summary>Requests are paced to this rate. Every HTTP attempt counts, retries included.</summary>
    public int RequestsPerMinute { get; set; } = 10;

    /// <summary>
    /// A hard per-process cap on HTTP attempts per quota day. Past it, calls throw <c>AiBudgetExceededException</c>
    /// without sending anything. The count is in memory only, so a restart resets it.
    /// </summary>
    public int MaxRequestsPerDay { get; set; } = 900;

    /// <summary>The time zone whose midnight starts a new quota day. Gemini's daily quotas reset at midnight Pacific time.</summary>
    public string QuotaTimeZone { get; set; } = "America/Los_Angeles";

    public int MaxRetryAttempts { get; set; } = 4;

    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Caps any single retry delay, including a server-sent <c>retryDelay</c> or <c>Retry-After</c>.</summary>
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>One HTTP attempt. A 50-recipe batch can take minutes to generate.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>All attempts of one call, including retry delays.</summary>
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromMinutes(10);
}

/// <summary>Checks <see cref="AiOptions"/> at start-up. With the default Fake provider, only the numeric ranges are checked.</summary>
public sealed partial class AiOptionsValidator : IValidateOptions<AiOptions>
{
    public ValidateOptionsResult Validate(string? name, AiOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();

        if (!Enum.IsDefined(options.Provider))
        {
            failures.Add("Ai:Provider must be Fake or Gemini.");
        }

        if (options.Provider == AiProvider.Gemini)
        {
            if (string.IsNullOrWhiteSpace(options.Model) || !ModelIdPattern().IsMatch(options.Model))
            {
                failures.Add("Ai:Model must be set to a Gemini model id (lowercase letters, digits, '.', '-') when Ai:Provider is Gemini.");
            }

            if (string.IsNullOrWhiteSpace(options.Gemini?.ApiKey))
            {
                failures.Add("Ai:Gemini:ApiKey is required when Ai:Provider is Gemini. Store it with dotnet user-secrets or an environment variable.");
            }
        }

        var gemini = options.Gemini;
        if (gemini is null)
        {
            failures.Add("Ai:Gemini is missing.");
            return ValidateOptionsResult.Fail(failures);
        }

        if (gemini.BaseUrl is null || !gemini.BaseUrl.IsAbsoluteUri || gemini.BaseUrl.Scheme != Uri.UriSchemeHttps)
        {
            failures.Add("Ai:Gemini:BaseUrl must be an absolute https URL.");
        }

        Range(failures, "Temperature", gemini.Temperature, 0, 2);
        Range(failures, "MaxOutputTokens", gemini.MaxOutputTokens, 256, 65_536);
        Range(failures, "RequestsPerMinute", gemini.RequestsPerMinute, 1, 1_000);
        Range(failures, "MaxRequestsPerDay", gemini.MaxRequestsPerDay, 1, 100_000);
        Range(failures, "MaxRetryAttempts", gemini.MaxRetryAttempts, 1, 10);
        if (gemini.ThinkingBudget is < 0 or > 32_768)
        {
            failures.Add("Ai:Gemini:ThinkingBudget must be between 0 and 32768 when set.");
        }

        Duration(failures, "RetryBaseDelay", gemini.RetryBaseDelay, TimeSpan.FromMilliseconds(100), TimeSpan.FromMinutes(1));
        Duration(failures, "MaxRetryDelay", gemini.MaxRetryDelay, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(10));
        Duration(failures, "AttemptTimeout", gemini.AttemptTimeout, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(30));
        Duration(failures, "TotalTimeout", gemini.TotalTimeout, gemini.AttemptTimeout, TimeSpan.FromHours(2));

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void Range(List<string> failures, string name, double value, double min, double max)
    {
        if (value < min || value > max)
        {
            failures.Add($"Ai:Gemini:{name} must be between {min} and {max}.");
        }
    }

    private static void Duration(List<string> failures, string name, TimeSpan value, TimeSpan min, TimeSpan max)
    {
        if (value < min || value > max)
        {
            failures.Add($"Ai:Gemini:{name} must be between {min} and {max}.");
        }
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{0,79}$")]
    private static partial Regex ModelIdPattern();
}

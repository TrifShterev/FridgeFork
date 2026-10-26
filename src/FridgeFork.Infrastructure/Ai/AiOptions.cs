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

    /// <summary>
    /// OpenRouter (OpenAI-compatible API): synchronous chat completions with <c>Ai:OpenRouter:InstantModel</c> and the
    /// batch API with <c>Ai:OpenRouter:BulkModel</c>. It needs <c>Ai:OpenRouter:ApiKey</c> to be set explicitly.
    /// </summary>
    OpenRouter = 2,
}

/// <summary>
/// The <c>Ai</c> configuration section. Real calls happen only when <c>Ai:Provider</c> is explicitly <c>Gemini</c>.
/// The key belongs in user-secrets or environment variables, never in appsettings or the repo.
/// </summary>
public sealed class AiOptions
{
    public const string SectionName = "Ai";

    /// <summary><c>Ai:Provider</c>: Fake (default), Gemini or OpenRouter.</summary>
    public AiProvider Provider { get; set; } = AiProvider.Fake;

    /// <summary><c>Ai:Model</c>: the Gemini model id, e.g. a Flash-Lite id. There is deliberately no default.</summary>
    public string? Model { get; set; }

    /// <summary><c>Ai:Gemini:*</c>.</summary>
    public GeminiOptions Gemini { get; set; } = new();

    /// <summary><c>Ai:OpenRouter:*</c>.</summary>
    public OpenRouterOptions OpenRouter { get; set; } = new();
}

/// <summary>
/// The <c>Ai:OpenRouter</c> section. Defaults are conservative. The key belongs in user-secrets or the
/// <c>Ai__OpenRouter__ApiKey</c> environment variable, never in appsettings or the repo.
/// </summary>
public sealed class OpenRouterOptions
{
    /// <summary><c>Ai:OpenRouter:ApiKey</c>: sent only in the <c>Authorization: Bearer</c> header, never logged.</summary>
    public string? ApiKey { get; set; }

    public Uri BaseUrl { get; set; } = new("https://openrouter.ai/api/v1/");

    /// <summary>
    /// The model for the initial bulk translation, run through the batch API. Sent exactly as configured: the batch
    /// endpoint requires the slug WITH the <c>:batch</c> suffix.
    /// </summary>
    public string BulkModel { get; set; } = "openai/gpt-4o-mini:batch";

    /// <summary>The model for later single-recipe translations and classification, run as synchronous chat completions.</summary>
    public string InstantModel { get; set; } = "google/gemma-4-31b-it";

    /// <summary>
    /// True (default) sends a strict <c>json_schema</c> response format. False falls back to plain JSON mode
    /// (<c>json_object</c>) for a model without structured-output support; the schema is then not enforced by the
    /// provider, but Application validates every answer strictly either way.
    /// </summary>
    public bool StructuredOutputs { get; set; } = true;

    public double Temperature { get; set; } = 0.2;

    /// <summary>A hard cap on output tokens per synchronous call. Each request's own hint is capped by this value.</summary>
    public int MaxOutputTokens { get; set; } = 32_768;

    /// <summary>A hard cap on output tokens per batch request (gpt-4o-mini allows 16384).</summary>
    public int BulkMaxOutputTokens { get; set; } = 16_384;

    /// <summary>Requests are paced to this rate. Every HTTP attempt counts, retries and polls included.</summary>
    public int RequestsPerMinute { get; set; } = 20;

    /// <summary>
    /// A hard per-process cap on billable HTTP attempts (chat completions and batch submits, retries included) per UTC
    /// day. Past it, calls throw <c>AiBudgetExceededException</c> without sending anything. Polls and deletes are paced but
    /// not counted. The count is in memory only, so a restart resets it.
    /// </summary>
    public int MaxRequestsPerDay { get; set; } = 2_000;

    public int MaxRetryAttempts { get; set; } = 4;

    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(2);

    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>One HTTP attempt. A large recipe can take minutes to generate.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromMinutes(3);

    /// <summary>All attempts of one call, including retry delays.</summary>
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary><see cref="BulkModel"/> exactly as configured (the batch endpoint needs the <c>:batch</c> suffix).</summary>
    public string EffectiveBulkModel => BulkModel;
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
            failures.Add("Ai:Provider must be Fake, Gemini or OpenRouter.");
        }

        ValidateOpenRouter(options, failures);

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

    private static void ValidateOpenRouter(AiOptions options, List<string> failures)
    {
        var router = options.OpenRouter;
        if (router is null)
        {
            failures.Add("Ai:OpenRouter is missing.");
            return;
        }

        if (options.Provider == AiProvider.OpenRouter)
        {
            if (string.IsNullOrWhiteSpace(router.ApiKey))
            {
                failures.Add("Ai:OpenRouter:ApiKey is required when Ai:Provider is OpenRouter. Store it with dotnet user-secrets or the Ai__OpenRouter__ApiKey environment variable.");
            }

            if (string.IsNullOrWhiteSpace(router.BulkModel) || !OpenRouterModelPattern().IsMatch(router.EffectiveBulkModel))
            {
                failures.Add("Ai:OpenRouter:BulkModel must be an OpenRouter model slug such as 'openai/gpt-4o-mini:batch'.");
            }

            if (string.IsNullOrWhiteSpace(router.InstantModel) || !OpenRouterModelPattern().IsMatch(router.InstantModel))
            {
                failures.Add("Ai:OpenRouter:InstantModel must be an OpenRouter model slug such as 'google/gemma-4-31b-it'.");
            }
        }

        if (router.BaseUrl is null || !router.BaseUrl.IsAbsoluteUri || router.BaseUrl.Scheme != Uri.UriSchemeHttps)
        {
            failures.Add("Ai:OpenRouter:BaseUrl must be an absolute https URL.");
        }

        Range(failures, "OpenRouter:Temperature", router.Temperature, 0, 2);
        Range(failures, "OpenRouter:MaxOutputTokens", router.MaxOutputTokens, 256, 262_144);
        Range(failures, "OpenRouter:BulkMaxOutputTokens", router.BulkMaxOutputTokens, 256, 262_144);
        Range(failures, "OpenRouter:RequestsPerMinute", router.RequestsPerMinute, 1, 1_000);
        Range(failures, "OpenRouter:MaxRequestsPerDay", router.MaxRequestsPerDay, 1, 100_000);
        Range(failures, "OpenRouter:MaxRetryAttempts", router.MaxRetryAttempts, 1, 10);
        Duration(failures, "OpenRouter:RetryBaseDelay", router.RetryBaseDelay, TimeSpan.FromMilliseconds(100), TimeSpan.FromMinutes(1));
        Duration(failures, "OpenRouter:MaxRetryDelay", router.MaxRetryDelay, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(10));
        Duration(failures, "OpenRouter:AttemptTimeout", router.AttemptTimeout, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(30));
        Duration(failures, "OpenRouter:TotalTimeout", router.TotalTimeout, router.AttemptTimeout, TimeSpan.FromHours(2));
    }

    private static void Range(List<string> failures, string name, double value, double min, double max)
    {
        if (value < min || value > max)
        {
            failures.Add($"Ai:{(name.Contains(':', StringComparison.Ordinal) ? name : "Gemini:" + name)} must be between {min} and {max}.");
        }
    }

    private static void Duration(List<string> failures, string name, TimeSpan value, TimeSpan min, TimeSpan max)
    {
        if (value < min || value > max)
        {
            failures.Add($"Ai:{(name.Contains(':', StringComparison.Ordinal) ? name : "Gemini:" + name)} must be between {min} and {max}.");
        }
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{0,79}$")]
    private static partial Regex ModelIdPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,59}/[A-Za-z0-9][A-Za-z0-9._:-]{0,79}$")]
    private static partial Regex OpenRouterModelPattern();
}

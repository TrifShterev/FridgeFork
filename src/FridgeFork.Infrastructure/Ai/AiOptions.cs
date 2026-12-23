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

    /// <summary><c>Ai:Fake:*</c>: switches for the offline fake client.</summary>
    public FakeAiOptions Fake { get; set; } = new();
}

/// <summary>How the offline fake simulates a failing primary model, so the fallback path can be exercised without a network.</summary>
public enum FakePrimaryFailure
{
    /// <summary>The primary model works. The default.</summary>
    None = 0,

    /// <summary>The primary model's call fails with a provider error (like HTTP 404 "model not available for this key").</summary>
    ProviderError = 1,

    /// <summary>The primary model answers with JSON that fails the response schema.</summary>
    InvalidOutput = 2,

    /// <summary>
    /// The primary model's answer is cut off (finish reason Truncated). Not a schema failure, so the client does not fall
    /// back by itself: the caller decides (the photo picker retries once on the fallback model).
    /// </summary>
    Truncated = 3,

    /// <summary>
    /// <c>AiTask.PickRecipePhoto</c> only: the primary model's answer is valid, but it names a slug that is not in the
    /// recipe's candidate list, for the recipes in <see cref="FakeAiOptions.PhotoPickBadSlugRefs"/> (every recipe when that
    /// list is empty). Other tasks are answered normally. Exercises the photo picker's per-recipe follow-up on the fallback model.
    /// </summary>
    OutOfListPhotoSlug = 4,
}

/// <summary>How the offline fake simulates failing fridge-vision models.</summary>
public enum FakeVisionFailure
{
    /// <summary>Vision works (subject to <c>Ai:Fake:PrimaryFailure</c>). The default.</summary>
    None = 0,

    /// <summary>Both the primary and the fallback vision call fail with a provider error (HTTP 503), so the scan ends as unavailable.</summary>
    Both = 1,
}

/// <summary>The <c>Ai:Fake</c> section.</summary>
public sealed class FakeAiOptions
{
    /// <summary><c>Ai:Fake:VisionFailure</c>: None (default) or Both (every DetectFridgeProducts call fails on both tiers).</summary>
    public FakeVisionFailure VisionFailure { get; set; } = FakeVisionFailure.None;

    /// <summary><c>Ai:Fake:PrimaryFailure</c>: None (default), ProviderError or InvalidOutput.</summary>
    public FakePrimaryFailure PrimaryFailure { get; set; } = FakePrimaryFailure.None;

    /// <summary>
    /// <c>Ai:Fake:PhotoPickBadSlugRefs</c>: the recipe references that get an out-of-list slug from the primary model when
    /// <see cref="PrimaryFailure"/> is <see cref="FakePrimaryFailure.OutOfListPhotoSlug"/>. Empty means every recipe.
    /// </summary>
    public IList<string> PhotoPickBadSlugRefs { get; set; } = [];

    /// <summary>The default for <see cref="FailTitlesContaining"/>.</summary>
    public const string DefaultFailTitlesContaining = "[fail-translation]";

    /// <summary>
    /// <c>Ai:Fake:FailTitlesContaining</c>: a user-recipe translation call whose recipe title contains this text (ordinal,
    /// ignoring case) fails with a provider error on every model, so the translator returns Failed. It lets an E2E test
    /// exercise the "translation missing" and retry path without a network. Empty or blank turns the switch off.
    /// </summary>
    public string? FailTitlesContaining { get; set; } = DefaultFailTitlesContaining;
}

/// <summary>
/// The tighter time budget of the user-facing instant path (<c>AiTask.TranslateUserRecipe</c>), which runs inside the
/// user's own HTTP request (<c>POST/PUT /me/recipes</c>, retry). It must end well before an ingress limit (about 240 s on
/// Azure Container Apps). Batch, importer and classification calls keep the normal timeouts.
/// </summary>
public sealed class UserRecipeTimeoutOptions
{
    /// <summary>One HTTP attempt. Real calls take 5 to 17 s.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>
    /// The whole user-recipe call: the primary model, its retries and the fallback model together. The primary model
    /// (with its retries) may use at most half of it, so a hung primary still leaves the fallback model time to answer.
    /// On expiry the call fails (the recipe is saved with its translation missing), and a cancelled caller token still propagates.
    /// </summary>
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(100);
}

/// <summary>
/// The time budget of the vision path (<c>AiTask.DetectFridgeProducts</c>), which runs inside the user's scan request.
/// </summary>
public sealed class VisionTimeoutOptions
{
    /// <summary>One HTTP attempt.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>The whole scan call: primary model, its retry and the fallback model together.</summary>
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(45);

    /// <summary>Transient retries (429, 5xx, timeout) of one model call.</summary>
    public int TransientRetries { get; set; } = 1;
}

/// <summary>
/// The <c>Ai:OpenRouter</c> section. Defaults are conservative.
/// <para>
/// <b>Model slugs, timeouts, retries and the per-model request flags in this section are SEED VALUES.</b> On the first read of an empty
/// AI configuration the API writes them to the database (SuperAdmin → AI Management); from then on the managed configuration wins and a
/// warning is logged when these settings differ from it. Hosts without a configuration store (unit tests, the benchmark, the importer on an
/// empty database) use them directly, in memory. The global settings (rate, caps, retry delays, temperature, structured outputs) are seeded the same way.
/// </para> The key belongs in user-secrets or the
/// <c>Ai__OpenRouter__ApiKey</c> environment variable, never in appsettings or the repo.
/// </summary>
public sealed class OpenRouterOptions
{
    /// <summary><c>Ai:OpenRouter:ApiKey</c>: sent only in the <c>Authorization: Bearer</c> header, never logged.</summary>
    public string? ApiKey { get; set; }

    public Uri BaseUrl { get; set; } = new("https://openrouter.ai/api/v1/");

    /// <summary>
    /// The model for every bulk job (translate, draft-shop-hints), run through the batch API. Sent exactly as
    /// configured. OpenRouter accepts both the base slug and the <c>:batch</c> variant and resolves the batch variant itself;
    /// we keep the explicit <c>:batch</c> id because that is the id it lists. A model with no batch variant (Gemma 4 has
    /// none) is answered with HTTP 400. If a submit fails, or a batch or item fails, the requests run one by one on
    /// <see cref="BulkFallbackModel"/> (with a warning).
    /// </summary>
    public string BulkModel { get; set; } = "openai/gpt-6-luna-pro:batch";

    /// <summary>
    /// The one-shot fallback of the bulk path: synchronous calls, one request at a time (Gemma, a different model from the
    /// bulk one). Empty, or equal to <see cref="BulkModel"/>, means no fallback.
    /// </summary>
    public string BulkFallbackModel { get; set; } = "google/gemma-4-31b-it";

    /// <summary>
    /// The model for instant (single-recipe) translation, run as synchronous chat completions: the primary model, with
    /// <see cref="FallbackModel"/> as the one-shot fallback.
    /// </summary>
    public string InstantModel { get; set; } = "google/gemma-4-31b-it";

    /// <summary>
    /// The model for synchronous classification (categories, diet traits, Mediterranean flag): the primary model, with
    /// <see cref="FallbackModel"/> as the one-shot fallback.
    /// </summary>
    public string ClassificationModel { get; set; } = "google/gemma-4-31b-it";

    /// <summary>
    /// The model a failed task is retried on, once. Used when the primary model (Gemma, for every task) fails after the
    /// normal retries with a non-transient error (not available or not permitted for the key, unsupported response_format,
    /// HTTP 4xx/5xx), or when its answer fails JSON-schema or length validation. Skipped when it equals the task's primary model.
    /// </summary>
    public string FallbackModel { get; set; } = "openai/gpt-6-luna-pro";

    /// <summary>The model that reads fridge photos (<c>AiTask.DetectFridgeProducts</c>). Pinned by the S0 benchmark (240 photos): best F1, first-party Google infrastructure.</summary>
    public string VisionModel { get; set; } = "google/gemini-3.5-flash-lite";

    /// <summary>
    /// The one-shot fallback of the vision task (Gemma, a different provider family from the primary). Empty, or equal to <see cref="VisionModel"/>, means no fallback (the
    /// benchmark relies on this to test one model at a time).
    /// </summary>
    public string VisionFallbackModel { get; set; } = "google/gemma-4-31b-it";

    /// <summary>True puts the image part before the text part in the user message. Default false (text first); the benchmark compares both.</summary>
    public bool VisionImageFirst { get; set; }

    /// <summary>
    /// Vision requests to a model whose slug starts with one of these send <c>reasoning: {enabled: false}</c>. Decided per
    /// request on the model used. Measured on 12 Nov 2026: every endpoint of the six candidate models lists <c>reasoning</c>
    /// (so <c>require_parameters</c> keeps all endpoints), Gemma 4 does not think by default (no switch needed), the Qwen
    /// models spend the whole 2,000-token budget on thinking (finish "length", no JSON) without it, and gpt-6-luna-pro cuts
    /// 41 s to 7 s. <c>google/gemini-3.5-flash-lite</c> answers HTTP 400 "Reasoning is mandatory", so it is NOT listed.
    /// </summary>
    public IList<string> VisionDisableReasoningForModelPrefixes { get; set; } = ["qwen/", "openai/gpt-6"];

    /// <summary><c>Ai:OpenRouter:Vision:*</c>: timeouts and retry of the vision task.</summary>
    public VisionTimeoutOptions Vision { get; set; } = new();

    /// <summary>Seed-only: the fallback model of a task (<see cref="VisionFallbackModel"/> for vision, <see cref="FallbackModel"/> for the rest). Read by <c>AiConfigSeeder</c> only; calls resolve through the router.</summary>
    public string? FallbackFor(FridgeFork.Application.Translation.Ai.AiTask task) => task switch
    {
        FridgeFork.Application.Translation.Ai.AiTask.DetectFridgeProducts => VisionFallbackModel,
        FridgeFork.Application.Translation.Ai.AiTask.VerifyRecipeServings => null, // never a fallback: see ServingsVerifierModel
        _ => FallbackModel,
    };

    /// <summary>
    /// The model of the servings verifier's synchronous retries (<c>verify-recipe-servings</c>). It is deliberately NOT Gemma, which made the original
    /// servings estimates, and the route is seeded with no fallback, so the check stays independent of the estimator.
    /// </summary>
    public string ServingsVerifierModel { get; set; } = "openai/gpt-6-luna-pro";

    /// <summary>The servings verifier's batch model (<c>bulk-verify-servings</c>). Also seeded with no fallback.</summary>
    public string ServingsVerifierBulkModel { get; set; } = "openai/gpt-6-luna-pro:batch";

    /// <summary>Seed-only: the primary model for a synchronous task. Read by <c>AiConfigSeeder</c> only; calls resolve through the router. Classification uses <see cref="ClassificationModel"/>, translation <see cref="InstantModel"/>.</summary>
    public string ModelFor(FridgeFork.Application.Translation.Ai.AiTask task) => task switch
    {
        FridgeFork.Application.Translation.Ai.AiTask.DetectFridgeProducts => VisionModel,
        FridgeFork.Application.Translation.Ai.AiTask.ClassifyRecipes
            or FridgeFork.Application.Translation.Ai.AiTask.ClassifyProducts
            or FridgeFork.Application.Translation.Ai.AiTask.ClassifyProductDiets
            or FridgeFork.Application.Translation.Ai.AiTask.ClassifyRecipeDiets
            or FridgeFork.Application.Translation.Ai.AiTask.PickRecipePhoto
            or FridgeFork.Application.Translation.Ai.AiTask.StructureRecipes
            or FridgeFork.Application.Translation.Ai.AiTask.DraftShopHints
            or FridgeFork.Application.Translation.Ai.AiTask.DraftProductAllergens
            or FridgeFork.Application.Translation.Ai.AiTask.MatchProductNutrition
            or FridgeFork.Application.Translation.Ai.AiTask.ClassifyDishTypes
            or FridgeFork.Application.Translation.Ai.AiTask.ClassifyYieldGroups => ClassificationModel,
        FridgeFork.Application.Translation.Ai.AiTask.VerifyRecipeServings => ServingsVerifierModel,
        _ => InstantModel,
    };

    /// <summary>
    /// True (default) sends a strict <c>json_schema</c> response format. False falls back to plain JSON mode
    /// (<c>json_object</c>) for a model without structured-output support; the schema is then not enforced by the
    /// provider, but Application validates every answer strictly either way.
    /// </summary>
    public bool StructuredOutputs { get; set; } = true;

    public double Temperature { get; set; } = 0.2;

    /// <summary>
    /// Models whose slug starts with one of these get no <c>temperature</c> in the request. The check runs per request on
    /// the model actually used, so Gemma (the primary) gets <see cref="Temperature"/> while <c>openai/gpt-6-luna-pro</c>
    /// (the fallback) does not: OpenRouter's model list gives it no temperature parameter, and with
    /// <c>provider.require_parameters</c> an unsupported parameter leaves no routable endpoint. Verify against the
    /// model's page when changing models.
    /// </summary>
    public IList<string> OmitTemperatureForModelPrefixes { get; set; } = ["openai/gpt-6", "google/gemini-3.5"];

    /// <summary>A hard cap on output tokens per synchronous call. Each request's own hint is capped by this value.</summary>
    public int MaxOutputTokens { get; set; } = 32_768;

    /// <summary>A hard cap on output tokens per batch request.</summary>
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

    /// <summary><c>Ai:OpenRouter:UserRecipe:*</c>: the tighter budget of the instant user-recipe translation (primary plus fallback).</summary>
    public UserRecipeTimeoutOptions UserRecipe { get; set; } = new();

    /// <summary>Seed-only: <see cref="BulkModel"/> exactly as configured (the explicit <c>:batch</c> id is the one OpenRouter lists).</summary>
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

    /// <summary><c>Ai:Gemini:UserRecipe:*</c>: the tighter budget of the instant user-recipe translation (Gemini has no fallback model).</summary>
    public UserRecipeTimeoutOptions UserRecipe { get; set; } = new();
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
        ValidateUserRecipe(failures, "Gemini:UserRecipe", gemini.UserRecipe);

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
                failures.Add("Ai:OpenRouter:BulkModel must be an OpenRouter model slug such as 'openai/gpt-6-luna-pro:batch'.");
            }

            if (!string.IsNullOrWhiteSpace(router.BulkFallbackModel))
            {
                RequireModel(failures, "BulkFallbackModel", router.BulkFallbackModel, "google/gemma-4-31b-it");
            }

            RequireModel(failures, "InstantModel", router.InstantModel, "google/gemma-4-31b-it");
            RequireModel(failures, "ClassificationModel", router.ClassificationModel, "google/gemma-4-31b-it");
            RequireModel(failures, "FallbackModel", router.FallbackModel, "openai/gpt-6-luna-pro");
            RequireModel(failures, "VisionModel", router.VisionModel, "google/gemini-3.5-flash-lite");
            if (!string.IsNullOrWhiteSpace(router.VisionFallbackModel))
            {
                RequireModel(failures, "VisionFallbackModel", router.VisionFallbackModel, "google/gemma-4-31b-it");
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
        ValidateUserRecipe(failures, "OpenRouter:UserRecipe", router.UserRecipe);
        if (router.Vision is null)
        {
            failures.Add("Ai:OpenRouter:Vision is missing.");
        }
        else
        {
            Duration(failures, "OpenRouter:Vision:AttemptTimeout", router.Vision.AttemptTimeout, TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(4));
            Duration(failures, "OpenRouter:Vision:TotalTimeout", router.Vision.TotalTimeout, router.Vision.AttemptTimeout, TimeSpan.FromMinutes(4));
            Range(failures, "OpenRouter:Vision:TransientRetries", router.Vision.TransientRetries, 1, 5);
        }
    }

    private static void ValidateUserRecipe(List<string> failures, string prefix, UserRecipeTimeoutOptions? budget)
    {
        if (budget is null)
        {
            failures.Add($"Ai:{prefix} is missing.");
            return;
        }

        // Capped at 4 minutes: the budget exists to end before an ingress limit (about 240 s).
        Duration(failures, prefix + ":AttemptTimeout", budget.AttemptTimeout, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(4));
        Duration(failures, prefix + ":TotalTimeout", budget.TotalTimeout, budget.AttemptTimeout, TimeSpan.FromMinutes(4));
    }

    private static void RequireModel(List<string> failures, string name, string? value, string example)
    {
        if (string.IsNullOrWhiteSpace(value) || !OpenRouterModelPattern().IsMatch(value))
        {
            failures.Add($"Ai:OpenRouter:{name} must be an OpenRouter model slug such as '{example}'.");
        }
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

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9.-]{0,79}\z")]
    private static partial Regex ModelIdPattern();

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,59}/[A-Za-z0-9][A-Za-z0-9._:-]{0,79}\z")]
    private static partial Regex OpenRouterModelPattern();
}

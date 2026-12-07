using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FridgeFork.Application.Tests.Vision;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.OpenRouter;
using FridgeFork.Infrastructure.Ai.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FridgeFork.Application.Tests.Translation.Routing;

/// <summary>A clock a test moves by hand (the router's 30-second version check, the catalogue's one-hour cache).</summary>
internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>An in-memory <see cref="IAiConfigStore"/> that counts its reads and can be made to fail. Writes other than the seed are not needed by the unit tests.</summary>
internal sealed class StubAiConfigStore : IAiConfigStore
{
    public AiConfigSnapshot? Snapshot { get; set; }

    public bool Throw { get; set; }

    public int LoadCalls { get; private set; }

    public int VersionCalls { get; private set; }

    public int SeedCalls { get; private set; }

    /// <summary>When true the store inserts missing routes like the real one; otherwise it behaves like a store without the method (returns 0).</summary>
    public bool SupportTopUp { get; set; }

    public int AddCalls { get; private set; }

    public Task<int> AddMissingRoutesAsync(IReadOnlyList<AiFeatureRouteConfig> routes, CancellationToken cancellationToken = default)
    {
        AddCalls++;
        if (!SupportTopUp || Snapshot is null)
        {
            return Task.FromResult(0);
        }

        var added = routes.Where(r => Snapshot.Routes.All(e => e.FeatureKey != r.FeatureKey)).ToArray();
        if (added.Length > 0)
        {
            Snapshot = Snapshot with { Routes = [.. Snapshot.Routes, .. added], ConfigVersion = Snapshot.ConfigVersion + 1 };
        }

        return Task.FromResult(added.Length);
    }

    public Task<AiConfigSnapshot?> LoadAsync(CancellationToken cancellationToken = default)
    {
        LoadCalls++;
        return Throw ? throw new InvalidOperationException("db down") : Task.FromResult(Snapshot);
    }

    public Task<long?> GetConfigVersionAsync(CancellationToken cancellationToken = default)
    {
        VersionCalls++;
        return Throw ? throw new InvalidOperationException("db down") : Task.FromResult(Snapshot?.ConfigVersion);
    }

    public Task<bool> SeedIfEmptyAsync(AiConfigSnapshot seed, CancellationToken cancellationToken = default)
    {
        SeedCalls++;
        if (Snapshot is not null)
        {
            return Task.FromResult(false);
        }

        Snapshot = seed;
        return Task.FromResult(true);
    }

    public Task<AiStoreResult<AiModelConfig>> AddModelAsync(AiModelCreate model, AiAuditEntry? audit, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<AiStoreResult<AiModelConfig>> UpdateModelAsync(Guid modelId, AiModelUpdate update, byte[]? expectedRowVersion, AiAuditEntry? audit, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<AiStoreResult<bool>> RemoveModelAsync(Guid modelId, AiAuditEntry? audit, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<AiStoreResult<AiFeatureRouteConfig>> UpdateRouteAsync(string featureKey, AiRouteUpdate update, byte[] expectedRowVersion, AiAuditEntry? audit, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<AiStoreResult<AiGlobalSettings>> UpdateSettingsAsync(AiSettingsUpdate update, AiAuditEntry? audit, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    /// <summary>Replaces a route and the settings as an admin write would, bumping the version.</summary>
    public void Bump(Func<AiConfigSnapshot, AiConfigSnapshot> change) => Snapshot = change(Snapshot!) with { ConfigVersion = Snapshot!.ConfigVersion + 1 };
}

/// <summary>Records every usage row; can be made to throw to prove recording never breaks an AI call.</summary>
internal sealed class RecordingUsageRecorder : IAiUsageRecorder
{
    private readonly List<AiCallRecord> _rows = [];
    private readonly List<AiBatchCompletionRecord> _batches = [];

    public bool Throw { get; set; }

    public IReadOnlyList<AiCallRecord> Rows
    {
        get
        {
            lock (_rows)
            {
                return [.. _rows];
            }
        }
    }

    public IReadOnlyList<AiBatchCompletionRecord> Batches
    {
        get
        {
            lock (_batches)
            {
                return [.. _batches];
            }
        }
    }

    public Task RecordAsync(AiCallRecord record, CancellationToken cancellationToken = default)
    {
        if (Throw)
        {
            throw new InvalidOperationException("recorder down");
        }

        lock (_rows)
        {
            _rows.Add(record);
        }

        return Task.CompletedTask;
    }

    public Task RecordBatchCompletionAsync(AiBatchCompletionRecord record, CancellationToken cancellationToken = default)
    {
        if (Throw)
        {
            throw new InvalidOperationException("recorder down");
        }

        lock (_batches)
        {
            _batches.Add(record);
        }

        return Task.CompletedTask;
    }
}

/// <summary>An OpenRouter client (and batch client) wired through the real router, usage sink and options, over a stub HTTP handler. Nothing leaves the process.</summary>
internal sealed class AiRoutingHarness : IDisposable
{
    public const string Key = "test-key-not-a-secret";

    private readonly ServiceProvider _services;

    public AiRoutingHarness(
        OpenRouterOptions? openRouter = null,
        Func<StubRequest, HttpResponseMessage>? answer = null,
        StubAiConfigStore? store = null,
        bool seedIfEmpty = true,
        ManualTimeProvider? clock = null,
        bool registerRecorder = true)
    {
        Options = new AiOptions { Provider = AiProvider.OpenRouter, OpenRouter = openRouter ?? new OpenRouterOptions() };
        Options.OpenRouter.ApiKey = Key;
        Store = store;
        Clock = clock ?? new ManualTimeProvider(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        Recorder = new RecordingUsageRecorder();
        Handler = new StubHttpHandler(answer ?? (_ => StubHttpHandler.Json(Envelope("{\"text\":\"hi\"}"))));

        var services = new ServiceCollection();
        services.AddLogging();
        if (store is not null)
        {
            services.AddSingleton<IAiConfigStore>(store);
        }

        if (registerRecorder)
        {
            services.AddSingleton<IAiUsageRecorder>(Recorder);
        }

        _services = services.BuildServiceProvider();
        RoutingOptions = new AiRoutingOptions { SeedIfEmpty = seedIfEmpty };
        Logger = new RecordingLogger<AiRouteProvider>();
        Provider = new AiRouteProvider(Options.AsOptions(), Microsoft.Extensions.Options.Options.Create(RoutingOptions), _services, Clock, Logger);
        Sink = new AiUsageSink(_services, Microsoft.Extensions.Options.Options.Create(RoutingOptions), new RecordingLogger<AiUsageSink>());
        var factory = new StubHttpClientFactory(Handler);
        Client = new OpenRouterClient(factory, Options.AsOptions(), Clock, new RecordingLogger<OpenRouterClient>(), Provider, Sink);
        Batch = new OpenRouterBatchClient(factory, Options.AsOptions(), Client, new RecordingLogger<OpenRouterBatchClient>(), Provider, Sink, Clock);
    }

    public AiOptions Options { get; }

    public StubAiConfigStore? Store { get; }

    public ManualTimeProvider Clock { get; }

    public RecordingUsageRecorder Recorder { get; }

    public StubHttpHandler Handler { get; }

    public AiRoutingOptions RoutingOptions { get; }

    public RecordingLogger<AiRouteProvider> Logger { get; }

    public AiRouteProvider Provider { get; }

    public AiUsageSink Sink { get; }

    public OpenRouterClient Client { get; }

    public OpenRouterBatchClient Batch { get; }

    public static AiSchema TextSchema { get; } = AiSchema.ObjectOf(new AiSchemaProperty("text", AiSchema.Text(100)));

    public static AiJsonRequest TextRequest(AiTask task = AiTask.ClassifyProducts, AiModelTier tier = AiModelTier.Primary, AiModelOverride? modelOverride = null) =>
        new(task, "system instruction", "{\"products\":[]}", TextSchema, 1_000, tier, task == AiTask.DetectFridgeProducts ? [new AiImagePart(new byte[] { 1, 2, 3, 4 }, "image/jpeg")] : null, modelOverride);

    /// <summary>A chat-completion envelope as OpenRouter returns it.</summary>
    public static string Envelope(string content, string servedModel = "served/model", decimal? cost = 0.001m) =>
        new JsonObject
        {
            ["id"] = "gen-1",
            ["model"] = servedModel,
            ["choices"] = new JsonArray(new JsonObject
            {
                ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = content },
                ["finish_reason"] = "stop",
            }),
            ["usage"] = cost is null
                ? new JsonObject { ["prompt_tokens"] = 1_000, ["completion_tokens"] = 500 }
                : new JsonObject { ["prompt_tokens"] = 1_000, ["completion_tokens"] = 500, ["cost"] = JsonValue.Create(cost.Value) },
        }.ToJsonString();

    public static string ModelOf(StubRequest request) => JsonNode.Parse(request.Body)!["model"]!.GetValue<string>();

    public void Dispose() => _services.Dispose();

    public static HttpResponseMessage Status(HttpStatusCode status, string message = "boom") =>
        new(status) { Content = new StringContent("{\"error\":{\"message\":\"" + message + "\"}}", Encoding.UTF8, "application/json") };
}

internal static class AiOptionsExtensions
{
    public static IOptions<AiOptions> AsOptions(this AiOptions options) => Microsoft.Extensions.Options.Options.Create(options);
}

/// <summary>The two option sets the parity tests run over: the shipped defaults, and every value overridden.</summary>
internal static class AiOptionScenarios
{
    public const string Defaults = "defaults";
    public const string Overridden = "overridden";
    public const string BlankFallbacks = "blank-fallbacks";

    public static OpenRouterOptions Build(string scenario) => scenario switch
    {
        Defaults => new OpenRouterOptions(),
        Overridden => new OpenRouterOptions
        {
            BulkModel = "vendor/bulk-x:batch",
            BulkFallbackModel = "vendor/bulk-fallback",
            InstantModel = "vendor/instant-x",
            ClassificationModel = "vendor/classify-x",
            WebSearchModel = "vendor/web-x",
            FallbackModel = "vendor/fallback-x",
            VisionModel = "vendor/vision-x",
            VisionFallbackModel = "vendor/vision-fallback",
            VisionImageFirst = true,
            VisionDisableReasoningForModelPrefixes = ["vendor/vision-x", "vendor/instant"],
            OmitTemperatureForModelPrefixes = ["vendor/classify", "vendor/fallback-x", "vendor/vision-fallback"],
            StructuredOutputs = false,
            Temperature = 0.7,
            MaxOutputTokens = 12_345,
            BulkMaxOutputTokens = 6_789,
            MaxRetryAttempts = 7,
            RetryBaseDelay = TimeSpan.FromMilliseconds(100),
            MaxRetryDelay = TimeSpan.FromSeconds(9),
            RequestsPerMinute = 33,
            MaxRequestsPerDay = 444,
            AttemptTimeout = TimeSpan.FromMinutes(2),
            TotalTimeout = TimeSpan.FromMinutes(7),
            UserRecipe = new UserRecipeTimeoutOptions { AttemptTimeout = TimeSpan.FromSeconds(31), TotalTimeout = TimeSpan.FromSeconds(91) },
            Vision = new VisionTimeoutOptions { AttemptTimeout = TimeSpan.FromSeconds(12), TotalTimeout = TimeSpan.FromSeconds(33), TransientRetries = 3 },
        },
        BlankFallbacks => new OpenRouterOptions
        {
            FallbackModel = string.Empty,
            VisionFallbackModel = "google/gemini-3.5-flash-lite",
            BulkFallbackModel = "  ",
        },
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null),
    };

    public static TheoryData<string> All => new() { Defaults, Overridden, BlankFallbacks };
}

internal static class LoggerExtensions
{
    public static int Count<T>(this RecordingLogger<T> logger, string text) =>
        logger.Lines.Count(line => line.Contains(text, StringComparison.Ordinal));
}

internal sealed class ThrowingHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
}

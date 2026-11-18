using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using FridgeFork.Application.Vision;
using FridgeFork.Infrastructure.Ai;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FridgeFork.Vision.Benchmark;

/// <summary>
/// Runs one model over the selected photos through the real <see cref="IFridgeVisionService"/> and the real OpenRouter
/// pipeline (AddAi). Each model runs with the vision fallback empty, so every call is the model's own answer.
/// </summary>
internal static class BenchmarkRunner
{
    private const string ApiProjectPath = "src/FridgeFork.Api/FridgeFork.Api.csproj";
    private const string ImageContentType = "image/jpeg";

    /// <summary>The user-secrets id of the API project, read from its csproj (never the secret itself).</summary>
    public static string ApiUserSecretsId(string repoRoot)
    {
        var csproj = File.ReadAllText(Path.Combine(repoRoot, ApiProjectPath));
        var match = Regex.Match(csproj, @"<UserSecretsId>\s*([^<\s]+)\s*</UserSecretsId>", RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            throw new InvalidOperationException("src/FridgeFork.Api has no UserSecretsId.");
        }

        return match.Groups[1].Value;
    }

    /// <summary>The configuration of one model run: user-secrets and environment first, then the benchmark's overrides.</summary>
    public static IConfiguration BuildConfiguration(string userSecretsId, BenchmarkArgs args, string model, bool imageFirst)
    {
        var overrides = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Ai:Provider"] = AiProvider.OpenRouter.ToString(),
            ["Ai:OpenRouter:VisionModel"] = model,
            // The benchmark measures one model at a time: no fallback, so a failure stays a failure.
            ["Ai:OpenRouter:VisionFallbackModel"] = string.Empty,
            ["Ai:OpenRouter:VisionImageFirst"] = imageFirst ? "true" : "false",
            ["Ai:OpenRouter:RequestsPerMinute"] = args.RequestsPerMinute.ToString(CultureInfo.InvariantCulture),
        };

        return new ConfigurationBuilder()
            .AddUserSecrets(userSecretsId)
            .AddEnvironmentVariables()
            .AddInMemoryCollection(overrides)
            .Build();
    }

    /// <summary>Builds the DI container for one configuration and checks the options the way the host would.</summary>
    public static ServiceProvider BuildServices(IConfiguration configuration, bool noReasoningSwitch)
    {
        var services = new ServiceCollection();
        services.AddAi(configuration);
        if (noReasoningSwitch)
        {
            services.PostConfigure<AiOptions>(options => options.OpenRouter.VisionDisableReasoningForModelPrefixes.Clear());
        }

        var provider = services.BuildServiceProvider(validateScopes: true);
        var options = provider.GetRequiredService<IOptions<AiOptions>>().Value;
        var check = new AiOptionsValidator().Validate(null, options);
        if (check.Failed)
        {
            provider.Dispose();
            throw new InvalidOperationException("The AI options are not valid: " + check.FailureMessage);
        }

        return provider;
    }

    /// <summary>One call per image, at most <paramref name="concurrency"/> at a time. Results come back in image order.</summary>
    public static async Task<IReadOnlyList<CallRecord>> RunModelAsync(
        IServiceProvider services,
        string model,
        bool imageFirst,
        IReadOnlyList<GroundTruthImage> images,
        string datasetDir,
        int concurrency,
        CancellationToken cancellationToken)
    {
        var service = services.GetRequiredService<IFridgeVisionService>();
        var progress = new Progress(model, imageFirst, images.Count);
        using var gate = new SemaphoreSlim(concurrency);

        var tasks = images.Select(async image =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                return await CallOneAsync(service, model, imageFirst, image, datasetDir, cancellationToken);
            }
            finally
            {
                gate.Release();
                progress.Tick();
            }
        });

        return await Task.WhenAll(tasks);
    }

    private static async Task<CallRecord> CallOneAsync(
        IFridgeVisionService service,
        string model,
        bool imageFirst,
        GroundTruthImage image,
        string datasetDir,
        CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var bytes = await File.ReadAllBytesAsync(Path.Combine(datasetDir, image.File), cancellationToken);
            var result = await service.DetectAsync(new FridgeVisionImage(bytes, ImageContentType), cancellationToken);
            var latencyMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var items = result.Items
                .Select(item => new PredictedItem(
                    item.Name,
                    FridgeVisionPrompts.ConfidenceCodes[(int)item.Confidence],
                    FridgeVisionPrompts.EvidenceCodes[(int)item.Evidence],
                    item.VisibleCount))
                .ToArray();
            return new CallRecord(
                model,
                imageFirst,
                image.File,
                image.SceneKind,
                image.HasFood,
                image.Items,
                Ok: true,
                Error: null,
                ImageQuality: FridgeVisionPrompts.QualityCodes[(int)result.ImageQuality],
                Items: items,
                InputTokens: result.Usage.InputTokens,
                OutputTokens: result.Usage.OutputTokens,
                CostUsd: result.Usage.CostUsd,
                LatencyMs: latencyMs);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A failed call is a data point, not a crash: it is recorded and scored as a failure.
            var latencyMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            return new CallRecord(
                model,
                imageFirst,
                image.File,
                image.SceneKind,
                image.HasFood,
                image.Items,
                Ok: false,
                Error: Describe(ex),
                ImageQuality: null,
                Items: [],
                InputTokens: null,
                OutputTokens: null,
                CostUsd: null,
                LatencyMs: latencyMs);
        }
    }

    /// <summary>One line, no newlines, capped. The messages come from the service and the provider; neither carries image bytes.</summary>
    public static string Describe(Exception ex)
    {
        var text = ex.GetType().Name + ": " + ex.Message;
        if (ex.InnerException is { } inner)
        {
            text += " (" + inner.GetType().Name + ": " + inner.Message + ")";
        }

        var oneLine = Regex.Replace(text, @"\s+", " ").Trim();
        return oneLine.Length <= 300 ? oneLine : oneLine[..300] + "...";
    }

    /// <summary>Writes a progress line to stderr every 20 images and at the end.</summary>
    private sealed class Progress(string model, bool imageFirst, int total)
    {
        private int _done;

        public void Tick()
        {
            var done = Interlocked.Increment(ref _done);
            if (done % 20 == 0 || done == total)
            {
                Console.Error.WriteLine($"  {model} (image-first {imageFirst.ToString().ToLowerInvariant()}): {done}/{total}");
            }
        }
    }
}

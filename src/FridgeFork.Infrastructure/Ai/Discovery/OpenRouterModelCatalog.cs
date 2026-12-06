using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Infrastructure.Ai.OpenRouter;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Ai.Discovery;

/// <summary>
/// <see cref="IAiModelDiscovery"/> over OpenRouter's <c>GET {BaseUrl}models</c>. It reads id, name, context length, input modalities,
/// supported parameters and pricing, converts the per-token prices to per-million-token prices, and marks a model
/// <c>BatchCapable</c> when a <c>:batch</c> id is listed for its base slug. The list is cached for one hour (a stale copy is served when a
/// refresh fails). The API key is sent when configured; the endpoint is public, so it also works without one. Registered only for
/// <c>Ai:Provider=OpenRouter</c>: with the Fake provider the fake catalogue is used and no request is ever sent.
/// </summary>
public sealed partial class OpenRouterModelCatalog(
    IHttpClientFactory httpClientFactory,
    IOptions<AiOptions> options,
    TimeProvider timeProvider,
    ILogger<OpenRouterModelCatalog> logger) : IAiModelDiscovery, IDisposable
{
    public const string HttpClientName = "FridgeFork.OpenRouter.Models";

    /// <summary>How long the list is cached.</summary>
    public static readonly TimeSpan CacheDuration = TimeSpan.FromHours(1);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private IReadOnlyList<AiCatalogueModel>? _cached;
    private DateTimeOffset _cachedAt;

    public async Task<IReadOnlyList<AiCatalogueModel>> ListAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        if (!forceRefresh && IsFresh())
        {
            return _cached!;
        }

        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (!forceRefresh && IsFresh())
            {
                return _cached!;
            }

            try
            {
                _cached = await FetchAsync(cancellationToken);
                _cachedAt = timeProvider.GetUtcNow();
            }
            catch (AiClientException) when (_cached is not null)
            {
                LogServingStale(logger);
                _cachedAt = timeProvider.GetUtcNow() - CacheDuration + TimeSpan.FromMinutes(5);
            }

            return _cached!;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<AiCatalogueModel?> FindAsync(string slug, bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        var list = await ListAsync(forceRefresh, cancellationToken);
        return list.FirstOrDefault(model => string.Equals(model.Slug, slug, StringComparison.Ordinal));
    }

    public void Dispose() => _lock.Dispose();

    /// <summary>Parses the body of <c>GET /models</c>. Lenient about missing fields; never throws on a bad entry (it is skipped).</summary>
    public static IReadOnlyList<AiCatalogueModel> Parse(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new AiClientException("OpenRouter returned a model list that is not valid JSON.", ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array)
            {
                throw new AiClientException("OpenRouter returned a model list without a 'data' array.");
            }

            var raw = new List<AiCatalogueModel>();
            foreach (var entry in data.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || Text(entry, "id") is not { Length: > 0 } id)
                {
                    continue;
                }

                var architecture = entry.TryGetProperty("architecture", out var a) && a.ValueKind == JsonValueKind.Object ? a : (JsonElement?)null;
                var pricing = entry.TryGetProperty("pricing", out var p) && p.ValueKind == JsonValueKind.Object ? p : (JsonElement?)null;
                raw.Add(new AiCatalogueModel(
                    id,
                    Text(entry, "name") ?? id,
                    entry.TryGetProperty("context_length", out var ctx) && ctx.ValueKind == JsonValueKind.Number && ctx.TryGetInt32(out var contextLength) ? contextLength : null,
                    architecture is { } arch ? StringArray(arch, "input_modalities") : [],
                    StringArray(entry, "supported_parameters"),
                    pricing is { } price ? PerMillion(price, "prompt") : null,
                    pricing is { } price2 ? PerMillion(price2, "completion") : null,
                    pricing is { } price3 ? Raw(price3, "image") : null,
                    pricing is { } price4 ? Raw(price4, "request") : null,
                    BatchCapable: false));
            }

            // A base model is batch-capable when its ":batch" id is listed. The ":batch" entry itself is a batch model.
            var batchBases = raw
                .Where(model => AiCompatibilityChecker.IsBatchSlug(model.Slug))
                .Select(model => model.Slug[..^AiCompatibilityChecker.BatchSuffix.Length])
                .ToHashSet(StringComparer.Ordinal);
            return raw
                .Select(model => model with { BatchCapable = AiCompatibilityChecker.IsBatchSlug(model.Slug) || batchBases.Contains(model.Slug) })
                .ToArray();
        }
    }

    private bool IsFresh() => _cached is not null && timeProvider.GetUtcNow() - _cachedAt < CacheDuration;

    private async Task<IReadOnlyList<AiCatalogueModel>> FetchAsync(CancellationToken cancellationToken)
    {
        var router = options.Value.OpenRouter;
        using var message = new HttpRequestMessage(HttpMethod.Get, OpenRouterHttp.Resolve(router.BaseUrl, "models"));
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrWhiteSpace(router.ApiKey))
        {
            message.Headers.TryAddWithoutValidation(OpenRouterHttp.AuthorizationHeader, "Bearer " + router.ApiKey);
        }

        HttpResponseMessage response;
        try
        {
            response = await httpClientFactory.CreateClient(HttpClientName).SendAsync(message, HttpCompletionOption.ResponseContentRead, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new AiClientException("Reading the OpenRouter model list failed.", ex);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var code = (int)response.StatusCode;
                throw new AiClientException($"OpenRouter returned HTTP {code} for the model list: {OpenRouterResponseParser.ParseErrorMessage(body)}") { StatusCode = code };
            }

            var models = Parse(body);
            LogFetched(logger, models.Count);
            return models;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static IReadOnlyList<string> StringArray(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return value.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString()!)
            .ToArray();
    }

    private static decimal? Raw(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String when decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
            JsonValueKind.Number when value.TryGetDecimal(out var number) => number,
            _ => null,
        };
    }

    /// <summary>OpenRouter prices are USD per token (as strings); the stored price is USD per million tokens.</summary>
    private static decimal? PerMillion(JsonElement element, string name) => Raw(element, name) is { } perToken ? perToken * 1_000_000m : null;

    [LoggerMessage(Level = LogLevel.Information, Message = "OpenRouter model list read: {Count} models")]
    private static partial void LogFetched(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refreshing the OpenRouter model list failed; serving the cached list")]
    private static partial void LogServingStale(ILogger logger);
}

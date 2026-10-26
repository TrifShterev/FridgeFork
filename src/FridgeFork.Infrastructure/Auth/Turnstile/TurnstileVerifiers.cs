using System.Net.Http.Json;
using System.Text.Json.Serialization;
using FridgeFork.Application.Abstractions.Auth;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Auth.Turnstile;

/// <summary>The Development / Testing verifier: every token passes. Never registered unless configured or defaulted.</summary>
public sealed class FakeTurnstileVerifier : ITurnstileVerifier
{
    public Task<bool> VerifyAsync(string token, string? remoteIp, CancellationToken cancellationToken) => Task.FromResult(true);
}

/// <summary>
/// Cloudflare Turnstile <c>siteverify</c>. Fails closed: a network error, a timeout, a non-success status or a missing
/// secret all count as a failed check.
/// </summary>
public sealed partial class CloudflareTurnstileVerifier(
    HttpClient http,
    IOptions<TurnstileOptions> options,
    ILogger<CloudflareTurnstileVerifier> logger) : ITurnstileVerifier
{
    public async Task<bool> VerifyAsync(string token, string? remoteIp, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.SecretKey) || string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var form = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["secret"] = settings.SecretKey,
            ["response"] = token,
        };
        if (!string.IsNullOrEmpty(remoteIp))
        {
            form["remoteip"] = remoteIp;
        }

        try
        {
            using var content = new FormUrlEncodedContent(form);
            using var response = await http.PostAsync(settings.SiteVerifyUrl, content, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                LogStatus(logger, (int)response.StatusCode);
                return false;
            }

            var result = await response.Content.ReadFromJsonAsync<SiteVerifyResponse>(cancellationToken);
            return result?.Success == true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            LogFailed(logger, ex);
            return false;
        }
    }

    private sealed record SiteVerifyResponse([property: JsonPropertyName("success")] bool Success);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Turnstile siteverify answered HTTP {StatusCode}; the check fails closed")]
    private static partial void LogStatus(ILogger logger, int statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Turnstile siteverify failed; the check fails closed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

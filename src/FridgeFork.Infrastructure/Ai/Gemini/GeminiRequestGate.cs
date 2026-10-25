using FridgeFork.Application.Translation.Ai;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Ai.Gemini;

/// <summary>
/// A process-wide gate in front of every Gemini HTTP attempt, retries included. It does two things:
/// <list type="bullet">
/// <item>paces attempts to <c>RequestsPerMinute</c>, keeping an even spacing between them;</item>
/// <item>enforces a hard <c>MaxRequestsPerDay</c> cap. Past it, <see cref="AiBudgetExceededException"/> is thrown and nothing is sent.</item>
/// </list>
/// The quota day runs from midnight in <c>QuotaTimeZone</c>. It falls back to UTC when the zone is unknown. Counts
/// are in memory only. The persistent monthly web-search cap is Phase 4, backed by WebSearchLog.
/// </summary>
public sealed class GeminiRequestGate(IOptions<AiOptions> options, TimeProvider timeProvider) : IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private DateOnly _quotaDay;
    private int _requestsToday;
    private DateTimeOffset _nextSlot = DateTimeOffset.MinValue;

    /// <summary>Attempts counted in the current quota day.</summary>
    public int RequestsToday => Volatile.Read(ref _requestsToday);

    /// <summary>Waits for the next pacing slot and counts one attempt. Throws when the daily budget is used up.</summary>
    public async Task AcquireAsync(CancellationToken cancellationToken)
    {
        var gemini = options.Value.Gemini;
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var now = timeProvider.GetUtcNow();
            var day = QuotaDay(now, gemini.QuotaTimeZone);
            if (day != _quotaDay)
            {
                _quotaDay = day;
                Volatile.Write(ref _requestsToday, 0);
            }

            if (_requestsToday >= gemini.MaxRequestsPerDay)
            {
                throw new AiBudgetExceededException(
                    $"The Gemini budget of {gemini.MaxRequestsPerDay} requests per day (Ai:Gemini:MaxRequestsPerDay) is used up. Resume after midnight ({gemini.QuotaTimeZone}).");
            }

            var wait = _nextSlot - now;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, timeProvider, cancellationToken);
                now = _nextSlot;
            }

            Volatile.Write(ref _requestsToday, _requestsToday + 1);
            _nextSlot = now + (TimeSpan.FromMinutes(1) / gemini.RequestsPerMinute);
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Dispose() => _lock.Dispose();

    /// <summary>The quota day <paramref name="utcNow"/> falls in, in <paramref name="timeZoneId"/> (UTC if the zone is unknown).</summary>
    public static DateOnly QuotaDay(DateTimeOffset utcNow, string? timeZoneId)
    {
        var zone = !string.IsNullOrWhiteSpace(timeZoneId) && TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var found)
            ? found
            : TimeZoneInfo.Utc;
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utcNow, zone).DateTime);
    }
}

/// <summary>Runs <see cref="GeminiRequestGate"/> inside the retry pipeline, so every attempt is paced and counted.</summary>
internal sealed class GeminiQuotaHandler(GeminiRequestGate gate) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await gate.AcquireAsync(cancellationToken);
        return await base.SendAsync(request, cancellationToken);
    }
}

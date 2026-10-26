using FridgeFork.Application.Translation.Ai;
using Microsoft.Extensions.Options;

namespace FridgeFork.Infrastructure.Ai.OpenRouter;

/// <summary>
/// A process-wide gate in front of every OpenRouter HTTP attempt, retries included:
/// <list type="bullet">
/// <item>every attempt is paced to <c>RequestsPerMinute</c>;</item>
/// <item>billable attempts (POST: chat completions and batch submits) also count against the hard
/// <c>MaxRequestsPerDay</c> cap. Past it, <see cref="AiBudgetExceededException"/> is thrown and nothing is sent.
/// Polls (GET) and deletes are paced but not counted, so a day-long batch wait cannot use up the budget.</item>
/// </list>
/// The day is a UTC day. Counts are in memory only.
/// </summary>
public sealed class OpenRouterRequestGate(IOptions<AiOptions> options, TimeProvider timeProvider) : IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private DateOnly _day;
    private int _billableToday;
    private DateTimeOffset _nextSlot = DateTimeOffset.MinValue;

    /// <summary>Billable attempts counted in the current UTC day.</summary>
    public int BillableRequestsToday => Volatile.Read(ref _billableToday);

    public async Task AcquireAsync(bool billable, CancellationToken cancellationToken)
    {
        var router = options.Value.OpenRouter;
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var now = timeProvider.GetUtcNow();
            var day = DateOnly.FromDateTime(now.UtcDateTime);
            if (day != _day)
            {
                _day = day;
                Volatile.Write(ref _billableToday, 0);
            }

            if (billable && _billableToday >= router.MaxRequestsPerDay)
            {
                throw new AiBudgetExceededException(
                    $"The OpenRouter budget of {router.MaxRequestsPerDay} requests per day (Ai:OpenRouter:MaxRequestsPerDay) is used up. Resume after midnight UTC.");
            }

            var wait = _nextSlot - now;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, timeProvider, cancellationToken);
                now = _nextSlot;
            }

            if (billable)
            {
                Volatile.Write(ref _billableToday, _billableToday + 1);
            }

            _nextSlot = now + (TimeSpan.FromMinutes(1) / router.RequestsPerMinute);
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Dispose() => _lock.Dispose();
}

/// <summary>Runs <see cref="OpenRouterRequestGate"/> inside the retry pipeline, so every attempt is paced and counted.</summary>
internal sealed class OpenRouterQuotaHandler(OpenRouterRequestGate gate) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await gate.AcquireAsync(request.Method == HttpMethod.Post, cancellationToken);
        return await base.SendAsync(request, cancellationToken);
    }
}

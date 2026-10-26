using System.Collections.Concurrent;
using FridgeFork.Application.Abstractions.Auth;

namespace FridgeFork.Infrastructure.Auth.Sessions;

/// <summary>
/// <see cref="ISessionActivity"/> in process memory (the deployment runs a single replica). Entries are pruned as they
/// age out: activity after a day without requests (longer than any admin session can live), ended sessions once every
/// access token issued for them has expired.
/// </summary>
public sealed class InMemorySessionActivity(AuthSettings settings, TimeProvider timeProvider) : ISessionActivity
{
    private static readonly TimeSpan ActivityRetention = TimeSpan.FromDays(1);
    private const int PruneEvery = 256;

    private readonly ConcurrentDictionary<Guid, DateTime> _lastActivity = new();
    private readonly ConcurrentDictionary<Guid, DateTime> _ended = new();
    private int _writes;

    public void Touch(Guid sessionId, DateTime nowUtc)
    {
        _lastActivity.AddOrUpdate(sessionId, nowUtc, (_, previous) => previous > nowUtc ? previous : nowUtc);
        MaybePrune();
    }

    public DateTime? LastActivity(Guid sessionId) => _lastActivity.TryGetValue(sessionId, out var at) ? at : null;

    public void End(Guid sessionId, DateTime nowUtc)
    {
        _ended[sessionId] = nowUtc;
        _lastActivity.TryRemove(sessionId, out _);
        MaybePrune();
    }

    public bool IsEnded(Guid sessionId) => _ended.ContainsKey(sessionId);

    private void MaybePrune()
    {
        if (Interlocked.Increment(ref _writes) % PruneEvery != 0)
        {
            return;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        foreach (var (id, at) in _lastActivity)
        {
            if (now - at > ActivityRetention)
            {
                _lastActivity.TryRemove(id, out _);
            }
        }

        // An ended session must stay known while any of its access tokens can still be valid (lifetime + clock skew).
        var endedRetention = settings.AccessTokenLifetime + TimeSpan.FromMinutes(5);
        foreach (var (id, at) in _ended)
        {
            if (now - at > endedRetention)
            {
                _ended.TryRemove(id, out _);
            }
        }
    }
}

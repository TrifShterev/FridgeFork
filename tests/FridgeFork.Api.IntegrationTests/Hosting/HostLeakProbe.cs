using System.Collections.Concurrent;

namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary>
/// Diagnostics for the memory of a long run: remembers every API host a test started (weakly) and, when a database collection
/// ends, reports how many of them a full GC still finds reachable. A disposed host that is still reachable is a leak (a test
/// instance, a static or an event handler keeps it); the line is printed once per collection to the test process's console.
/// </summary>
internal static class HostLeakProbe
{
    private static readonly ConcurrentBag<WeakReference> Hosts = [];
    private static readonly List<WeakReference> Oldest = [];

    private static int _pathSearched;

    public static void Track(object host)
    {
        var reference = new WeakReference(host);
        Hosts.Add(reference);
        lock (Oldest)
        {
            if (Oldest.Count < 3)
            {
                Oldest.Add(reference);
            }
        }
    }

    public static string Report()
    {
        for (var pass = 0; pass < 3; pass++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        var heap = GC.GetTotalMemory(forceFullCollection: true);
        var alive = Hosts.Count(host => host.IsAlive);
        var path = string.Empty;
        if (alive > 0 && Environment.GetEnvironmentVariable(RetentionPathFinder.EnableVariable) == "1" && Interlocked.Exchange(ref _pathSearched, 1) == 0)
        {
            var disposed = typeof(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>)
                .GetField("_disposed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var chain = RetentionPathFinder.FindPath(
                o => o is DbApiFactory factory && disposed?.GetValue(factory) is true && Oldest.ToArray().Any(w => ReferenceEquals(w.Target, factory)),
                TimeSpan.FromMinutes(6));
            path = "\n[retention] " + (chain is null ? "no chain from managed statics to a disposed factory" : "a disposed factory is reachable:\n    " + chain);
        }

        return $"hosts started {Hosts.Count}, reachable after a full GC {alive}; managed heap {heap / (1024 * 1024)} MB; working set {Environment.WorkingSet / (1024 * 1024)} MB" + path;
    }
}

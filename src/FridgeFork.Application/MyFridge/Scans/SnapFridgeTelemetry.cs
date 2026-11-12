using System.Diagnostics.Metrics;
using FridgeFork.Application.Abstractions.Fridge;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.MyFridge.Scans;

/// <summary>
/// The <c>FridgeFork.SnapFridge</c> meter (<see cref="System.Diagnostics.Metrics"/>), ready for an exporter. Tags never carry
/// user data: only fixed outcome codes. Image bytes and user text are never recorded.
/// </summary>
public static class SnapFridgeTelemetry
{
    public const string MeterName = "FridgeFork.SnapFridge";

    private static readonly Meter Meter = new(MeterName);

    /// <summary>Scan requests by <c>outcome</c>: completed, repeated, failed, quota-exceeded, cap-reached, image-rejected.</summary>
    public static readonly Counter<long> Scans = Meter.CreateCounter<long>("snapfridge.scans", description: "SnapMyFridge scan requests by outcome.");

    /// <summary>Scans answered by the fallback model.</summary>
    public static readonly Counter<long> Fallbacks = Meter.CreateCounter<long>("snapfridge.fallbacks", description: "Scans answered by the fallback model.");

    /// <summary>Vision latency of completed scans.</summary>
    public static readonly Histogram<double> Latency = Meter.CreateHistogram<double>("snapfridge.latency", unit: "ms", description: "Vision latency of completed scans.");

    /// <summary>Provider cost of completed scans.</summary>
    public static readonly Counter<double> Cost = Meter.CreateCounter<double>("snapfridge.cost", unit: "USD", description: "Provider cost of scans.");

    /// <summary>Detections shown, by <c>review</c> state.</summary>
    public static readonly Counter<long> Detections = Meter.CreateCounter<long>("snapfridge.detections", description: "Detections shown by review state.");

    /// <summary>Confirm decisions, by <c>outcome</c>: accepted, edited, rejected, user-added.</summary>
    public static readonly Counter<long> Decisions = Meter.CreateCounter<long>("snapfridge.decisions", description: "Confirm decisions by outcome.");

    internal static void CountScan(string outcome) => Scans.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
}

/// <summary>
/// The monthly cap of all users (<see cref="SnapFridgeOptions.MonthlyCap"/>). Singleton: it remembers which month it already
/// warned about, so the 80% warning and the cap-reached error are logged once per month each.
/// </summary>
public sealed partial class ScanMonthlyCap(SnapFridgeOptions options, ILogger<ScanMonthlyCap> logger)
{
    private int _warnedMonth;
    private int _reachedMonth;

    /// <summary>
    /// Throws <see cref="ScanUnavailableException"/> (503, <c>Retry-After</c> until the next UTC month) when the scans of this
    /// UTC month have reached the cap; logs a warning once when they pass 80%. Returns the month-to-date count.
    /// </summary>
    public async Task<int> EnsureAvailableAsync(IFridgeScanStore store, DateTime nowUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        var cap = Math.Max(0, options.MonthlyCap);
        var monthStart = SnapFridgeRules.MonthStart(nowUtc);
        var monthKey = (monthStart.Year * 100) + monthStart.Month;
        var count = await store.CountSinceAsync(monthStart, cancellationToken);

        if (count >= cap)
        {
            if (Interlocked.Exchange(ref _reachedMonth, monthKey) != monthKey)
            {
                LogCapReached(logger, count, cap);
            }

            SnapFridgeTelemetry.CountScan("cap-reached");
            throw new ScanUnavailableException(monthStart.AddMonths(1) - nowUtc);
        }

        if (count >= cap * SnapFridgeRules.CapWarningFraction && Interlocked.Exchange(ref _warnedMonth, monthKey) != monthKey)
        {
            LogCapWarning(logger, count, cap);
        }

        return count;
    }

    [LoggerMessage(EventId = 7301, Level = LogLevel.Warning, Message = "SnapMyFridge monthly cap at 80%: {Count} of {Cap} scans this month")]
    private static partial void LogCapWarning(ILogger logger, int count, int cap);

    [LoggerMessage(EventId = 7302, Level = LogLevel.Error, Message = "SnapMyFridge monthly cap reached: {Count} of {Cap} scans this month; scans answer 503 until the next month")]
    private static partial void LogCapReached(ILogger logger, int count, int cap);
}

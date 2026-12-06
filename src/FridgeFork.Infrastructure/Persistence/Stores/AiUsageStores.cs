using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>Writes usage rows through a private context so it never shares a tracked context with the caller.</summary>
public sealed class AiUsageRecorder(DbContextOptions<FridgeForkDbContext> options) : IAiUsageRecorder
{
    public async Task RecordAsync(AiCallRecord r, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        await using var db = new FridgeForkDbContext(options);
        db.AiCallLogs.Add(new AiCallLog
        {
            CreatedAt = r.CreatedAt,
            FeatureKey = r.FeatureKey,
            Mode = r.Mode,
            Tier = r.Tier,
            RequestedModel = r.RequestedModel,
            ServedModel = r.ServedModel,
            Outcome = r.Outcome,
            HttpStatus = r.HttpStatus,
            PromptTokens = r.PromptTokens,
            CompletionTokens = r.CompletionTokens,
            ReasoningTokens = r.ReasoningTokens,
            CachedTokens = r.CachedTokens,
            CostUsd = r.CostUsd,
            CostEstimated = r.CostEstimated,
            LatencyMs = r.LatencyMs,
            BatchId = r.BatchId,
            ItemCount = r.ItemCount,
            Source = r.Source,
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task RecordBatchCompletionAsync(AiBatchCompletionRecord r, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        await using var db = new FridgeForkDbContext(options);
        db.AiCallLogs.Add(new AiCallLog
        {
            CreatedAt = r.CreatedAt,
            FeatureKey = r.FeatureKey,
            Mode = AiExecutionMode.Batch,
            Tier = AiCallTier.Primary,
            RequestedModel = r.RequestedModel,
            Outcome = r.ItemCount > 0 && r.FailedItems >= r.ItemCount ? AiCallOutcome.HttpError : AiCallOutcome.Success,
            PromptTokens = (int)Math.Min(int.MaxValue, r.PromptTokens),
            CompletionTokens = (int)Math.Min(int.MaxValue, r.CompletionTokens),
            ReasoningTokens = (int)Math.Min(int.MaxValue, r.ReasoningTokens),
            CachedTokens = (int)Math.Min(int.MaxValue, r.CachedTokens),
            CostUsd = r.CostUsd,
            CostEstimated = r.CostEstimated,
            LatencyMs = 0,
            BatchId = r.BatchId,
            ItemCount = r.ItemCount,
            Source = r.Source,
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed class AiUsageReader(FridgeForkDbContext db) : IAiUsageReader
{
    private const int MaxRangeDays = 400;

    private IQueryable<AiCallLog> Filter(DateTimeOffset from, DateTimeOffset to, string? feature, string? model)
    {
        if (to - from > TimeSpan.FromDays(MaxRangeDays))
        {
            from = to - TimeSpan.FromDays(MaxRangeDays);
        }

        var q = db.AiCallLogs.AsNoTracking().Where(l => l.CreatedAt >= from && l.CreatedAt < to);
        if (!string.IsNullOrWhiteSpace(feature))
        {
            q = q.Where(l => l.FeatureKey == feature);
        }

        if (!string.IsNullOrWhiteSpace(model))
        {
            q = q.Where(l => l.RequestedModel == model);
        }

        return q;
    }

    private sealed record Slim(DateTimeOffset CreatedAt, string FeatureKey, string RequestedModel, AiCallTier Tier, AiCallOutcome Outcome,
        int PromptTokens, int CompletionTokens, int ReasoningTokens, int CachedTokens, decimal CostUsd, int LatencyMs, int ItemCount);

    public async Task<AiUsageReport> GetUsageAsync(AiUsageQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        // One narrow projection over the bounded range (indexed on CreatedAt); grouping and percentiles are done in memory.
        var rows = await Filter(query.From, query.To, query.FeatureKey, query.Model)
            .Select(l => new Slim(l.CreatedAt, l.FeatureKey, l.RequestedModel, l.Tier, l.Outcome, l.PromptTokens, l.CompletionTokens,
                l.ReasoningTokens, l.CachedTokens, l.CostUsd, l.LatencyMs, l.ItemCount))
            .ToListAsync(cancellationToken);

        var groups = rows
            .GroupBy(r => query.GroupBy switch
            {
                AiUsageGroupBy.Day => r.CreatedAt.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                AiUsageGroupBy.Feature => r.FeatureKey,
                _ => r.RequestedModel,
            }, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => Aggregate(g.Key, g))
            .ToList();
        return new AiUsageReport(query, groups, Aggregate("total", rows));
    }

    private static AiUsageRow Aggregate(string key, IEnumerable<Slim> source)
    {
        var list = source as IReadOnlyCollection<Slim> ?? source.ToList();
        var byOutcome = list.Where(r => r.Outcome != AiCallOutcome.Success)
            .GroupBy(r => r.Outcome).ToDictionary(g => g.Key, g => (long)g.Count());
        var lat = list.Select(r => r.LatencyMs).Order().ToArray();
        return new AiUsageRow(
            key,
            list.Count,
            list.Sum(r => (long)r.ItemCount),
            list.Sum(r => (long)r.PromptTokens),
            list.Sum(r => (long)r.CompletionTokens),
            list.Sum(r => (long)r.ReasoningTokens),
            list.Sum(r => (long)r.CachedTokens),
            list.Sum(r => r.CostUsd),
            byOutcome.Values.Sum(),
            byOutcome,
            list.Count(r => r.Tier == AiCallTier.Fallback),
            Percentile(lat, 0.50),
            Percentile(lat, 0.95));
    }

    private static int? Percentile(int[] sorted, double p)
    {
        if (sorted.Length == 0)
        {
            return null;
        }

        var idx = (int)Math.Ceiling(p * sorted.Length) - 1;
        return sorted[Math.Clamp(idx, 0, sorted.Length - 1)];
    }

    public async Task<AiUsageRow> GetMonthToDateAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var utc = now.UtcDateTime;
        var start = new DateTimeOffset(new DateTime(utc.Year, utc.Month, 1, 0, 0, 0, DateTimeKind.Utc));
        var report = await GetUsageAsync(new AiUsageQuery(start, now, null, null, AiUsageGroupBy.Day), cancellationToken);
        return report.Totals with { Key = start.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture) };
    }

    public async Task<IReadOnlyList<AiErrorEntry>> GetErrorsAsync(
        DateTimeOffset from, DateTimeOffset to, string? featureKey, string? model, int take, CancellationToken cancellationToken = default)
    {
        take = Math.Clamp(take, 1, 500);
        return await Filter(from, to, featureKey, model)
            .Where(l => l.Outcome != AiCallOutcome.Success)
            .OrderByDescending(l => l.CreatedAt)
            .Take(take)
            .Select(l => new AiErrorEntry(l.CreatedAt, l.FeatureKey, l.Tier, l.RequestedModel, l.Outcome, l.HttpStatus, l.LatencyMs, l.Source))
            .ToListAsync(cancellationToken);
    }
}

public sealed class AiModelTestStore(FridgeForkDbContext db) : IAiModelTestStore
{
    public async Task AddAsync(AiModelTestRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (run.Id == Guid.Empty)
        {
            run.Id = Guid.NewGuid();
        }

        db.AiModelTestRuns.Add(run);
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task<AiModelTestRun?> GetLatestPassingAsync(Guid modelId, string featureKey, DateTimeOffset since, CancellationToken cancellationToken = default) =>
        db.AiModelTestRuns.AsNoTracking()
            .Where(t => t.ModelId == modelId && t.FeatureKey == featureKey && t.Passed && t.CreatedAt >= since)
            .OrderByDescending(t => t.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<AiModelTestRun>> ListForModelAsync(Guid modelId, int take, CancellationToken cancellationToken = default) =>
        await db.AiModelTestRuns.AsNoTracking()
            .Where(t => t.ModelId == modelId)
            .OrderByDescending(t => t.CreatedAt)
            .Take(Math.Clamp(take, 1, 500))
            .ToListAsync(cancellationToken);
}

/// <summary>Bounded retention delete of old usage rows: one statement, oldest first, served by the CreatedAt index.</summary>
public sealed class AiCallLogRetention(FridgeForkDbContext db) : FridgeFork.Application.Abstractions.Ai.IAiCallLogRetention
{
    public Task<int> DeleteOlderThanAsync(DateTimeOffset cutoff, int maxRows, CancellationToken cancellationToken = default)
    {
        if (maxRows <= 0)
        {
            return Task.FromResult(0);
        }

        var oldest = db.AiCallLogs
            .Where(l => l.CreatedAt < cutoff)
            .OrderBy(l => l.CreatedAt)
            .Take(maxRows)
            .Select(l => l.Id);
        return db.AiCallLogs.Where(l => oldest.Contains(l.Id)).ExecuteDeleteAsync(cancellationToken);
    }
}

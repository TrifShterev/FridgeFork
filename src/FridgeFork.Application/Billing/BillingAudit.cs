using System.Text.Json;
using System.Text.Json.Nodes;
using FridgeFork.Application.Abstractions.Auditing;

namespace FridgeFork.Application.Billing;

/// <summary>
/// Audit rows of billing steps that can run again (a webhook delivered twice, a job repeated after a failure): the row is
/// written only when the same one (action, target and details) is not there yet. That makes the audit row an ordinary
/// repeatable step, so it can stand before the save that marks the work as done and is neither lost nor doubled. The caller
/// keeps parallel runs for the same subscription apart (the customer lock of <see cref="HandlePaymentWebhookHandler"/>, or the
/// one billing job); role changes do not need this, their audit row is part of the role's own transaction.
/// </summary>
public sealed class BillingAudit(IAuditLogWriter writer, IAuditLogReader reader, TimeProvider timeProvider)
{
    /// <summary>
    /// How far back an earlier row is looked for. The provider repeats a failed event for three days, and its dashboard can
    /// resend one for up to 30 days. The limit also keeps the read on the index over the time.
    /// </summary>
    private static readonly TimeSpan LookBack = TimeSpan.FromDays(31);

    /// <summary>Writes <paramref name="entry"/> unless the same row was written in the last 31 days. True when it was written now.</summary>
    /// <param name="entry">The row.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="key">
    /// The one field of the details that makes two rows "the same" (e.g. the invoice id); needed when another field holds the
    /// current time. Null: all details must be equal.
    /// </param>
    public async Task<bool> WriteOnceAsync(AuditEntry entry, CancellationToken cancellationToken, string? key = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var wanted = Identity(entry.DetailsJson, key);
        if ((await EarlierAsync(entry, max: 100, cancellationToken)).Any(row => string.Equals(Identity(row.DetailsJson, key), wanted, StringComparison.Ordinal)))
        {
            return false;
        }

        await writer.WriteAsync(entry, cancellationToken);
        return true;
    }

    /// <summary>
    /// Writes <paramref name="entry"/> unless the <b>newest</b> row of this action and target is the same one: for a state that
    /// may go back and forth, where the same details can rightly appear again later.
    /// </summary>
    /// <param name="entry">The row.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="except">A field of the details that is not compared, because it holds the current time and a repeat gives another one.</param>
    public async Task WriteUnlessLatestAsync(AuditEntry entry, CancellationToken cancellationToken, string? except = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var latest = (await EarlierAsync(entry, max: 1, cancellationToken)).FirstOrDefault();
        if (latest is not null && string.Equals(Without(latest.DetailsJson, except), Without(entry.DetailsJson, except), StringComparison.Ordinal))
        {
            return;
        }

        await writer.WriteAsync(entry, cancellationToken);
    }

    /// <summary>
    /// Whether <paramref name="action"/> was audited for this target in the last 31 days: for work whose audit row is its last
    /// step, so a missing row means that it was not finished.
    /// </summary>
    public async Task<bool> ExistsAsync(string action, string targetType, string targetId, CancellationToken cancellationToken) =>
        (await EarlierAsync(new AuditEntry(null, action, targetType, targetId), max: 1, cancellationToken)).Count > 0;

    /// <summary>Earlier rows of the same action and target, newest first.</summary>
    private async Task<IReadOnlyList<AuditLogRow>> EarlierAsync(AuditEntry entry, int max, CancellationToken cancellationToken) =>
        (await reader.ListAsync(
            new AuditLogQuery(
                ActorId: null,
                ActorEmail: null,
                entry.Action,
                entry.TargetType,
                entry.TargetId,
                From: timeProvider.GetUtcNow().UtcDateTime - LookBack,
                To: null,
                Page: 1,
                PageSize: max),
            cancellationToken)).Items;

    private static string? Without(string? detailsJson, string? field)
    {
        if (field is null || detailsJson is null || JsonNode.Parse(detailsJson) is not JsonObject details)
        {
            return detailsJson;
        }

        _ = details.Remove(field);
        return details.ToJsonString();
    }

    private static string? Identity(string? detailsJson, string? key)
    {
        if (key is null || detailsJson is null)
        {
            return detailsJson;
        }

        using var details = JsonDocument.Parse(detailsJson);
        return details.RootElement.TryGetProperty(key, out var value) ? value.ToString() : null;
    }
}

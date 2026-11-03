using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Domain.Moderation;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Appends audit rows through a private DbContext, so only the audit row is committed and pending changes
/// of the request's shared context are never saved as a side effect.
/// </summary>
public sealed class AuditLogWriter(DbContextOptions<FridgeForkDbContext> options, TimeProvider time) : IAuditLogWriter
{
    public async Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        await using var db = new FridgeForkDbContext(options);
        db.AuditLogs.Add(new AuditLog
        {
            ActorId = entry.ActorId,
            Action = entry.Action,
            TargetType = entry.TargetType,
            TargetId = entry.TargetId,
            Ip = entry.Ip,
            At = time.GetUtcNow().UtcDateTime,
            DetailsJson = entry.DetailsJson,
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}

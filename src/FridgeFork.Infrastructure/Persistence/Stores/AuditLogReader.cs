using FridgeFork.Application.Abstractions.Auditing;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Reads audit rows for the admin viewer (see <see cref="IAuditLogReader"/>). One EF Core LINQ query on a private context:
/// every filter value is a SQL parameter, and the LIKE pattern for an action family is escaped.
/// </summary>
public sealed class AuditLogReader(DbContextOptions<FridgeForkDbContext> options) : IAuditLogReader
{
    private const string LikeEscape = "\\";

    public async Task<AuditLogPage> ListAsync(AuditLogQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await using var db = new FridgeForkDbContext(options);

        var rows = db.AuditLogs.AsNoTracking().AsQueryable();

        if (query.ActorId is { } actorId)
        {
            rows = rows.Where(a => a.ActorId == actorId);
        }

        if (!string.IsNullOrWhiteSpace(query.ActorEmail))
        {
            var email = query.ActorEmail.Trim();
            var actors = db.Users.AsNoTracking().Where(u => u.Email != null && u.Email.Contains(email)).Select(u => u.Id);
            rows = rows.Where(a => a.ActorId != null && actors.Contains(a.ActorId.Value));
        }

        if (!string.IsNullOrWhiteSpace(query.Action))
        {
            var action = query.Action.Trim();
            var family = EscapeLike(action) + ".%";
            rows = rows.Where(a => a.Action == action || EF.Functions.Like(a.Action, family, LikeEscape));
        }

        if (!string.IsNullOrEmpty(query.TargetType))
        {
            var targetType = query.TargetType;
            rows = rows.Where(a => a.TargetType == targetType);
        }

        if (!string.IsNullOrEmpty(query.TargetId))
        {
            var targetId = query.TargetId;
            rows = rows.Where(a => a.TargetId == targetId);
        }

        if (query.From is { } from)
        {
            rows = rows.Where(a => a.At >= from);
        }

        if (query.To is { } to)
        {
            rows = rows.Where(a => a.At < to);
        }

        var total = await rows.CountAsync(cancellationToken);
        var page = await rows
            .OrderByDescending(a => a.At)
            .ThenByDescending(a => a.Id)
            .Skip((Math.Max(query.Page, 1) - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        var actorIds = page.Where(a => a.ActorId != null).Select(a => a.ActorId!.Value).Distinct().ToList();
        var people = actorIds.Count == 0
            ? []
            : await db.Users.AsNoTracking()
                .Where(u => actorIds.Contains(u.Id))
                .Select(u => new { u.Id, u.Email, u.DisplayName })
                .ToDictionaryAsync(u => u.Id, cancellationToken);

        var items = page.Select(a =>
        {
            var person = a.ActorId is { } id && people.TryGetValue(id, out var p) ? p : null;
            return new AuditLogRow(a.Id, a.At, a.ActorId, person?.Email, person?.DisplayName, a.Action, a.TargetType, a.TargetId, a.Ip, a.DetailsJson);
        }).ToList();
        return new AuditLogPage(items, total);
    }

    // Escapes the LIKE wildcards (and the escape character itself) so the family code is matched literally.
    private static string EscapeLike(string value) =>
        value.Replace(LikeEscape, LikeEscape + LikeEscape, StringComparison.Ordinal)
            .Replace("%", LikeEscape + "%", StringComparison.Ordinal)
            .Replace("_", LikeEscape + "_", StringComparison.Ordinal)
            .Replace("[", LikeEscape + "[", StringComparison.Ordinal);
}

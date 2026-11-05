using FridgeFork.Application.Abstractions.Comments;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>Who may be e-mailed about a comment: one no-tracking projection of the Identity users.</summary>
public sealed class CommentRecipientsReader(FridgeForkDbContext db) : ICommentRecipientsReader
{
    public async Task<IReadOnlyList<CommentRecipient>> GetAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        if (userIds.Count == 0)
        {
            return [];
        }

        var ids = userIds.Distinct().ToList();
        var rows = await db.Users
            .AsNoTracking()
            .Where(u => ids.Contains(u.Id) && u.Email != null && u.Email != "")
            .Select(u => new { u.Id, u.Email, u.PreferredLanguage, u.CommentEmails })
            .ToListAsync(cancellationToken);

        return [.. rows.Select(u => new CommentRecipient(u.Id, u.Email!, u.PreferredLanguage, u.CommentEmails))];
    }
}

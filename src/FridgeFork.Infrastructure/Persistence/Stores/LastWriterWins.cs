using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

internal static class LastWriterWins
{
    private const int Attempts = 3;

    /// <summary>
    /// <c>SaveChanges</c> for labels without a RowVersion check: when the row changed since it was read, only its
    /// concurrency token is refreshed, so the columns set here still win and no other column is written.
    /// </summary>
    public static async Task SaveChangesLastWriterWinsAsync(this FridgeForkDbContext db, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateConcurrencyException ex) when (attempt < Attempts)
            {
                foreach (var entry in ex.Entries)
                {
                    if (await entry.GetDatabaseValuesAsync(cancellationToken) is not { } current)
                    {
                        throw;
                    }

                    foreach (var token in entry.Metadata.GetProperties().Where(p => p.IsConcurrencyToken))
                    {
                        entry.Property(token.Name).OriginalValue = current[token];
                    }
                }
            }
        }
    }
}

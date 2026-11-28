using System.Globalization;
using System.Text;
using Dapper;
using FridgeFork.Domain.Recipes;
using Microsoft.Data.SqlClient;

namespace FridgeFork.Importer.Seeding;

/// <summary>
/// Rewrites recipe slugs that hold characters outside [a-z0-9-] (e.g. 'manhattan-cepi:12509') to a slug-safe form,
/// keeping slugs unique (-2, -3, ... when taken). Idempotent: a second run finds nothing. Writes an old,new CSV to
/// .local/importer/slug-repair-&lt;timestamp&gt;.csv before changing anything.
/// </summary>
internal static class RepairSlugsCommand
{
    public static async Task<int> RunAsync(string target, bool dryRun, string csvDirectory, TextWriter log, CancellationToken ct)
    {
        await using var connection = new SqlConnection(target);
        await connection.OpenAsync(ct);

        var bad = (await connection.QueryAsync<(Guid Id, string Slug)>(new CommandDefinition(
            "SELECT Id, Slug FROM Recipes WHERE Slug COLLATE Latin1_General_BIN LIKE '%[^a-z0-9-]%' ORDER BY Slug", cancellationToken: ct))).ToList();
        await log.WriteLineAsync($"Recipes with unsafe slugs: {bad.Count}");
        if (bad.Count == 0)
        {
            return 0;
        }

        var taken = new HashSet<string>(
            await connection.QueryAsync<string>(new CommandDefinition("SELECT Slug FROM Recipes", cancellationToken: ct)),
            StringComparer.OrdinalIgnoreCase);

        var plan = new List<(Guid Id, string Old, string New)>();
        foreach (var (id, old) in bad)
        {
            var baseSlug = Slug.Normalize(old);
            if (baseSlug.Length == 0)
            {
                baseSlug = "recipe";
            }

            if (baseSlug.Length > Slug.MaxLength)
            {
                baseSlug = baseSlug[..Slug.MaxLength].TrimEnd('-');
            }

            var candidate = baseSlug;
            for (var n = 2; Slug.IsReserved(candidate) || taken.Contains(candidate); n++)
            {
                candidate = Slug.WithSuffix(baseSlug, n.ToString(CultureInfo.InvariantCulture));
            }

            taken.Add(candidate);
            plan.Add((id, old, candidate));
        }

        foreach (var row in plan.Take(8))
        {
            await log.WriteLineAsync($"  {row.Old} -> {row.New}");
        }

        if (dryRun)
        {
            await log.WriteLineAsync("Dry run: nothing written.");
            return 0;
        }

        Directory.CreateDirectory(csvDirectory);
        var csv = Path.Combine(csvDirectory, $"slug-repair-{DateTime.UtcNow:yyyyMMddHHmmss}.csv");
        var text = new StringBuilder("id,old,new\n");
        foreach (var row in plan)
        {
            text.Append(row.Id).Append(',').Append(row.Old).Append(',').Append(row.New).Append('\n');
        }

        await File.WriteAllTextAsync(csv, text.ToString(), new UTF8Encoding(false), ct);
        await log.WriteLineAsync($"Mapping saved: {csv}");

        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(ct);
        foreach (var row in plan)
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE Recipes SET Slug = @New WHERE Id = @Id AND Slug = @Old",
                new { row.New, row.Id, row.Old }, tx, cancellationToken: ct));
        }

        await tx.CommitAsync(ct);
        await log.WriteLineAsync($"Updated {plan.Count} recipe slugs.");
        return 0;
    }
}

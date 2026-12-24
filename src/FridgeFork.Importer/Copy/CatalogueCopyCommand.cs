using System.Data;
using System.Diagnostics;
using System.Globalization;
using Dapper;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Copy;

/// <summary>
/// <c>copy-catalogue</c>: copies the reviewed catalogue (<see cref="CatalogueCopyPlan"/>) into an empty, migrated database.
/// <para>
/// The source is only read. When it already allows snapshot isolation, one snapshot transaction is used; otherwise the
/// counts and content hashes are taken before and after and any change fails the run.
/// </para>
/// <para>
/// Each table is loaded in one target transaction, so it is either empty or complete, with constraints checked
/// (and therefore trusted). A database-level extended property marks the target as unfinished until the verification
/// passed; <c>--resume</c> keeps the tables that still match the source and loads the empty ones. The command never
/// deletes a row. One transaction over the whole copy was rejected: it can exceed the transaction log limit of a small
/// Azure SQL database, and a dropped connection would lose everything.
/// </para>
/// SQL text holds only identifiers and constants from the database catalogue and <see cref="CatalogueCopyPlan"/>;
/// values are parameters.
/// </summary>
internal sealed class CatalogueCopyCommand
{
    public const string TargetVariable = "FRIDGEFORK_CopyCatalogue__Target";

    private const string Marker = "FridgeFork_CopyCatalogue";
    private const string Complete = "complete";
    private const string InProgress = "in-progress";
    private const int Attempts = 6;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static readonly HashSet<int> TransientErrors =
    [
        -2, 20, 64, 121, 233, 1205, 1222, 4060, 4221, 10053, 10054, 10060, 10928, 10929, 11001, 40143, 40197, 40501,
        40540, 40549, 40613, 42108, 42109, 49918, 49919, 49920,
    ];

    private readonly TextWriter _out;
    private readonly TextWriter _error;
    private readonly string _source;
    private readonly string _target;

    private SqlConnection? _snapshotConnection;
    private SqlTransaction? _snapshot;
    private Dictionary<string, TableShape> _shapes = [];

    private CatalogueCopyCommand(string source, string target, TextWriter output, TextWriter error)
    {
        _source = source;
        _target = target;
        _out = output;
        _error = error;
    }

    /// <summary>Exit codes: 0 done (or a clean dry run), 1 verification failed, 2 refused before writing.</summary>
    public static async Task<int> RunAsync(
        string sourceConnectionString,
        string? targetConnectionString,
        bool dryRun,
        bool resume,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(targetConnectionString))
        {
            error.WriteLine($"Set the target connection string in the environment variable {TargetVariable}.");
            return 2;
        }

        // Parse errors can quote parts of the string (and so of a password): never print them.
        string source, target;
        try
        {
            source = Prepare(sourceConnectionString);
            target = Prepare(targetConnectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or KeyNotFoundException)
        {
            error.WriteLine("A connection string is not valid (the details are hidden so that no secret is printed).");
            return 2;
        }

        var command = new CatalogueCopyCommand(source, target, output, error);
        try
        {
            return await command.ExecuteAsync(dryRun, resume, cancellationToken);
        }
        catch (CopyRefusedException ex)
        {
            error.WriteLine($"Refused: {ex.Message}");
            return 2;
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException or IOException or TimeoutException)
        {
            // SQL Server messages never carry the connection string.
            error.WriteLine($"copy-catalogue failed: {ex.Message}");
            error.WriteLine("If the copy had started, the target is marked as unfinished: re-run with --resume, or drop, create and migrate it again.");
            return 1;
        }
        finally
        {
            if (command._snapshot is not null)
            {
                await command._snapshot.DisposeAsync();
            }

            if (command._snapshotConnection is not null)
            {
                await command._snapshotConnection.DisposeAsync();
            }
        }
    }

    private static string Prepare(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(builder.InitialCatalog) || string.IsNullOrWhiteSpace(builder.DataSource))
        {
            throw new ArgumentException("Server and database are required.");
        }

        // A serverless or freshly scaled Azure SQL database can take a while to answer.
        builder.ConnectTimeout = Math.Max(builder.ConnectTimeout, 60);
        builder.ConnectRetryCount = Math.Max(builder.ConnectRetryCount, 3);
        builder.MultipleActiveResultSets = false;
        return builder.ConnectionString;
    }

    private async Task<int> ExecuteAsync(bool dryRun, bool resume, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var source = await IdentifyAsync(_source, ct);
        var target = await IdentifyAsync(_target, ct);
        _out.WriteLine($"SOURCE (read only): server '{source.Server}', database '{source.Database}'");
        _out.WriteLine($"TARGET (written):   server '{target.Server}', database '{target.Database}'{(dryRun ? "   -- dry run, nothing is written" : "")}");
        if (string.Equals(source.Server, target.Server, StringComparison.OrdinalIgnoreCase)
            && string.Equals(source.Database, target.Database, StringComparison.OrdinalIgnoreCase))
        {
            throw new CopyRefusedException("source and target are the same database.");
        }

        await CheckSchemaAsync(ct);
        var marker = await CheckTargetStateAsync(resume, ct);

        if (source.AllowsSnapshot)
        {
            _snapshotConnection = await OpenAsync(_source, ct);
            _snapshot = (SqlTransaction)await _snapshotConnection.BeginTransactionAsync(IsolationLevel.Snapshot, ct);
            _out.WriteLine("Source view: one snapshot transaction.");
        }
        else
        {
            _out.WriteLine("Source view: snapshot isolation is off (and is not changed); counts and content are compared before and after.");
        }

        var totals = await SourceRowsAsync("SELECT COUNT_BIG(*) FROM [dbo].[{0}] AS t", filtered: false, ct);
        var expected = await SourceRowsAsync("SELECT COUNT_BIG(*) FROM [dbo].[{0}] AS t", filtered: true, ct);
        await PrintRecipeFilterAsync(totals["Recipes"], expected["Recipes"], ct);
        await PrintStaffTextAsync(ct);
        var statuses = await StatusTotalsAsync(fromSource: true, ct);
        var imageKeys = await SourceScalarAsync<long>(
            $"SELECT COUNT_BIG(DISTINCT t.[ImageKey]) FROM [dbo].[Recipes] AS t WHERE {Filter("Recipes")}", ct);

        if (dryRun)
        {
            var current = await TargetCountsAsync(ct);
            PrintCounts(totals, expected, current);
            PrintStatuses(statuses, null);
            PrintPhotoReminder(imageKeys);
            _out.WriteLine(string.Create(Inv, $"Dry run passed in {watch.Elapsed.TotalSeconds:0} s. Nothing was written."));
            return 0;
        }

        _out.WriteLine("Fingerprinting the source ...");
        var before = await SourceFingerprintsAsync(ct);

        await SetMarkerAsync(marker, $"{InProgress} {DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}", ct);
        foreach (var table in CatalogueCopyPlan.Copied)
        {
            if (!await CopyTableAsync(table, before[table.Name], ct))
            {
                _error.WriteLine($"{table.Name} already holds rows that differ from the source (the source changed, or someone wrote to the target). "
                    + "This command never deletes: drop the target database, create and migrate it again, and re-run.");
                return 1;
            }
        }

        return await VerifyAsync(totals, expected, before, imageKeys, watch, ct);
    }

    // ------------------------------------------------------------------ pre-checks

    private async Task<DatabaseIdentity> IdentifyAsync(string connectionString, CancellationToken ct) =>
        await RetryAsync("connect", async () =>
        {
            await using var connection = await OpenAsync(connectionString, ct);
            return await connection.QuerySingleAsync<DatabaseIdentity>(new CommandDefinition(
                """
                SELECT CAST(SERVERPROPERTY('ServerName') AS nvarchar(256)) AS Server, d.name AS [Database],
                       CAST(CASE WHEN d.snapshot_isolation_state = 1 THEN 1 ELSE 0 END AS bit) AS AllowsSnapshot
                FROM sys.databases AS d WHERE d.database_id = DB_ID()
                """,
                cancellationToken: ct));
        }, ct);

    private async Task CheckSchemaAsync(CancellationToken ct)
    {
        var options = new DbContextOptionsBuilder<FridgeForkDbContext>();
        options.UseFridgeForkSqlServer(_source, enableRetryOnFailure: false);
        await using var db = new FridgeForkDbContext(options.Options);

        var modelTables = db.Model.GetEntityTypes().Select(t => t.GetTableName()).OfType<string>().Distinct().ToList();
        var codeMigrations = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);

        var source = await ReadSchemaAsync(_source, ct);
        var target = await ReadSchemaAsync(_target, ct);

        var unclassified = CatalogueCopyPlan.Unclassified(modelTables.Concat(source.Tables).Concat(target.Tables).Append("__EFMigrationsHistory"));
        if (unclassified.Count > 0)
        {
            throw new CopyRefusedException(
                $"unclassified table(s): {string.Join(", ", unclassified)}. Put each on the copied or the never-copied list in CatalogueCopyPlan (the user approves the lists).");
        }

        CheckMigrations("source", source.Migrations, codeMigrations);
        CheckMigrations("target", target.Migrations, codeMigrations);

        foreach (var (side, schema) in new[] { ("source", source), ("target", target) })
        {
            var missing = modelTables.Except(schema.Tables, StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
            if (missing.Count > 0)
            {
                throw new CopyRefusedException($"the {side} is missing table(s): {string.Join(", ", missing)}.");
            }
        }

        var leaks = CatalogueCopyPlan.Leaks(source.Columns);
        if (leaks.Count > 0)
        {
            throw new CopyRefusedException(
                $"column(s) that may refer to a user or approval batch are not on the emptied list: {string.Join("; ", leaks)}.");
        }

        foreach (var (table, column) in CatalogueCopyPlan.Emptied)
        {
            var shape = source.Columns.FirstOrDefault(c => c.Table == table && c.Name == column);
            if (shape is not { IsNullable: true })
            {
                throw new CopyRefusedException($"the emptied column {table}.{column} does not exist or does not allow NULL.");
            }
        }

        foreach (var table in CatalogueCopyPlan.Copied)
        {
            var columns = source.Columns.Where(c => c.Table == table.Name && !c.IsDatabaseGenerated).ToList();
            var targetColumns = target.Columns.Where(c => c.Table == table.Name && !c.IsDatabaseGenerated).Select(c => c.Name).ToList();
            if (!columns.Select(c => c.Name).Order(StringComparer.Ordinal).SequenceEqual(targetColumns.Order(StringComparer.Ordinal)))
            {
                throw new CopyRefusedException($"the columns of {table.Name} differ between source and target.");
            }

            if (!source.ClusteredKeys.TryGetValue(table.Name, out var key))
            {
                key = [];
            }

            _shapes[table.Name] = new TableShape(columns.Select(c => c.Name).ToList(), key);
        }
    }

    private static void CheckMigrations(string side, IReadOnlyCollection<string> applied, HashSet<string> code)
    {
        var pending = code.Except(applied).Order(StringComparer.Ordinal).ToList();
        var unknown = applied.Except(code).Order(StringComparer.Ordinal).ToList();
        if (pending.Count > 0)
        {
            throw new CopyRefusedException($"the {side} has pending migrations: {string.Join(", ", pending)}. Migrate it first.");
        }

        if (unknown.Count > 0)
        {
            throw new CopyRefusedException($"the {side} has migrations this build does not know: {string.Join(", ", unknown)}. Build from the matching commit.");
        }
    }

    private async Task<Schema> ReadSchemaAsync(string connectionString, CancellationToken ct) =>
        await RetryAsync("read the schema", async () =>
        {
            await using var connection = await OpenAsync(connectionString, ct);
            var tables = (await connection.QueryAsync<string>(new CommandDefinition(
                "SELECT t.name FROM sys.tables AS t WHERE t.is_ms_shipped = 0", cancellationToken: ct))).ToList();

            var migrations = tables.Contains("__EFMigrationsHistory")
                ? (await connection.QueryAsync<string>(new CommandDefinition(
                    "SELECT [MigrationId] FROM [dbo].[__EFMigrationsHistory]", cancellationToken: ct))).ToList()
                : [];

            var keys = (await connection.QueryAsync<(string Table, string Column)>(new CommandDefinition(
                """
                SELECT t.name, c.name
                FROM sys.tables AS t
                INNER JOIN sys.indexes AS i ON i.object_id = t.object_id AND i.index_id = 1
                INNER JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.key_ordinal > 0
                INNER JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                ORDER BY t.name, ic.key_ordinal
                """,
                cancellationToken: ct))).ToList();

            var references = (await connection.QueryAsync<(string Table, string Column, string Referenced)>(new CommandDefinition(
                """
                SELECT OBJECT_NAME(k.parent_object_id), c.name, OBJECT_NAME(k.referenced_object_id)
                FROM sys.foreign_key_columns AS k
                INNER JOIN sys.columns AS c ON c.object_id = k.parent_object_id AND c.column_id = k.parent_column_id
                """,
                cancellationToken: ct)))
                .ToLookup(r => (r.Table, r.Column), r => r.Referenced);

            var columns = (await connection.QueryAsync<(string Table, string Name, string Type, bool IsNullable, bool IsComputed, bool IsPrimaryKey)>(new CommandDefinition(
                """
                SELECT t.name, c.name, ty.name, c.is_nullable, c.is_computed,
                       CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.indexes AS i
                            INNER JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                            WHERE i.object_id = c.object_id AND i.is_primary_key = 1 AND ic.column_id = c.column_id) THEN 1 ELSE 0 END AS bit)
                FROM sys.tables AS t
                INNER JOIN sys.columns AS c ON c.object_id = t.object_id
                INNER JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
                ORDER BY t.name, c.column_id
                """,
                cancellationToken: ct)))
                .Select(c => new ColumnShape(c.Table, c.Name, c.Type, c.IsNullable, c.IsComputed, c.IsPrimaryKey, references[(c.Table, c.Name)].ToList()))
                .ToList();

            return new Schema(
                tables,
                migrations,
                columns,
                keys.GroupBy(k => k.Table).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(k => k.Column).ToList()));
        }, ct);

    /// <summary>Refuses a used target. Returns the marker the target already carries.</summary>
    private async Task<string?> CheckTargetStateAsync(bool resume, CancellationToken ct)
    {
        var marker = await RetryAsync("read the target marker", async () =>
        {
            await using var connection = await OpenAsync(_target, ct);
            return await connection.QuerySingleOrDefaultAsync<string?>(new CommandDefinition(
                "SELECT CAST(value AS nvarchar(200)) FROM sys.extended_properties WHERE class = 0 AND name = @Marker",
                new { Marker },
                cancellationToken: ct));
        }, ct);

        if (marker?.StartsWith(Complete, StringComparison.Ordinal) == true)
        {
            throw new CopyRefusedException($"the target was already filled by this command ({marker}).");
        }

        var filled = (await TargetCountsAsync(ct)).Where(c => c.Value > 0).Select(c => c.Key).ToList();
        var unfinished = marker?.StartsWith(InProgress, StringComparison.Ordinal) == true;
        if (unfinished && !resume)
        {
            throw new CopyRefusedException(
                $"the target holds an unfinished copy ({marker}). Re-run with --resume, or drop, create and migrate the database again.");
        }

        if (!unfinished && filled.Count > 0)
        {
            throw new CopyRefusedException($"the target is not empty (rows in {string.Join(", ", filled)}). Only an empty, migrated database is filled.");
        }

        if (unfinished)
        {
            _out.WriteLine($"Resuming the unfinished copy ({marker}).");
        }

        return marker;
    }

    private async Task SetMarkerAsync(string? existing, string value, CancellationToken ct) =>
        await RetryAsync("write the target marker", async () =>
        {
            await using var connection = await OpenAsync(_target, ct);
            var exists = existing is not null || await connection.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT COUNT(*) FROM sys.extended_properties WHERE class = 0 AND name = @Marker",
                new { Marker },
                cancellationToken: ct)) > 0;
            await connection.ExecuteAsync(new CommandDefinition(
                exists
                    ? "EXEC sys.sp_updateextendedproperty @name = @Marker, @value = @Value"
                    : "EXEC sys.sp_addextendedproperty @name = @Marker, @value = @Value",
                new { Marker, Value = value },
                cancellationToken: ct));
            return true;
        }, ct);

    // ------------------------------------------------------------------ copy

    /// <summary>Loads one table in one transaction. False when the target table already holds different rows.</summary>
    private async Task<bool> CopyTableAsync(CopiedTable table, Fingerprint expected, CancellationToken ct) =>
        await RetryAsync($"copy {table.Name}", async () =>
        {
            var watch = Stopwatch.StartNew();
            var existing = await TargetFingerprintAsync(table.Name, ct);
            if (existing.Rows > 0)
            {
                // Loaded by an earlier run (or by an attempt whose commit answer was lost).
                if (existing != expected)
                {
                    return false;
                }

                _out.WriteLine(string.Create(Inv, $"  {table.Name,-30} {existing.Rows,9:N0} rows already there and equal"));
                return true;
            }

            var shape = _shapes[table.Name];
            // Emptied columns are neither read nor mapped, so they stay NULL in the target.
            var loaded = shape.Columns.Where(c => !CatalogueCopyPlan.IsEmptied(table.Name, c)).ToList();
            var select = string.Join(", ", loaded.Select(c => $"t.{Quote(c)}"));
            var order = shape.ClusteredKey.Count > 0 ? " ORDER BY " + string.Join(", ", shape.ClusteredKey.Select(c => $"t.{Quote(c)}")) : "";

            var ownSource = _snapshotConnection is null ? await OpenAsync(_source, ct) : null;
            try
            {
                await using var read = (ownSource ?? _snapshotConnection!).CreateCommand();
                read.Transaction = _snapshot;
                read.CommandText = $"SELECT {select} FROM [dbo].{Quote(table.Name)} AS t{Where(table)}{order}";
                read.CommandTimeout = 0;
                await using var reader = await read.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct);

                await using var connection = await OpenAsync(_target, ct);
                await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(ct);
                using var bulk = new SqlBulkCopy(
                    connection,
                    SqlBulkCopyOptions.CheckConstraints | SqlBulkCopyOptions.KeepIdentity | SqlBulkCopyOptions.KeepNulls | SqlBulkCopyOptions.TableLock,
                    transaction)
                {
                    DestinationTableName = $"[dbo].{Quote(table.Name)}",
                    BatchSize = 5000,
                    BulkCopyTimeout = 0,
                    EnableStreaming = true,
                    NotifyAfter = 50_000,
                };
                bulk.SqlRowsCopied += (_, e) => _out.WriteLine(string.Create(Inv, $"    {table.Name}: {e.RowsCopied:N0} rows ..."));
                foreach (var column in loaded)
                {
                    bulk.ColumnMappings.Add(column, column);
                }

                foreach (var column in shape.ClusteredKey)
                {
                    bulk.ColumnOrderHints.Add(column, SortOrder.Ascending);
                }

                await bulk.WriteToServerAsync(reader, ct);
                await transaction.CommitAsync(ct);
                _out.WriteLine(string.Create(Inv, $"  {table.Name,-30} {bulk.RowsCopied64,9:N0} rows in {watch.Elapsed.TotalSeconds:0.0} s"));
                return true;
            }
            finally
            {
                if (ownSource is not null)
                {
                    await ownSource.DisposeAsync();
                }
            }
        }, ct);

    // ------------------------------------------------------------------ verification

    private async Task<int> VerifyAsync(
        IReadOnlyDictionary<string, long> totals,
        IReadOnlyDictionary<string, long> expected,
        IReadOnlyDictionary<string, Fingerprint> before,
        long imageKeys,
        Stopwatch watch,
        CancellationToken ct)
    {
        _out.WriteLine("Verifying ...");
        var failures = new List<string>();
        var after = _snapshot is null ? await SourceFingerprintsAsync(ct) : before;
        var copied = new Dictionary<string, Fingerprint>();
        foreach (var table in CatalogueCopyPlan.Copied)
        {
            copied[table.Name] = await RetryAsync($"verify {table.Name}", () => TargetFingerprintAsync(table.Name, ct), ct);
            if (before[table.Name] != after[table.Name])
            {
                failures.Add($"{table.Name}: the source changed during the copy");
            }

            if (copied[table.Name].Rows != after[table.Name].Rows)
            {
                failures.Add($"{table.Name}: row count differs");
            }
            else if (copied[table.Name] != after[table.Name])
            {
                failures.Add($"{table.Name}: content differs");
            }
        }

        foreach (var (table, column) in CatalogueCopyPlan.Emptied)
        {
            var left = await TargetScalarAsync<long>($"SELECT COUNT_BIG(*) FROM [dbo].{Quote(table)} WHERE {Quote(column)} IS NOT NULL", ct);
            if (left > 0)
            {
                failures.Add($"{table}.{column}: {left} values were not emptied");
            }
        }

        var untrusted = await TargetScalarAsync<int>(
            "SELECT (SELECT COUNT(*) FROM sys.foreign_keys WHERE is_not_trusted = 1 OR is_disabled = 1) + (SELECT COUNT(*) FROM sys.check_constraints WHERE is_not_trusted = 1 OR is_disabled = 1)", ct);
        if (untrusted > 0)
        {
            failures.Add($"{untrusted} constraint(s) are disabled or not trusted");
        }

        var sourceStatuses = await StatusTotalsAsync(fromSource: true, ct);
        var targetStatuses = await StatusTotalsAsync(fromSource: false, ct);
        if (!sourceStatuses.SequenceEqual(targetStatuses))
        {
            failures.Add("translation status totals differ");
        }

        PrintCounts(totals, expected, copied.ToDictionary(c => c.Key, c => c.Value.Rows));
        PrintStatuses(sourceStatuses, targetStatuses);
        var size = await TargetScalarAsync<long>(
            "SELECT ISNULL(SUM(CAST(FILEPROPERTY(name, 'SpaceUsed') AS bigint)), 0) * 8 / 1024 FROM sys.database_files WHERE type = 0", ct);
        _out.WriteLine(string.Create(Inv, $"Target data size: {size:N0} MB used."));

        if (failures.Count > 0)
        {
            foreach (var failure in failures)
            {
                _error.WriteLine($"MISMATCH {failure}");
            }

            _error.WriteLine("The target stays marked as unfinished. Do not use it: drop, create and migrate the database again, then re-run.");
            return 1;
        }

        await SetMarkerAsync(InProgress, $"{Complete} {DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}", ct);
        _out.WriteLine(string.Create(Inv, $"Copy verified: counts and content of all {CatalogueCopyPlan.Copied.Count} tables are equal. Took {watch.Elapsed.TotalSeconds:0} s."));
        PrintPhotoReminder(imageKeys);
        return 0;
    }

    private async Task<Dictionary<string, Fingerprint>> SourceFingerprintsAsync(CancellationToken ct)
    {
        var result = new Dictionary<string, Fingerprint>();
        foreach (var table in CatalogueCopyPlan.Copied)
        {
            result[table.Name] = await SourceQueryAsync(
                (connection, transaction) => connection.QuerySingleAsync<Fingerprint>(new CommandDefinition(
                    FingerprintSql(table.Name, Where(table)), transaction: transaction, commandTimeout: 0, cancellationToken: ct)),
                ct);
        }

        return result;
    }

    private async Task<Fingerprint> TargetFingerprintAsync(string table, CancellationToken ct)
    {
        await using var connection = await OpenAsync(_target, ct);
        return await connection.QuerySingleAsync<Fingerprint>(new CommandDefinition(
            FingerprintSql(table, ""), commandTimeout: 0, cancellationToken: ct));
    }

    /// <summary>Row count plus the sum of a SHA-256 of every row over the copied columns (emptied and generated ones left out).</summary>
    private string FingerprintSql(string table, string where)
    {
        var columns = string.Join(", ", _shapes[table].Columns
            .Where(c => !CatalogueCopyPlan.IsEmptied(table, c))
            .Select(c => $"t.{Quote(c)}"));
        const string Part = "ISNULL(SUM(CAST(CAST(SUBSTRING(h.[Hash], {0}, 4) AS int) AS bigint)), 0) AS [H{1}]";
        var parts = string.Join(", ", Enumerable.Range(0, 4).Select(i => string.Format(Inv, Part, 1 + (i * 4), i + 1)));
        return $"SELECT COUNT_BIG(*) AS [Rows], {parts} FROM [dbo].{Quote(table)} AS t "
            + $"CROSS APPLY (SELECT HASHBYTES('SHA2_256', (SELECT {columns} FOR JSON PATH, INCLUDE_NULL_VALUES, WITHOUT_ARRAY_WRAPPER)) AS [Hash]) AS h{where}";
    }

    // ------------------------------------------------------------------ report

    private async Task PrintRecipeFilterAsync(long all, long copied, CancellationToken ct)
    {
        var authored = await SourceScalarAsync<long>("SELECT COUNT_BIG(*) FROM [dbo].[Recipes] AS t WHERE t.[AuthorId] IS NOT NULL", ct);
        var anonymised = await SourceScalarAsync<long>("SELECT COUNT_BIG(*) FROM [dbo].[Recipes] AS t WHERE t.[AuthorId] IS NULL AND t.[Origin] <> 'Catalogue'", ct);
        _out.WriteLine(string.Create(Inv,
            $"Recipes: {copied:N0} of {all:N0} are copied (Origin = Catalogue, no author, no submission). Left out: {authored:N0} with an author, {anonymised:N0} user-written without an author, {all - copied - authored - anonymised:N0} with a submission."));
    }

    private async Task PrintStaffTextAsync(CancellationToken ct)
    {
        foreach (var (table, column) in CatalogueCopyPlan.EmptiedStaffText)
        {
            var values = await SourceScalarAsync<long>(
                $"SELECT COUNT_BIG(t.{Quote(column)}) FROM [dbo].{Quote(table)} AS t{Where(CatalogueCopyPlan.Copied.First(c => c.Name == table))}", ct);
            _out.WriteLine(string.Create(Inv, $"Left empty: {table}.{column} ({values:N0} values in the copied rows)."));
        }
    }

    private void PrintCounts(IReadOnlyDictionary<string, long> totals, IReadOnlyDictionary<string, long> expected, IReadOnlyDictionary<string, long> target)
    {
        _out.WriteLine();
        _out.WriteLine($"{"Table",-30}{"Source",12}{"Expected",12}{"Target",12}");
        foreach (var table in CatalogueCopyPlan.Copied)
        {
            _out.WriteLine(string.Create(Inv, $"{table.Name,-30}{totals[table.Name],12:N0}{expected[table.Name],12:N0}{target[table.Name],12:N0}"));
        }
    }

    private void PrintStatuses(IReadOnlyList<StatusTotal> source, IReadOnlyList<StatusTotal>? target)
    {
        _out.WriteLine();
        _out.WriteLine($"{"EN / FI review status",-38}{"Source",12}{(target is null ? "" : "      Target")}");
        foreach (var row in source)
        {
            var other = target is null
                ? ""
                : (target.FirstOrDefault(t => t.Table == row.Table && t.Lang == row.Lang && t.Status == row.Status)?.Count ?? 0).ToString("N0", Inv).PadLeft(12);
            _out.WriteLine(string.Create(Inv, $"{$"{row.Table} {row.Lang} {row.Status}",-38}{row.Count,12:N0}{other}"));
        }
    }

    private void PrintPhotoReminder(long imageKeys) =>
        _out.WriteLine(string.Create(Inv,
            $"Photos are NOT copied by this command: copy the image store separately ({imageKeys:N0} image keys in the copied recipes)."));

    private async Task<IReadOnlyList<StatusTotal>> StatusTotalsAsync(bool fromSource, CancellationToken ct)
    {
        const string Sql = """
            SELECT 'Recipes' AS [Table], t.[Lang], t.[Status], COUNT_BIG(*) AS [Count]
            FROM [dbo].[RecipeTranslations] AS t WHERE t.[Lang] IN ('En', 'Fi'){0} GROUP BY t.[Lang], t.[Status]
            UNION ALL
            SELECT 'Products', t.[Lang], t.[Status], COUNT_BIG(*)
            FROM [dbo].[ProductTranslations] AS t WHERE t.[Lang] IN ('En', 'Fi') GROUP BY t.[Lang], t.[Status]
            ORDER BY 1, 2, 3
            """;
        var sql = string.Format(Inv, Sql, fromSource ? $" AND {Filter("RecipeTranslations")}" : "");
        if (fromSource)
        {
            return await SourceQueryAsync(
                async (connection, transaction) => (await connection.QueryAsync<StatusTotal>(new CommandDefinition(
                    sql, transaction: transaction, commandTimeout: 0, cancellationToken: ct))).ToList(),
                ct);
        }

        return await RetryAsync("read the target statuses", async () =>
        {
            await using var connection = await OpenAsync(_target, ct);
            return (await connection.QueryAsync<StatusTotal>(new CommandDefinition(sql, commandTimeout: 0, cancellationToken: ct))).ToList();
        }, ct);
    }

    // ------------------------------------------------------------------ plumbing

    private static string Filter(string table) => CatalogueCopyPlan.Copied.First(c => c.Name == table).SourceFilter ?? "1 = 1";

    private static string Where(CopiedTable table) => table.SourceFilter is null ? "" : $" WHERE {table.SourceFilter}";

    private static string Quote(string identifier) => $"[{identifier.Replace("]", "]]", StringComparison.Ordinal)}]";

    private async Task<Dictionary<string, long>> SourceRowsAsync(string format, bool filtered, CancellationToken ct)
    {
        var result = new Dictionary<string, long>();
        foreach (var table in CatalogueCopyPlan.Copied)
        {
            result[table.Name] = await SourceScalarAsync<long>(
                string.Format(Inv, format, table.Name) + (filtered ? Where(table) : ""), ct);
        }

        return result;
    }

    private async Task<Dictionary<string, long>> TargetCountsAsync(CancellationToken ct)
    {
        var result = new Dictionary<string, long>();
        foreach (var table in CatalogueCopyPlan.Copied)
        {
            result[table.Name] = await TargetScalarAsync<long>($"SELECT COUNT_BIG(*) FROM [dbo].{Quote(table.Name)}", ct);
        }

        return result;
    }

    private Task<T> SourceScalarAsync<T>(string sql, CancellationToken ct) =>
        SourceQueryAsync(
            (connection, transaction) => connection.QuerySingleAsync<T>(new CommandDefinition(
                sql, transaction: transaction, commandTimeout: 0, cancellationToken: ct)),
            ct);

    /// <summary>A read on the source: inside the snapshot when there is one (no retry there), else on a fresh connection.</summary>
    private async Task<T> SourceQueryAsync<T>(Func<SqlConnection, SqlTransaction?, Task<T>> query, CancellationToken ct)
    {
        if (_snapshotConnection is not null)
        {
            return await query(_snapshotConnection, _snapshot);
        }

        return await RetryAsync("read the source", async () =>
        {
            await using var connection = await OpenAsync(_source, ct);
            return await query(connection, null);
        }, ct);
    }

    private Task<T> TargetScalarAsync<T>(string sql, CancellationToken ct) =>
        RetryAsync("read the target", async () =>
        {
            await using var connection = await OpenAsync(_target, ct);
            return await connection.QuerySingleAsync<T>(new CommandDefinition(sql, commandTimeout: 0, cancellationToken: ct));
        }, ct);

    private static async Task<SqlConnection> OpenAsync(string connectionString, CancellationToken ct)
    {
        var connection = new SqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private async Task<T> RetryAsync<T>(string what, Func<Task<T>> action, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await action();
            }
            catch (SqlException ex) when (attempt < Attempts && TransientErrors.Contains(ex.Number))
            {
                var delay = TimeSpan.FromSeconds(Math.Min(60, 5 * Math.Pow(2, attempt - 1)));
                _error.WriteLine(string.Create(Inv,
                    $"Transient SQL error {ex.Number} ({what}); attempt {attempt + 1} of {Attempts} in {delay.TotalSeconds:0} s."));
                await Task.Delay(delay, ct);
            }
        }
    }

    private sealed class CopyRefusedException(string message) : Exception(message);

    private sealed record DatabaseIdentity(string Server, string Database, bool AllowsSnapshot);

    private sealed record Schema(
        IReadOnlyList<string> Tables,
        IReadOnlyList<string> Migrations,
        IReadOnlyList<ColumnShape> Columns,
        IReadOnlyDictionary<string, IReadOnlyList<string>> ClusteredKeys);

    private sealed record TableShape(IReadOnlyList<string> Columns, IReadOnlyList<string> ClusteredKey);

    private sealed record Fingerprint(long Rows, long H1, long H2, long H3, long H4);

    private sealed record StatusTotal(string Table, string Lang, string Status, long Count);
}

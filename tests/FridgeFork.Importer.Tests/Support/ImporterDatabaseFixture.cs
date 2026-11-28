using FridgeFork.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Respawn;
using Testcontainers.MsSql;

namespace FridgeFork.Importer.Tests.Support;

[CollectionDefinition(Name)]
public sealed class ImporterDatabaseCollection : ICollectionFixture<ImporterDatabaseFixture>
{
    public const string Name = "Importer database";
}

/// <summary>
/// One SQL Server 2025 container for the loader tests (Docker Desktop must be running). The schema comes from the
/// real EF migrations; <see cref="ResetAsync"/> empties every table between tests.
/// </summary>
public sealed class ImporterDatabaseFixture : IAsyncLifetime
{
    public const string Image = "mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04";
    public const string DatabaseName = "FridgeFork_ImporterTests";
    public const string Collation = "Latin1_General_100_CI_AI";

    /// <summary>
    /// Optional escape hatch for machines without Docker: a connection string (to master) of a SQL Server 2022+
    /// instance. A throwaway database is created on it and dropped afterwards. CI uses the container.
    /// </summary>
    public const string ServerOverrideVariable = "FRIDGEFORK_TESTS_SQLSERVER";

    private static readonly string? ServerOverride = Environment.GetEnvironmentVariable(ServerOverrideVariable);

    private readonly MsSqlContainer? _container = ServerOverride is null ? new MsSqlBuilder(Image).Build() : null;
    private readonly string _databaseName = ServerOverride is null ? DatabaseName : DatabaseName + "_" + Guid.NewGuid().ToString("N")[..8];
    private Respawner? _respawner;

    public string ConnectionString { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        string masterConnectionString;
        if (_container is not null)
        {
            await _container.StartAsync(TestContext.Current.CancellationToken);
            masterConnectionString = _container.GetConnectionString();
        }
        else
        {
            masterConnectionString = ServerOverride!;
        }

        await using (var master = new SqlConnection(masterConnectionString))
        {
            await master.OpenAsync(TestContext.Current.CancellationToken);
            await using var create = master.CreateCommand();
            create.CommandText = $"CREATE DATABASE [{_databaseName}] COLLATE {Collation};"; // constants and a GUID only
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        ConnectionString = new SqlConnectionStringBuilder(masterConnectionString)
        {
            InitialCatalog = _databaseName,
            TrustServerCertificate = true,
        }.ConnectionString;

        await using var db = CreateDbContext();
        await db.Database.MigrateAsync(TestContext.Current.CancellationToken);
    }

    public FridgeForkDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<FridgeForkDbContext>();
        options.UseFridgeForkSqlServer(ConnectionString, enableRetryOnFailure: false);
        return new FridgeForkDbContext(options.Options);
    }

    public async Task ResetAsync()
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        _respawner ??= await Respawner.CreateAsync(connection, new RespawnerOptions
        {
            DbAdapter = DbAdapter.SqlServer,
            TablesToIgnore = ["__EFMigrationsHistory"],
        });
        await _respawner.ResetAsync(connection);
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
            return;
        }

        if (ConnectionString.Length == 0)
        {
            return;
        }

        SqlConnection.ClearAllPools();
        await using var master = new SqlConnection(ServerOverride!);
        await master.OpenAsync();
        await using var drop = master.CreateCommand();
        drop.CommandText = $"ALTER DATABASE [{_databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_databaseName}];";
        await drop.ExecuteNonQueryAsync();
    }
}

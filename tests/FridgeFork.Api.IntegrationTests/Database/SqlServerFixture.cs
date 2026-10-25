using Microsoft.Data.SqlClient;
using Respawn;
using Testcontainers.MsSql;

namespace FridgeFork.Api.IntegrationTests.Database;

/// <summary>
/// One throwaway SQL Server 2025 container shared by every test class in <see cref="DatabaseCollection"/>.
/// xUnit creates a collection fixture only when a test in that collection runs, so test classes outside the
/// collection (and filtered runs without it) never start Docker.
/// </summary>
/// <remarks>
/// Phase 2: once domain-data's AddPersistence() and InitialSchema migration exist, InitializeAsync applies the
/// migrations (as sa), creates a DML-only login for the API, and a database-backed ApiFactory takes
/// <see cref="ApiConnectionString"/>. Tests call <see cref="ResetAsync"/> to start from clean data.
/// </remarks>
public sealed class SqlServerFixture : IAsyncLifetime
{
    public const string Image = "mcr.microsoft.com/mssql/server:2025-latest";
    public const string DatabaseName = "FridgeFork_Tests";

    // Same collation as the real FridgeFork databases (accent-insensitive admin search).
    public const string Collation = "Latin1_General_100_CI_AI";

    private readonly MsSqlContainer _container = new MsSqlBuilder(Image).Build();
    private readonly SemaphoreSlim _respawnLock = new(1, 1);
    private Respawner? _respawner;

    /// <summary>Connection string to <see cref="DatabaseName"/> as sa (schema changes, seeding).</summary>
    public string ConnectionString { get; private set; } = string.Empty;

    /// <summary>Connection string the API under test will use. Today the same as <see cref="ConnectionString"/>.</summary>
    public string ApiConnectionString => ConnectionString;

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync(TestContext.Current.CancellationToken);

        await using (var master = new SqlConnection(_container.GetConnectionString()))
        {
            await master.OpenAsync(TestContext.Current.CancellationToken);
            await using var create = master.CreateCommand();
            // Identifiers are constants above; no user input reaches this statement.
            create.CommandText = $"CREATE DATABASE [{DatabaseName}] COLLATE {Collation};";
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        ConnectionString = new SqlConnectionStringBuilder(_container.GetConnectionString())
        {
            InitialCatalog = DatabaseName,
            TrustServerCertificate = true,
        }.ConnectionString;
    }

    /// <summary>
    /// Deletes all rows from every user table (keeping the schema and the EF migrations history).
    /// The table graph is read on the first call, so call it only after the schema exists.
    /// </summary>
    public async Task ResetAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);

        await _respawnLock.WaitAsync(cancellationToken);
        try
        {
            _respawner ??= await Respawner.CreateAsync(connection, new RespawnerOptions
            {
                DbAdapter = DbAdapter.SqlServer,
                TablesToIgnore = ["__EFMigrationsHistory"],
            });

            if (!string.IsNullOrWhiteSpace(_respawner.DeleteSql))
            {
                await _respawner.ResetAsync(connection);
            }
        }
        finally
        {
            _respawnLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _respawnLock.Dispose();
        await _container.DisposeAsync();
    }
}

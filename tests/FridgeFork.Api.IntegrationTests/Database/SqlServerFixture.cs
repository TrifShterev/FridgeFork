using FridgeFork.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Respawn;
using Testcontainers.MsSql;

namespace FridgeFork.Api.IntegrationTests.Database;

/// <summary>
/// One throwaway SQL Server 2025 database shared by every test class in <see cref="DatabaseCollection"/>.
/// xUnit creates a collection fixture only when a test in that collection runs, so test classes outside the
/// collection (and filtered runs without it) never start Docker.
/// </summary>
/// <remarks>
/// <para>
/// Default: a <c>mcr.microsoft.com/mssql/server:2025-latest</c> container (Docker Desktop must be running). The
/// schema comes from the real EF migrations, applied as <c>sa</c>. The API under test then connects as the runtime
/// login <see cref="RuntimeUser"/>, which holds <c>db_datareader</c> + <c>db_datawriter</c> only, exactly like the
/// production runtime user, so every integration test also proves the API needs no DDL rights.
/// </para>
/// <para>
/// Escape hatch for machines without Docker: set <c>FRIDGEFORK_TESTS_SQLSERVER</c> to a connection string (to master) of
/// a SQL Server 2022+ instance, e.g. <c>Server=.;Integrated Security=true;TrustServerCertificate=true</c>. A throwaway
/// database is created on it and dropped at the end. A Windows-authentication-only instance cannot host a SQL login, so
/// there <see cref="RuntimeUser"/> is a user without login and the API uses the admin connection
/// (<see cref="ApiRunsAsRuntimeUser"/> is false); <see cref="RuntimeConnectionAsync"/> still lets a test prove the
/// runtime user cannot run DDL.
/// </para>
/// </remarks>
public sealed class SqlServerFixture : IAsyncLifetime
{
    public const string Image = "mcr.microsoft.com/mssql/server:2025-latest";
    public const string DatabaseNamePrefix = "FridgeFork_Tests";

    /// <summary>Environment variable that points the tests at an existing SQL Server instead of a container.</summary>
    public const string ServerOverrideVariable = "FRIDGEFORK_TESTS_SQLSERVER";

    /// <summary>The database user the API runs as in production: data reader and writer, no schema rights.</summary>
    public const string RuntimeUser = "ff_runtime";

    // A throwaway password for a container that lives for the test run; not a secret.
    private const string RuntimePassword = "Rt!" + "Test-0nly-Passw0rd";

    // Same collation as the real FridgeFork databases (accent-insensitive admin search).
    public const string Collation = "Latin1_General_100_CI_AI";

    private static readonly string? ServerOverride = Environment.GetEnvironmentVariable(ServerOverrideVariable);

    private readonly MsSqlContainer? _container = ServerOverride is null ? new MsSqlBuilder(Image).Build() : null;
    private readonly SemaphoreSlim _respawnLock = new(1, 1);
    private string _masterConnectionString = string.Empty;

    /// <summary>The database name: fixed in a container, unique on a shared instance.</summary>
    public string DatabaseName { get; } = ServerOverride is null
        ? DatabaseNamePrefix
        : DatabaseNamePrefix + "_" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>Connection string to <see cref="DatabaseName"/> as the administrator (schema changes, seeding, assertions).</summary>
    public string ConnectionString { get; private set; } = string.Empty;

    /// <summary>The connection string the API under test uses: the runtime login when it can exist, else the administrator.</summary>
    public string ApiConnectionString { get; private set; } = string.Empty;

    /// <summary>True when the API connects as <see cref="RuntimeUser"/> (a container); false on a Windows-auth-only instance.</summary>
    public bool ApiRunsAsRuntimeUser { get; private set; }

    public async ValueTask InitializeAsync()
    {
        var token = TestContext.Current.CancellationToken;
        if (_container is not null)
        {
            await _container.StartAsync(token);
            _masterConnectionString = _container.GetConnectionString();
        }
        else
        {
            _masterConnectionString = ServerOverride!;
        }

        await using (var master = new SqlConnection(_masterConnectionString))
        {
            await master.OpenAsync(token);
            // Identifiers are constants or a generated hex suffix; no user input reaches this statement.
            await ExecuteAsync(master, $"CREATE DATABASE [{DatabaseName}] COLLATE {Collation};", token);
        }

        ConnectionString = new SqlConnectionStringBuilder(_masterConnectionString)
        {
            InitialCatalog = DatabaseName,
            TrustServerCertificate = true,
        }.ConnectionString;

        await using (var db = CreateDbContext())
        {
            await db.Database.MigrateAsync(token);
        }

        await CreateRuntimePrincipalAsync(token);
    }

    private async Task CreateRuntimePrincipalAsync(CancellationToken token)
    {
        await using var admin = new SqlConnection(ConnectionString);
        await admin.OpenAsync(token);

        if (_container is not null)
        {
            await using (var master = new SqlConnection(_masterConnectionString))
            {
                await master.OpenAsync(token);
                await ExecuteAsync(master, $"CREATE LOGIN [{RuntimeUser}] WITH PASSWORD = N'{RuntimePassword}', CHECK_POLICY = OFF;", token);
            }

            await ExecuteAsync(admin, $"CREATE USER [{RuntimeUser}] FOR LOGIN [{RuntimeUser}];", token);
            ApiConnectionString = new SqlConnectionStringBuilder(ConnectionString)
            {
                UserID = RuntimeUser,
                Password = RuntimePassword,
                IntegratedSecurity = false,
            }.ConnectionString;
            ApiRunsAsRuntimeUser = true;
        }
        else
        {
            await ExecuteAsync(admin, $"CREATE USER [{RuntimeUser}] WITHOUT LOGIN;", token);
            ApiConnectionString = ConnectionString;
        }

        await ExecuteAsync(admin, $"ALTER ROLE db_datareader ADD MEMBER [{RuntimeUser}]; ALTER ROLE db_datawriter ADD MEMBER [{RuntimeUser}];", token);
    }

    /// <summary>A context over the administrator connection, for seeding and assertions. Dispose it.</summary>
    public FridgeForkDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<FridgeForkDbContext>();
        options.UseFridgeForkSqlServer(ConnectionString, enableRetryOnFailure: false);
        return new FridgeForkDbContext(options.Options);
    }

    /// <summary>
    /// An open connection that acts as the runtime user: the real login in a container, otherwise the administrator
    /// connection after <c>EXECUTE AS USER</c>. Dispose it.
    /// </summary>
    public async Task<SqlConnection> RuntimeConnectionAsync(CancellationToken cancellationToken = default)
    {
        // Not pooled: an impersonated or failed session must never be handed to another test.
        var connection = new SqlConnection(new SqlConnectionStringBuilder(ApiRunsAsRuntimeUser ? ApiConnectionString : ConnectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        if (!ApiRunsAsRuntimeUser)
        {
            await ExecuteAsync(connection, $"EXECUTE AS USER = N'{RuntimeUser}';", cancellationToken);
        }

        return connection;
    }

    /// <summary>
    /// Deletes all rows from every user table (keeping the schema and the EF migrations history). The table graph is
    /// read on every call, so tables created by a test are covered too.
    /// </summary>
    public async Task ResetAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);

        await _respawnLock.WaitAsync(cancellationToken);
        try
        {
            var respawner = await Respawner.CreateAsync(connection, new RespawnerOptions
            {
                DbAdapter = DbAdapter.SqlServer,
                TablesToIgnore = ["__EFMigrationsHistory"],
            });

            if (!string.IsNullOrWhiteSpace(respawner.DeleteSql))
            {
                await respawner.ResetAsync(connection);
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
        if (_container is not null)
        {
            await _container.DisposeAsync();
            return;
        }

        if (_masterConnectionString.Length == 0)
        {
            return;
        }

        try
        {
            SqlConnection.ClearAllPools();
            await using var master = new SqlConnection(_masterConnectionString);
            await master.OpenAsync();
            await ExecuteAsync(
                master,
                $"IF DB_ID(N'{DatabaseName}') IS NOT NULL BEGIN ALTER DATABASE [{DatabaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{DatabaseName}]; END",
                CancellationToken.None);
        }
        catch (SqlException)
        {
            // A leftover throwaway database on a developer instance is harmless; its name is unique.
        }
    }

    private static async Task ExecuteAsync(SqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

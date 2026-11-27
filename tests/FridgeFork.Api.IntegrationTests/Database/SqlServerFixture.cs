using FridgeFork.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Respawn;

namespace FridgeFork.Api.IntegrationTests.Database;

/// <summary>
/// One throwaway database on SQL Server 2025, shared by every test class of one collection (<see cref="DatabaseCollection"/>).
/// xUnit creates a collection fixture only when a test in that collection runs, so test classes outside the collections
/// (and filtered runs without them) never start Docker.
/// </summary>
/// <remarks>
/// <para>
/// Default: a database on the process-wide <see cref="SharedSqlServerContainer"/> (<c>mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04</c>;
/// Docker must be running), named <c>FridgeFork_Tests_&lt;collection&gt;</c> (<c>FridgeFork_Tests_A</c> ...). The schema comes from
/// the real EF migrations, applied as <c>sa</c>. The API under test then connects as the server login <see cref="RuntimeUser"/>
/// (created once per container) through a database user that holds <c>db_datareader</c> + <c>db_datawriter</c> only, exactly like
/// the production runtime user, so every integration test also proves the API needs no DDL rights.
/// </para>
/// <para>
/// Escape hatch for machines without Docker: set <c>FRIDGEFORK_TESTS_SQLSERVER</c> to a connection string (to master) of
/// a SQL Server 2022+ instance, e.g. <c>Server=.;Integrated Security=true;TrustServerCertificate=true</c>. Each collection then
/// creates its own database with a unique name (<c>FridgeFork_Tests_&lt;collection&gt;_&lt;8 hex&gt;</c>) and drops it at the end. A
/// Windows-authentication-only instance cannot host a SQL login, so there <see cref="RuntimeUser"/> is a user without login and
/// the API uses the admin connection (<see cref="ApiRunsAsRuntimeUser"/> is false); <see cref="RuntimeConnectionAsync"/> still lets a
/// test prove the runtime user cannot run DDL.
/// </para>
/// </remarks>
public sealed class SqlServerFixture : IAsyncLifetime
{
    public const string Image = SharedSqlServerContainer.Image;
    public const string DatabaseNamePrefix = "FridgeFork_Tests";

    /// <summary>Environment variable that points the tests at an existing SQL Server instead of a container.</summary>
    public const string ServerOverrideVariable = "FRIDGEFORK_TESTS_SQLSERVER";

    /// <summary>The database user the API runs as in production: data reader and writer, no schema rights.</summary>
    public const string RuntimeUser = SharedSqlServerContainer.RuntimeLogin;

    private const string RuntimePassword = SharedSqlServerContainer.RuntimePassword;

    // Same collation as the real FridgeFork databases (accent-insensitive admin search).
    public const string Collation = "Latin1_General_100_CI_AI";

    private static readonly string? ServerOverride = Environment.GetEnvironmentVariable(ServerOverrideVariable);

    // Fixtures of a collection that xUnit gave no name (never expected): still get distinct databases.
    private static int _unnamed;

    private readonly SemaphoreSlim _respawnLock = new(1, 1);
    private string _masterConnectionString = string.Empty;

    /// <summary>The database name: <c>FridgeFork_Tests_&lt;collection&gt;</c> in a container, with a unique suffix on a shared instance.</summary>
    public string DatabaseName { get; } = BuildDatabaseName();

    /// <summary>Connection string to <see cref="DatabaseName"/> as the administrator (schema changes, seeding, assertions).</summary>
    public string ConnectionString { get; private set; } = string.Empty;

    /// <summary>The connection string the API under test uses: the runtime login when it can exist, else the administrator.</summary>
    public string ApiConnectionString { get; private set; } = string.Empty;

    /// <summary>True when the API connects as <see cref="RuntimeUser"/> (a container); false on a Windows-auth-only instance.</summary>
    public bool ApiRunsAsRuntimeUser { get; private set; }

    private static string BuildDatabaseName()
    {
        // The collection's name ("Database.A" -> "A"), as far as the identifier allows; the unique suffix keeps two runs
        // against one developer instance apart.
        var collection = TestContext.Current.TestCollection?.TestCollectionDisplayName;
        var label = string.IsNullOrWhiteSpace(collection)
            ? "N" + Interlocked.Increment(ref _unnamed)
            : new string([.. collection.Replace("Database.", string.Empty, StringComparison.Ordinal).Where(char.IsAsciiLetterOrDigit)]);
        var name = $"{DatabaseNamePrefix}_{label}";
        return ServerOverride is null ? name : name + "_" + Guid.NewGuid().ToString("N")[..8];
    }

    public async ValueTask InitializeAsync()
    {
        var token = TestContext.Current.CancellationToken;
        _masterConnectionString = ServerOverride ?? await SharedSqlServerContainer.MasterConnectionStringAsync();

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

        if (ServerOverride is null)
        {
            // The server login exists already (SharedSqlServerContainer); each database only needs its own user.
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
        Console.WriteLine($"[memory] {DatabaseName} done: {Hosting.HostLeakProbe.Report()}");
        if (ServerOverride is null || _masterConnectionString.Length == 0)
        {
            // In a container the whole server goes away with the process; nothing to drop.
            return;
        }

        try
        {
            // Only this database's pools: other collections are still running on the same instance.
            foreach (var connectionString in new[] { ConnectionString, ApiConnectionString })
            {
                if (connectionString.Length > 0)
                {
                    using var pooled = new SqlConnection(connectionString);
                    SqlConnection.ClearPool(pooled);
                }
            }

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

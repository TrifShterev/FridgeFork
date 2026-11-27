using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace FridgeFork.Api.IntegrationTests.Database;

/// <summary>
/// The one SQL Server 2025 container of a test process, started lazily by the first collection fixture that needs it and shared
/// by every <see cref="SqlServerFixture"/> (each fixture creates its own database on it). It also holds the server-level
/// <c>ff_runtime</c> login, created once. The container is removed by Ryuk when the process ends (and, as a second line, on
/// process exit), so nothing is left running.
/// </summary>
internal static class SharedSqlServerContainer
{
    /// <summary>Pinned to the same tag as <c>tests/env/compose.e2e.yml</c>, so CI and local runs test one server build.</summary>
    public const string Image = "mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04";

    /// <summary>The server login the API runs as in production (data reader and writer, no schema rights).</summary>
    public const string RuntimeLogin = "ff_runtime";

    // A throwaway password for a container that lives for the test run; not a secret.
    public const string RuntimePassword = "Rt!" + "Test-0nly-Passw0rd";

    // Started once, whoever asks first; later callers await the same task. Not tied to any one test's cancellation token.
    private static readonly Lazy<Task<string>> Started = new(StartAsync, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The connection string to <c>master</c> as <c>sa</c>; starts the container on the first call.</summary>
    public static Task<string> MasterConnectionStringAsync() => Started.Value;

    private static async Task<string> StartAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var container = new MsSqlBuilder(Image)
            // Four test databases and their hosts share this server: leave room, but keep it below a 16 GB runner's budget.
            .WithEnvironment("MSSQL_MEMORY_LIMIT_MB", "3072")
            .Build();
        await container.StartAsync(timeout.Token);

        // Ryuk normally removes the container; this covers a runner with Ryuk disabled.
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                container.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(30));
            }
            catch (Exception e) when (e is AggregateException or ObjectDisposedException or InvalidOperationException)
            {
                // Best effort at shutdown.
            }
        };

        var master = container.GetConnectionString();
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync(timeout.Token);
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE LOGIN [{RuntimeLogin}] WITH PASSWORD = N'{RuntimePassword}', CHECK_POLICY = OFF;";
        await command.ExecuteNonQueryAsync(timeout.Token);
        return master;
    }
}

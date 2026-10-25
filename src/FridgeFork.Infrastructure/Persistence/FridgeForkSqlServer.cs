using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence;

/// <summary>
/// The one place that configures the SQL Server provider, shared by the API, the importer and
/// the design-time factory so all three build the same model.
/// </summary>
public static class FridgeForkSqlServer
{
    /// <summary>Configuration key of the application's connection string.</summary>
    public const string ConnectionStringName = "FridgeFork";

    /// <param name="options">The options builder to configure.</param>
    /// <param name="connectionString">A SQL Server connection string.</param>
    /// <param name="enableRetryOnFailure">
    /// Retry transient errors (Azure SQL resuming from auto-pause). Turn it off for callers that open
    /// their own transactions without an execution strategy.
    /// </param>
    public static DbContextOptionsBuilder UseFridgeForkSqlServer(
        this DbContextOptionsBuilder options,
        string connectionString,
        bool enableRetryOnFailure = true)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        return options.UseSqlServer(connectionString, sql =>
        {
            sql.MigrationsAssembly(typeof(FridgeForkDbContext).Assembly.GetName().Name);
            if (enableRetryOnFailure)
            {
                sql.EnableRetryOnFailure(maxRetryCount: 6, maxRetryDelay: TimeSpan.FromSeconds(10), errorNumbersToAdd: null);
            }
        });
    }
}

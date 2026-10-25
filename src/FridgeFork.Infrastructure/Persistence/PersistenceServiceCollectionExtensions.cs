using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Infrastructure.Persistence;

public static class PersistenceServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="FridgeForkDbContext"/> (and, from Phase 2, the persistence port implementations).
    /// Reads <c>ConnectionStrings:FridgeFork</c> lazily: registration never touches the database and does not
    /// throw when the connection string is missing (build-time OpenAPI generation runs it without one).
    /// Resolving the context without a connection string throws <see cref="InvalidOperationException"/>.
    /// </summary>
    public static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddDbContext<FridgeForkDbContext>(options =>
        {
            var connectionString = configuration.GetConnectionString(FridgeForkSqlServer.ConnectionStringName);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    $"The connection string 'ConnectionStrings:{FridgeForkSqlServer.ConnectionStringName}' is not configured.");
            }

            options.UseFridgeForkSqlServer(connectionString);
        });

        return services;
    }
}

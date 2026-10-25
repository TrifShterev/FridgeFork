using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FridgeFork.Infrastructure.Persistence;

/// <summary>
/// Used by <c>dotnet ef</c> (migrations add, database update, bundles). The connection string comes from
/// the <c>ConnectionStrings__FridgeFork</c> environment variable, falling back to the local dev database.
/// <c>dotnet ef database update --connection "…"</c> overrides both.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<FridgeForkDbContext>
{
    private const string LocalDevelopment =
        "Server=.;Database=FridgeFork;Integrated Security=true;TrustServerCertificate=true";

    public FridgeForkDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__FridgeFork");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = LocalDevelopment;
        }

        var options = new DbContextOptionsBuilder<FridgeForkDbContext>();
        options.UseFridgeForkSqlServer(connectionString, enableRetryOnFailure: false);

        return new FridgeForkDbContext(options.Options);
    }
}

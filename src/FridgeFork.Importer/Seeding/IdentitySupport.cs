using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Importer.Seeding;

/// <summary>
/// Identity services over <see cref="FridgeForkDbContext"/> for the console tools, so password hashes and
/// authenticator keys are written exactly as ASP.NET Core Identity expects (same stores, same hasher).
/// </summary>
internal static class IdentitySupport
{
    public static ServiceProvider Build(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<FridgeForkDbContext>(options => options.UseFridgeForkSqlServer(connectionString, enableRetryOnFailure: false));
        services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 10;
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<FridgeForkDbContext>();
        return services.BuildServiceProvider();
    }

    /// <summary>Creates the User and Admin roles when missing.</summary>
    public static async Task EnsureRolesAsync(RoleManager<IdentityRole<Guid>> roles)
    {
        foreach (var name in new[] { Roles.User, Roles.Admin })
        {
            if (!await roles.RoleExistsAsync(name))
            {
                Throw(await roles.CreateAsync(new IdentityRole<Guid>(name) { Id = SeedIds.For("role:" + name) }), "create role " + name);
            }
        }
    }

    public static void Throw(IdentityResult result, string action)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"Could not {action}: " + string.Join("; ", result.Errors.Select(e => e.Description)));
        }
    }
}

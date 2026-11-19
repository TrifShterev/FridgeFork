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

    /// <summary>
    /// The fixed ids of the Identity roles. Pro and SuperAdmin are the same ids the 20261101_AddRoleHierarchy
    /// migration inserts; User and Admin keep their deterministic ids.
    /// </summary>
    public static Guid RoleId(string name) => name switch
    {
        Roles.SuperAdmin => new Guid("fa504a2b-649d-4022-bba4-ea73dcb1e5b5"),
        Roles.Pro => new Guid("c2183b3c-9af1-4f31-b2b0-acacf1bc83b0"),
        Roles.Premium => new Guid("7d3b9e52-4a1c-4f6e-9b8a-5c2e1f0a6d44"),
        Roles.CompanyAdmin => new Guid("3e8f6a10-5b7d-4c29-a1e4-8d9c0b2f7a65"),
        _ => SeedIds.For("role:" + name),
    };

    /// <summary>Creates the User, Pro, Admin and SuperAdmin roles when missing.</summary>
    public static async Task EnsureRolesAsync(RoleManager<IdentityRole<Guid>> roles)
    {
        foreach (var name in new[] { Roles.User, Roles.Pro, Roles.Premium, Roles.Admin, Roles.SuperAdmin, Roles.CompanyAdmin })
        {
            if (!await roles.RoleExistsAsync(name))
            {
                Throw(await roles.CreateAsync(new IdentityRole<Guid>(name) { Id = RoleId(name) }), "create role " + name);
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

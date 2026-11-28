using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Admin;

[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class UserManagementTests(SqlServerFixture database) : DatabaseTest(database)
{
    private async Task<TestUser> CreateSuperAdminAsync()
    {
        var superAdmin = await App.CreateUserAsync(Roles.Admin);
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
        {
            (await roles.CreateAsync(new IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
        }

        (await users.AddToRoleAsync(
            (await users.FindByIdAsync(superAdmin.Id.ToString())).ShouldNotBeNull(),
            Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        return superAdmin;
    }

    [Fact]
    public async Task SuperAdmin_CanCreateFilterAndChangeAUserRole()
    {
        await StartAsync();
        var superAdmin = await CreateSuperAdminAsync();
        var session = await App.LoginAdminAsync(superAdmin);
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            foreach (var role in new[] { Roles.User, Roles.Pro })
            {
                if (!await roles.RoleExistsAsync(role))
                {
                    (await roles.CreateAsync(new IdentityRole<Guid>(role))).Succeeded.ShouldBeTrue();
                }
            }
        }

        var email = $"managed-{Guid.NewGuid():N}@example.test";
        using var created = await App.PostAsync(
            "/api/v1/admin/users",
            new
            {
                email,
                displayName = "Managed User",
                role = "pro",
                password = "Managed-Correct-Password-9!",
                proExpiresAt = DateTimeOffset.UtcNow.AddDays(30),
            },
            session.AccessToken);

        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        var createdJson = await TestApp.JsonAsync(created);
        var userId = createdJson.GetProperty("id").GetGuid();
        createdJson.GetProperty("email").GetString().ShouldBe(email);
        createdJson.GetProperty("roleLevel").GetString().ShouldBe("pro");
        createdJson.TryGetProperty("password", out _).ShouldBeFalse();

        using var filtered = await App.GetAsync($"/api/v1/admin/users?q={Uri.EscapeDataString(email)}", session.AccessToken);
        filtered.StatusCode.ShouldBe(HttpStatusCode.OK);
        var filteredJson = await TestApp.JsonAsync(filtered);
        filteredJson.GetProperty("items").GetArrayLength().ShouldBe(1);

        using var changed = await App.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/users/{userId}/role",
            new { role = "user", proExpiresAt = (DateTimeOffset?)null },
            session.AccessToken);
        changed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(changed)).GetProperty("roleLevel").GetString().ShouldBe("user");
        (await App.AuditAsync("auth.role-changed")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AdminUserManagement_GuestAndNormalUserAreForbidden()
    {
        await StartAsync();

        using var guest = await App.GetAsync("/api/v1/admin/users");
        guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var user = await App.CreateUserAsync();
        var session = await App.LoginAsync(user);
        using var normalUser = await App.GetAsync("/api/v1/admin/users", session.AccessToken);
        normalUser.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task SuperAdmin_CannotChangeItsOwnRole()
    {
        await StartAsync();
        var superAdmin = await CreateSuperAdminAsync();
        var session = await App.LoginAdminAsync(superAdmin);

        using var response = await App.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/users/{superAdmin.Id}/role",
            new { role = "user", proExpiresAt = (DateTimeOffset?)null },
            session.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("cannot-manage-self");
    }

    [Fact]
    public async Task AnAdmin_CanListUsers_WhichIsNoLongerSuperAdminOnly()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var session = await App.LoginAdminAsync(admin);

        using var response = await App.GetAsync("/api/v1/admin/users", session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AnAdmin_CannotChangeAnAdminsRole_403UserNotManageable()
    {
        await StartAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var session = await App.LoginAdminAsync(admin);
        var otherAdmin = await App.CreateUserAsync(Roles.Admin, enrolled: false);

        using var response = await App.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/users/{otherAdmin.Id}/role",
            new { role = "user", proExpiresAt = (DateTimeOffset?)null },
            session.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("user-not-manageable");
    }
}

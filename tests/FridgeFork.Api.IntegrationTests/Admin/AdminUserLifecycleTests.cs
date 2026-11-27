using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Admin;

/// <summary>
/// The account lifecycle of user management: an Admin soft-deletes accounts below Admin (the account then cannot sign in or
/// refresh), a SuperAdmin restores and permanently erases a soft-deleted account (its public recipes stay without an author,
/// its other recipes and saves go), the status filter, and the 403 and 409 answers of the target rules. Audit rows are
/// written for each action, without personal data.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class AdminUserLifecycleTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string UsersUrl = "/api/v1/admin/users";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>An Admin (signed in with the second factor), or a SuperAdmin when <paramref name="superAdmin"/>.</summary>
    private async Task<(TestUser User, ApiSession Session)> ManagerAsync(bool superAdmin)
    {
        var user = await App.CreateUserAsync(Roles.Admin);
        if (superAdmin)
        {
            await using var scope = App.Factory.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
            {
                (await roles.CreateAsync(new IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
            }

            (await users.AddToRoleAsync((await users.FindByIdAsync(user.Id.ToString())).ShouldNotBeNull(), Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        }

        return (user, await App.LoginAdminAsync(user));
    }

    private async Task<TestUser> AccountAsync(string role = Roles.User) => await App.CreateUserAsync(role, enrolled: false);

    private Task<HttpResponseMessage> SoftDeleteAsync(Guid id, string bearer) =>
        App.SendAsync(HttpMethod.Delete, $"{UsersUrl}/{id}", bearer: bearer);

    private Task<HttpResponseMessage> RestoreAsync(Guid id, string bearer) =>
        App.PostAsync($"{UsersUrl}/{id}/restore", null, bearer);

    private Task<HttpResponseMessage> EraseAsync(Guid id, string bearer) =>
        App.SendAsync(HttpMethod.Delete, $"{UsersUrl}/{id}/permanent", bearer: bearer);

    private async Task<JsonElement> ListAsync(string bearer, string? status = null)
    {
        var query = status is null ? string.Empty : $"?status={status}";
        using var response = await App.GetAsync(UsersUrl + query, bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private static IEnumerable<Guid> IdsOf(JsonElement list) =>
        list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid());

    private async Task<T> WithAdminAsync<T>(Func<FridgeForkDbContext, Task<T>> action)
    {
        await using var db = Database.CreateDbContext();
        return await action(db);
    }

    // ---------------------------------------------------------------- soft delete

    [Fact]
    public async Task AnAdmin_SoftDeletesAUser_AndTheAccountIsMarkedDeleted()
    {
        await StartAsync();
        var (adminUser, admin) = await ManagerAsync(superAdmin: false);
        var target = await AccountAsync();

        using var response = await SoftDeleteAsync(target.Id, admin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Token));
        var row = await WithAdminAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == target.Id, Token));
        row.DeletedAt.ShouldNotBeNull();
        row.DeletedBy.ShouldBe(adminUser.Id);
        (await App.AuditAsync("users.soft-delete")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ASoftDeletedUser_CannotSignIn_AndIsAnsweredLockedOutWithRetryAfterOfAtMostADay()
    {
        await StartAsync();
        var (_, admin) = await ManagerAsync(superAdmin: false);
        var target = await App.CreateUserAsync(Roles.User, enrolled: false);
        using (await SoftDeleteAsync(target.Id, admin.AccessToken)) { }

        using var attempt = await App.LoginRawAsync(target.Email, target.Password);

        await attempt.ShouldBeProblemAsync((HttpStatusCode)429, "locked-out");
        attempt.Headers.RetryAfter.ShouldNotBeNull();
        attempt.Headers.RetryAfter!.Delta.ShouldNotBeNull().ShouldBeLessThanOrEqualTo(TimeSpan.FromSeconds(86400));
    }

    [Fact]
    public async Task ASoftDeletedUser_CannotRefresh_AndTheirSessionsEnd()
    {
        await StartAsync();
        var (_, admin) = await ManagerAsync(superAdmin: false);
        var target = await App.CreateUserAsync(Roles.User, enrolled: false);
        var session = await App.LoginAsync(target);

        using (await SoftDeleteAsync(target.Id, admin.AccessToken)) { }
        using var refresh = await App.RefreshAsync(session.RefreshToken);

        refresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ASoftDelete_WritesAnAuditRow_WithTheRoleAndSessionsEnded_AndNoEmail()
    {
        await StartAsync();
        var (_, admin) = await ManagerAsync(superAdmin: false);
        var target = await App.CreateUserAsync(Roles.Pro, enrolled: false);
        await App.LoginAsync(target);

        using (await SoftDeleteAsync(target.Id, admin.AccessToken)) { }

        var audit = (await App.AuditAsync("users.soft-delete")).ShouldHaveSingleItem();
        audit.TargetId.ShouldBe(target.Id.ToString());
        var details = JsonDocument.Parse(audit.DetailsJson!).RootElement;
        details.GetProperty("role").GetString().ShouldBe("pro");
        details.GetProperty("sessionsEnded").GetInt32().ShouldBeGreaterThanOrEqualTo(1);
        audit.DetailsJson!.ShouldNotContain(target.Email);
    }

    [Fact]
    public async Task AnAdmin_CannotSoftDeleteAnAdmin_403UserNotManageable()
    {
        await StartAsync();
        var (_, admin) = await ManagerAsync(superAdmin: false);
        var otherAdmin = await App.CreateUserAsync(Roles.Admin, enrolled: false);

        using var response = await SoftDeleteAsync(otherAdmin.Id, admin.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("user-not-manageable");
    }

    [Fact]
    public async Task NobodyManagesTheirOwnAccount_403CannotManageSelf()
    {
        await StartAsync();
        var (self, admin) = await ManagerAsync(superAdmin: true);

        using var response = await SoftDeleteAsync(self.Id, admin.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("cannot-manage-self");
    }

    [Fact]
    public async Task ASuperAdmin_CannotSoftDeleteASuperAdmin_403UserNotManageable()
    {
        await StartAsync();
        var (_, admin) = await ManagerAsync(superAdmin: true);
        var (otherSuper, _) = await ManagerAsync(superAdmin: true);

        using var response = await SoftDeleteAsync(otherSuper.Id, admin.AccessToken);

        (await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString()
            .ShouldBe("user-not-manageable");
    }

    [Fact]
    public async Task ASuperAdmin_SoftDeletesAnAdmin()
    {
        await StartAsync();
        var (_, superAdmin) = await ManagerAsync(superAdmin: true);
        var admin = await App.CreateUserAsync(Roles.Admin, enrolled: false);

        using var response = await SoftDeleteAsync(admin.Id, superAdmin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    // ---------------------------------------------------------------- restore and erase: the roles

    [Fact]
    public async Task AnAdmin_CannotRestoreOrErase_403()
    {
        await StartAsync();
        var (_, admin) = await ManagerAsync(superAdmin: false);
        var target = await App.CreateUserAsync(Roles.User, enrolled: false);
        using (await SoftDeleteAsync(target.Id, admin.AccessToken)) { }

        using var restore = await RestoreAsync(target.Id, admin.AccessToken);
        using var erase = await EraseAsync(target.Id, admin.AccessToken);

        restore.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        erase.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ASuperAdmin_RestoresASoftDeletedUser_AndTheyCanSignInAgain()
    {
        await StartAsync();
        var (_, superAdmin) = await ManagerAsync(superAdmin: true);
        var target = await App.CreateUserAsync(Roles.User, enrolled: false);
        using (await SoftDeleteAsync(target.Id, superAdmin.AccessToken)) { }

        using var restore = await RestoreAsync(target.Id, superAdmin.AccessToken);

        restore.StatusCode.ShouldBe(HttpStatusCode.OK, await restore.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(restore)).GetProperty("deletedAt").ValueKind.ShouldBe(JsonValueKind.Null);
        (await App.LoginAsync(target)).AccessToken.ShouldNotBeNullOrWhiteSpace();
        (await App.AuditAsync("users.restore")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task EraseOfAnActiveAccount_Is409UserNotDeleted()
    {
        await StartAsync();
        var (_, superAdmin) = await ManagerAsync(superAdmin: true);
        var target = await AccountAsync();

        using var response = await EraseAsync(target.Id, superAdmin.AccessToken);

        (await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString()
            .ShouldBe("user-not-deleted");
    }

    [Fact]
    public async Task ARoleChange_OfASoftDeletedUser_Is409UserDeleted()
    {
        await StartAsync();
        var (_, superAdmin) = await ManagerAsync(superAdmin: true);
        var target = await AccountAsync();
        using (await SoftDeleteAsync(target.Id, superAdmin.AccessToken)) { }

        using var changed = await App.SendAsync(HttpMethod.Put, $"{UsersUrl}/{target.Id}/role", new { role = "pro", proExpiresAt = (DateTimeOffset?)null }, superAdmin.AccessToken);

        (await changed.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("user-deleted");
    }

    // ---------------------------------------------------------------- erase

    [Fact]
    public async Task EraseOfASoftDeletedUser_RemovesTheAccount_AndAuditsTheCounts_WithoutPersonalData()
    {
        await StartAsync(ShoppingSeed.SeedAsync);
        var (_, superAdmin) = await ManagerAsync(superAdmin: true);
        var target = await AccountAsync();
        var session = await App.LoginAsync(target);
        using (await App.PostAsync("/api/v1/me/shopping-list/items", new { recipeIds = new[] { ShoppingSeed.Soup }, productIds = new[] { ShoppingSeed.Tomato } }, session.AccessToken)) { }
        using (await App.SendAsync(HttpMethod.Put, $"/api/v1/me/saved-recipes/{ShoppingSeed.Soup}", bearer: session.AccessToken)) { }
        using (await SoftDeleteAsync(target.Id, superAdmin.AccessToken)) { }

        using var erased = await EraseAsync(target.Id, superAdmin.AccessToken);

        erased.StatusCode.ShouldBe(HttpStatusCode.NoContent, await erased.Content.ReadAsStringAsync(Token));
        (await WithAdminAsync(db => db.Users.AnyAsync(u => u.Id == target.Id, Token))).ShouldBeFalse();
        (await WithAdminAsync(db => db.SavedRecipes.AnyAsync(s => s.UserId == target.Id, Token))).ShouldBeFalse();
        (await WithAdminAsync(db => db.ShoppingListItems.AnyAsync(i => i.UserId == target.Id, Token))).ShouldBeFalse();
        var audit = (await App.AuditAsync("users.erase")).ShouldHaveSingleItem();
        audit.DetailsJson!.ShouldNotContain(target.Email);
        audit.DetailsJson!.ShouldNotContain(target.Id.ToString("N"));
    }

    [Fact]
    public async Task Erase_AnonymisesAPublicRecipe_AndDeletesTheRestOfTheUsersRecipes()
    {
        await StartAsync(ShoppingSeed.SeedAsync);
        var (_, superAdmin) = await ManagerAsync(superAdmin: true);
        var author = await AccountAsync();
        var bystander = await AccountAsync();
        await WithAdminAsync(async db =>
        {
            db.Recipes.Single(r => r.Id == ShoppingSeed.Soup).AuthorId = author.Id;
            db.Recipes.Single(r => r.Id == ShoppingSeed.HideMe).Visibility = Visibility.Private;
            db.Recipes.Single(r => r.Id == ShoppingSeed.HideMe).AuthorId = author.Id;
            db.Recipes.Single(r => r.Id == ShoppingSeed.DeleteMe).Visibility = Visibility.Pending;
            db.Recipes.Single(r => r.Id == ShoppingSeed.DeleteMe).AuthorId = author.Id;
            db.Recipes.Single(r => r.Id == ShoppingSeed.PurgeMe).Visibility = Visibility.Rejected;
            db.Recipes.Single(r => r.Id == ShoppingSeed.PurgeMe).AuthorId = author.Id;
            db.SavedRecipes.Add(new SavedRecipe { UserId = bystander.Id, RecipeId = ShoppingSeed.HideMe, SavedAt = DateTime.UtcNow });
            await db.SaveChangesAsync(Token);
            return 0;
        });
        using (await SoftDeleteAsync(author.Id, superAdmin.AccessToken)) { }

        using var erased = await EraseAsync(author.Id, superAdmin.AccessToken);

        erased.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var soup = await WithAdminAsync(db => db.Recipes.AsNoTracking().SingleAsync(r => r.Id == ShoppingSeed.Soup, Token));
        soup.AuthorId.ShouldBeNull("the public recipe stays in the catalogue without an author");
        soup.Visibility.ShouldBe(Visibility.Public);
        (await WithAdminAsync(db => db.Recipes.AnyAsync(r => r.Id == ShoppingSeed.HideMe, Token))).ShouldBeFalse("a private recipe is deleted");
        (await WithAdminAsync(db => db.Recipes.AnyAsync(r => r.Id == ShoppingSeed.DeleteMe, Token))).ShouldBeFalse("a pending recipe is deleted");
        (await WithAdminAsync(db => db.Recipes.AnyAsync(r => r.Id == ShoppingSeed.PurgeMe, Token))).ShouldBeFalse("a rejected recipe is deleted");
        (await WithAdminAsync(db => db.SavedRecipes.AnyAsync(s => s.UserId == bystander.Id && s.RecipeId == ShoppingSeed.HideMe, Token))).ShouldBeFalse(
            "the other user's save of the deleted recipe goes with it");
        var audit = JsonDocument.Parse((await App.AuditAsync("users.erase")).ShouldHaveSingleItem().DetailsJson!).RootElement;
        audit.GetProperty("recipesAnonymised").GetInt32().ShouldBe(1);
        audit.GetProperty("recipesDeleted").GetInt32().ShouldBe(3);
    }

    [Fact]
    public async Task Erase_OfAnAccountWithReviewHistory_Is409UserHasAdminHistory_AndNothingIsErased()
    {
        await StartAsync(ShoppingSeed.SeedAsync);
        var (_, superAdmin) = await ManagerAsync(superAdmin: true);
        var reviewer = await App.CreateUserAsync(Roles.Admin, enrolled: false);
        await WithAdminAsync(async db =>
        {
            db.ApprovalBatches.Add(new ApprovalBatch
            {
                Id = Guid.NewGuid(),
                AdminId = reviewer.Id,
                CreatedAt = DateTime.UtcNow,
                Langs = [Language.En],
                Count = 1,
            });
            await db.SaveChangesAsync(Token);
            return 0;
        });
        using (await SoftDeleteAsync(reviewer.Id, superAdmin.AccessToken)) { }

        using var response = await EraseAsync(reviewer.Id, superAdmin.AccessToken);

        (await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString()
            .ShouldBe("user-has-admin-history");
        (await WithAdminAsync(db => db.Users.AnyAsync(u => u.Id == reviewer.Id, Token))).ShouldBeTrue("the account is still there");
    }

    [Fact]
    public async Task AnErasedAccount_IsGone_FromTheAdminView()
    {
        await StartAsync();
        var (_, superAdmin) = await ManagerAsync(superAdmin: true);
        var target = await AccountAsync();
        using (await SoftDeleteAsync(target.Id, superAdmin.AccessToken)) { }
        using (await EraseAsync(target.Id, superAdmin.AccessToken)) { }

        using var lookup = await App.GetAsync($"{UsersUrl}/{target.Id}", superAdmin.AccessToken);

        lookup.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---------------------------------------------------------------- the status filter

    [Fact]
    public async Task TheStatusFilter_DefaultsToActive_AndSeparatesDeleted()
    {
        await StartAsync();
        var (_, admin) = await ManagerAsync(superAdmin: false);
        var live = await AccountAsync();
        var gone = await AccountAsync();
        using (await SoftDeleteAsync(gone.Id, admin.AccessToken)) { }

        var defaults = IdsOf(await ListAsync(admin.AccessToken)).ToList();
        var deleted = IdsOf(await ListAsync(admin.AccessToken, "deleted")).ToList();
        var all = IdsOf(await ListAsync(admin.AccessToken, "all")).ToList();

        defaults.ShouldContain(live.Id);
        defaults.ShouldNotContain(gone.Id);
        deleted.ShouldBe([gone.Id]);
        all.ShouldContain(live.Id);
        all.ShouldContain(gone.Id);
    }

    [Fact]
    public async Task ADeletedRow_CarriesItsDeletionDate()
    {
        await StartAsync();
        var (_, admin) = await ManagerAsync(superAdmin: false);
        var gone = await AccountAsync();
        using (await SoftDeleteAsync(gone.Id, admin.AccessToken)) { }

        var row = (await ListAsync(admin.AccessToken, "deleted")).GetProperty("items").EnumerateArray().Single();

        row.GetProperty("deletedAt").ValueKind.ShouldNotBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task AnAdmin_ListsUsers_AndACreatedAdminIsRefused_ForTheSuperAdminOnly()
    {
        await StartAsync();
        var (_, admin) = await ManagerAsync(superAdmin: false);

        using var response = await App.PostAsync(UsersUrl, new
        {
            email = $"admin-{Guid.NewGuid():N}@example.test",
            displayName = "New Admin",
            role = "admin",
            password = "Managed-Correct-Password-9!",
        }, admin.AccessToken);

        (await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString()
            .ShouldBe("role-not-assignable");
    }

    [Fact]
    public async Task AnAdmin_CanCreateAUser_AndPremium()
    {
        await StartAsync();
        var (_, admin) = await ManagerAsync(superAdmin: false);
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            // A Premium account stores the Premium, Pro and User roles: they must exist (the seed creates them in production).
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            foreach (var role in Roles.StoredRolesFor(RoleLevel.Premium))
            {
                if (!await roles.RoleExistsAsync(role))
                {
                    (await roles.CreateAsync(new IdentityRole<Guid>(role))).Succeeded.ShouldBeTrue();
                }
            }
        }

        using var premium = await App.PostAsync(UsersUrl, new
        {
            email = $"premium-{Guid.NewGuid():N}@example.test",
            displayName = "Premium",
            role = "premium",
            password = "Managed-Correct-Password-9!",
            proExpiresAt = App.Clock.GetUtcNow().AddMonths(1),
        }, admin.AccessToken);

        premium.StatusCode.ShouldBe(HttpStatusCode.Created, await premium.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(premium)).GetProperty("roleLevel").GetString().ShouldBe("premium");
    }
}

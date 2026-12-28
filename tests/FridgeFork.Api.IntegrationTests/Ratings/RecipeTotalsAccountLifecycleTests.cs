using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Application.Comments;
using FridgeFork.Application.Ratings;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Ratings;

/// <summary>
/// The in-memory rating totals and comment counts after an account's soft-delete, restore, erase and self-deletion (T1.3: no
/// timer reloads them any more).
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class RecipeTotalsAccountLifecycleTests(SqlServerFixture database) : DatabaseTest(database)
{
    private static readonly Guid Soup = ShoppingSeed.Soup;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private RatingTotals Rating => App.Factory.Services.GetRequiredService<RecipeRatingCache>().Get(Soup);

    private int Comments => App.Factory.Services.GetRequiredService<RecipeCommentCountCache>().Get(Soup);

    /// <summary>A user who voted 5 and commented on the soup.</summary>
    private async Task<(TestUser User, ApiSession Session)> VoterAsync()
    {
        var user = await App.CreateUserAsync();
        var session = await App.LoginAsync(user);
        using var vote = await App.SendAsync(HttpMethod.Put, $"/api/v1/me/recipe-ratings/{Soup}", new { stars = 5 }, session.AccessToken);
        vote.StatusCode.ShouldBe(HttpStatusCode.OK, await vote.Content.ReadAsStringAsync(Token));
        using var comment = await App.PostAsync($"/api/v1/recipes/{Soup}/comments", new { body = "Good soup." }, session.AccessToken);
        comment.StatusCode.ShouldBe(HttpStatusCode.Created, await comment.Content.ReadAsStringAsync(Token));
        return (user, session);
    }

    private async Task<string> SuperAdminAsync()
    {
        var admin = await App.CreateUserAsync(Roles.Admin);
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
            {
                (await roles.CreateAsync(new IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
            }

            (await users.AddToRoleAsync((await users.FindByIdAsync(admin.Id.ToString())).ShouldNotBeNull(), Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        }

        return (await App.LoginAdminAsync(admin)).AccessToken;
    }

    private async Task NoContentOrOkAsync(HttpResponseMessage response)
    {
        using (response)
        {
            response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync(Token));
        }
    }

    [Fact]
    public async Task SoftDeleteRestoreAndErase_UpdateTheTotals()
    {
        await StartAsync(ShoppingSeed.SeedAsync);
        var (user, _) = await VoterAsync();
        await VoterAsync();
        var super = await SuperAdminAsync();
        Rating.ShouldBe(new RatingTotals(10, 2));
        Comments.ShouldBe(2);

        await NoContentOrOkAsync(await App.SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{user.Id}", bearer: super));
        Rating.ShouldBe(new RatingTotals(5, 1));

        await NoContentOrOkAsync(await App.PostAsync($"/api/v1/admin/users/{user.Id}/restore", null, super));
        Rating.ShouldBe(new RatingTotals(10, 2));

        await NoContentOrOkAsync(await App.SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{user.Id}", bearer: super));
        // A comment removed behind the API's back shows whether the erase reloaded the counts.
        await using (var db = Database.CreateDbContext())
        {
            await db.Comments.Where(c => c.AuthorId == user.Id).ExecuteDeleteAsync(Token);
        }

        await NoContentOrOkAsync(await App.SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{user.Id}/permanent", bearer: super));

        Rating.ShouldBe(new RatingTotals(5, 1));
        Comments.ShouldBe(1);
    }

    [Fact]
    public async Task SelfDeletion_UpdatesTheTotals()
    {
        await StartAsync(ShoppingSeed.SeedAsync);
        var (user, session) = await VoterAsync();
        Rating.ShouldBe(new RatingTotals(5, 1));

        await NoContentOrOkAsync(await App.SendAsync(HttpMethod.Delete, "/api/v1/me", new { password = user.Password }, session.AccessToken));

        Rating.ShouldBe(RatingTotals.None);
    }
}

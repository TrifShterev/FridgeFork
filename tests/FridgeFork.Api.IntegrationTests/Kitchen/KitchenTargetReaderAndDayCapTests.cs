using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Abstractions.Kitchen;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Kitchen;

/// <summary>
/// <see cref="IKitchenTargetReader"/> read directly (the port the kitchen handlers use to decide what an entry may point at):
/// visible saved recipes and menus, the caller's own live recipes, and nothing hidden, deleted or someone else's. And the
/// planner's day cap under concurrent writes: a burst of plans onto one day holding 19 entries lets exactly one through.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class KitchenTargetReaderAndDayCapTests(SqlServerFixture database) : KitchenApiTestBase(database)
{
    private Task<int> UpdateAsync(Func<FridgeForkDbContext, Task> change) =>
        WithDbAsync(async db =>
        {
            await change(db);
            await db.SaveChangesAsync(Token);
            return 0;
        });

    // ---------------------------------------------------------------- the reader

    [Fact]
    public async Task TheReader_ListsOnlyWhatTheCallerMayPlace()
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Pro);
        var (other, _) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        await SaveRecipesAsync(token, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Stew);
        await SaveMenuAsync(token, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Stew);
        var visibleMenu = await CreateMenuIdAsync(token, "Visible", (ShoppingSeed.Soup, "starter"));
        var hiddenMenu = await CreateMenuIdAsync(token, "Hidden", (ShoppingSeed.Soup, "dessert"));
        var ownLive = await AddOwnRecipeAsync(user.Id, "own-live");
        var ownDeleted = await AddOwnRecipeAsync(user.Id, "own-deleted");
        var theirs = await AddOwnRecipeAsync(other.Id, "theirs");
        await UpdateAsync(db => db.Recipes.Where(r => r.Id == ownDeleted).ExecuteUpdateAsync(s => s.SetProperty(r => r.DeletedAt, DateTime.UtcNow), Token));
        await UpdateAsync(db => db.SavedRecipes.Where(s => s.UserId == user.Id && s.RecipeId == ShoppingSeed.Pasta).ExecuteUpdateAsync(s => s.SetProperty(r => r.HiddenAt, DateTime.UtcNow), Token));
        await UpdateAsync(db => db.KitchenMenus.Where(m => m.Id == hiddenMenu).ExecuteUpdateAsync(s => s.SetProperty(m => m.HiddenAt, DateTime.UtcNow), Token));

        KitchenTargets? targets = null;
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            targets = await scope.ServiceProvider.GetRequiredService<IKitchenTargetReader>().ReadAsync(user.Id, Token);
        }

        var saved = targets!.SavedRecipeIds;
        saved.ShouldContain(ShoppingSeed.Soup);
        saved.ShouldContain(ShoppingSeed.Stew);
        saved.ShouldNotContain(ShoppingSeed.Pasta, "a hidden saved recipe is not a target");
        saved.Count.ShouldBe(2);

        targets.AuthoredRecipeIds.ShouldContain(ownLive, "the caller's own recipe, pending or public, is a target");
        targets.AuthoredRecipeIds.ShouldNotContain(ownDeleted, "a deleted recipe is not");
        targets.AuthoredRecipeIds.ShouldNotContain(theirs, "another user's recipe is not");

        targets.KitchenMenuIds.ShouldContain(visibleMenu);
        targets.KitchenMenuIds.ShouldNotContain(hiddenMenu, "a hidden custom menu is not");

        targets.SavedMenuIds.Count.ShouldBe(1, "the one saved menu is visible");

        targets.OwnsRecipe(ShoppingSeed.Soup).ShouldBeTrue();
        targets.OwnsRecipe(ownLive).ShouldBeTrue();
        targets.OwnsRecipe(theirs).ShouldBeFalse();
        targets.OwnsRecipe(ShoppingSeed.Pasta).ShouldBeFalse();
    }

    [Fact]
    public async Task TheReader_HidesASavedMenuOnceItIsHidden()
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Stew);
        await SaveMenuAsync(session.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Stew);
        await UpdateAsync(db => db.SavedMenus.Where(m => m.UserId == user.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.HiddenAt, DateTime.UtcNow), Token));

        KitchenTargets targets;
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            targets = await scope.ServiceProvider.GetRequiredService<IKitchenTargetReader>().ReadAsync(user.Id, Token);
        }

        targets.SavedMenuIds.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- the day cap under concurrency

    [Fact]
    public async Task ConcurrentPlans_OntoANearlyFullDay_OneIsCreated_AndTheRestAre409()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        await SaveRecipesAsync(token, ShoppingSeed.Soup);
        var today = Today(App);
        for (var i = 0; i < 19; i++)
        {
            await AddEntryOkAsync(token, today, "snack", "recipe", ShoppingSeed.Soup);
        }

        var responses = await ConcurrentAttempts.ReleaseTogetherAsync(
            5,
            _ => AddEntryAsync(token, today, "dinner", "recipe", ShoppingSeed.Soup));
        try
        {
            responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1, "the day holds 20, so exactly one plan fits");
            var refused = responses.Where(r => r.StatusCode == HttpStatusCode.Conflict).ToArray();
            refused.Length.ShouldBe(4);
            foreach (var response in refused)
            {
                var body = await response.Content.ReadAsStringAsync(Token);
                body.ShouldContain("meal-plan-day-full");
            }
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }

        var plan = await PlanAsync(token, today, today);
        plan.GetProperty("entries").GetArrayLength().ShouldBe(20, "no write slipped past the cap");
    }
}

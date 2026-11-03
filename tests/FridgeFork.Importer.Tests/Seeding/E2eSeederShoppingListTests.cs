using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
using FridgeFork.Importer.Seeding;
using FridgeFork.Importer.Tests.Support;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Tests.Seeding;

/// <summary>
/// <c>seed --profile e2e</c> and the shopping list: <c>--reset</c> empties the seeded admin's and user's lists (the reset
/// replaces every seeded recipe, so their source lines would vanish and leave source-less items behind), a plain re-run
/// changes nothing, and another account's list is never touched. Real SQL Server 2025 (Testcontainers).
/// </summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class E2eSeederShoppingListTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private Task SeedAsync(bool reset) =>
        E2eSeeder.RunAsync(new SeedOptions(database.ConnectionString, Reset: reset), TextWriter.Null, Token);

    private static Guid AdminId => SeedIds.User(new SeedOptions("unused").AdminEmail);

    private static Guid UserId => SeedIds.User(new SeedOptions("unused").UserEmail);

    /// <summary>Gives the admin, the user and a third account one list item each, the first two with a source line of a seeded recipe.</summary>
    private async Task<Guid> FillListsAsync()
    {
        await using var db = database.CreateDbContext();
        var other = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = "other@example.test",
            NormalizedUserName = "OTHER@EXAMPLE.TEST",
            Email = "other@example.test",
            NormalizedEmail = "OTHER@EXAMPLE.TEST",
            CreatedAt = DateTime.UtcNow,
        };
        db.Users.Add(other);

        var recipe = await db.Recipes.AsNoTracking().OrderBy(r => r.Slug).FirstAsync(Token);
        var line = await db.RecipeIngredients.AsNoTracking().Where(i => i.RecipeId == recipe.Id).OrderBy(i => i.Position).FirstAsync(Token);
        var now = DateTime.UtcNow;
        foreach (var userId in new[] { AdminId, UserId, other.Id })
        {
            db.ShoppingListItems.Add(new ShoppingListItem
            {
                UserId = userId,
                ProductId = line.ProductId,
                AddedAt = now,
                UpdatedAt = now,
                Sources = [new ShoppingListItemSource { UserId = userId, ProductId = line.ProductId, RecipeId = recipe.Id, Position = line.Position, Quantity = Quantity.Of(100, Unit.Gram) }],
            });
            db.ShoppingListRecipes.Add(new ShoppingListRecipe { UserId = userId, RecipeId = recipe.Id, Servings = 6, UpdatedAt = now });
        }

        await db.SaveChangesAsync(Token);
        return other.Id;
    }

    [Fact]
    public async Task Reset_EmptiesTheSeededUsersLists_AndLeavesAnotherAccountsItemAlone()
    {
        await SeedAsync(reset: false);
        var otherId = await FillListsAsync();

        await SeedAsync(reset: true);

        await using var db = database.CreateDbContext();
        (await db.ShoppingListItems.CountAsync(i => i.UserId == AdminId, Token)).ShouldBe(0);
        (await db.ShoppingListItems.CountAsync(i => i.UserId == UserId, Token)).ShouldBe(0);
        (await db.ShoppingListItemSources.CountAsync(s => s.UserId == AdminId || s.UserId == UserId, Token)).ShouldBe(0);
        (await db.ShoppingListItems.CountAsync(i => i.UserId == otherId, Token)).ShouldBe(1);
        (await db.ShoppingListRecipes.CountAsync(r => r.UserId == AdminId || r.UserId == UserId, Token)).ShouldBe(0);
        // The other account's row is not cleared by the seeder; it goes with the replaced seeded recipe (cascade), like its source lines.
    }

    [Fact]
    public async Task APlainRerun_KeepsTheLists_AndTheirSources()
    {
        await SeedAsync(reset: false);
        await FillListsAsync();

        await SeedAsync(reset: false);

        await using var db = database.CreateDbContext();
        (await db.ShoppingListItems.CountAsync(Token)).ShouldBe(3);
        (await db.ShoppingListItemSources.CountAsync(Token)).ShouldBe(3);
        (await db.ShoppingListRecipes.CountAsync(Token)).ShouldBe(3);
    }

    [Fact]
    public async Task Reset_WithNoLists_Works_AndSeedsTheAccountsAndRecipes()
    {
        var result = await E2eSeeder.RunAsync(new SeedOptions(database.ConnectionString, Reset: true), TextWriter.Null, Token);

        result.RecipesInserted.ShouldBeGreaterThan(0);
        await using var db = database.CreateDbContext();
        (await db.Users.CountAsync(u => u.Id == AdminId || u.Id == UserId, Token)).ShouldBe(2);
        (await db.ShoppingListItems.CountAsync(Token)).ShouldBe(0);
    }

    [Fact]
    public async Task Reset_Twice_IsStable()
    {
        await SeedAsync(reset: false);
        await FillListsAsync();
        await SeedAsync(reset: true);

        var second = await E2eSeeder.RunAsync(new SeedOptions(database.ConnectionString, Reset: true), TextWriter.Null, Token);

        second.ProductsInserted.ShouldBe(0);
        await using var db = database.CreateDbContext();
        (await db.ShoppingListItems.CountAsync(i => i.UserId == AdminId || i.UserId == UserId, Token)).ShouldBe(0);
    }
}

using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Kitchen;

/// <summary>
/// The kitchen tables under the database itself: the one-target check constraints (zero targets, two targets, a kind that
/// does not match its column), the cascades (a cookbook's entries; a user's whole kitchen), and the content eraser, which
/// removes a recipe that sits in another user's menu, cookbook and plan without a foreign-key error.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class KitchenSchemaTests(SqlServerFixture database) : KitchenApiTestBase(database)
{
    /// <summary>Runs a parameterised statement as the administrator; returns the SQL error message, or null when it succeeded.</summary>
    private async Task<string?> ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(Database.ConnectionString);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        try
        {
            await command.ExecuteNonQueryAsync(Token);
            return null;
        }
        catch (SqlException ex)
        {
            return ex.Message;
        }
    }

    public static TheoryData<string, bool, bool> BadCookbookTargets => new()
    {
        { "Recipe", false, false },   // zero targets
        { "Recipe", true, true },     // two targets
        { "KitchenMenu", true, false }, // the kind names the menu column, which is empty
        { "SavedMenu", true, false },   // the kind names the saved-menu column, which is empty
    };

    [Theory]
    [MemberData(nameof(BadCookbookTargets))]
    public async Task ACookbookEntry_WithAWrongTargetShape_IsRejectedByTheCheckConstraint(string kind, bool recipe, bool customMenu)
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var menu = await CreateMenuIdAsync(session.AccessToken, "Target", (ShoppingSeed.Soup, "main"));
        var book = (await CreateCookbookOkAsync(session.AccessToken, "Shape")).GetProperty("id").GetGuid();

        var error = await ExecuteAsync(
            """
            INSERT INTO CookbookEntries (CookbookId, Position, UserId, Kind, RecipeId, SavedMenuId, KitchenMenuId)
            VALUES (@book, 9, @user, @kind, @recipe, NULL, @menu);
            """,
            ("@book", book),
            ("@user", user.Id),
            ("@kind", kind),
            ("@recipe", recipe ? ShoppingSeed.Soup : null),
            ("@menu", customMenu ? menu : null));

        error.ShouldNotBeNull("the check constraint must refuse the row");
        error.ShouldContain("CK_CookbookEntries_OneTarget");
    }

    [Theory]
    [MemberData(nameof(BadCookbookTargets))]
    public async Task AMealPlanEntry_WithAWrongTargetShape_IsRejectedByTheCheckConstraint(string kind, bool recipe, bool customMenu)
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var menu = await CreateMenuIdAsync(session.AccessToken, "Target", (ShoppingSeed.Soup, "main"));

        var error = await ExecuteAsync(
            """
            INSERT INTO MealPlanEntries (Id, UserId, [Date], Slot, Position, Kind, RecipeId, SavedMenuId, KitchenMenuId, Servings, CreatedAt)
            VALUES (NEWID(), @user, '2026-11-16', 'Dinner', 0, @kind, @recipe, NULL, @menu, NULL, SYSUTCDATETIME());
            """,
            ("@user", user.Id),
            ("@kind", kind),
            ("@recipe", recipe ? ShoppingSeed.Soup : null),
            ("@menu", customMenu ? menu : null));

        error.ShouldNotBeNull("the check constraint must refuse the row");
        error.ShouldContain("CK_MealPlanEntries_OneTarget");
    }

    [Fact]
    public async Task DeletingACookbook_CascadesItsEntries_ButNotTheRecipes()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var book = (await CreateCookbookOkAsync(session.AccessToken, "Cascade", ("recipe", ShoppingSeed.Soup))).GetProperty("id").GetGuid();

        await using (var db = Database.CreateDbContext())
        {
            db.Cookbooks.Where(c => c.Id == book).ExecuteDelete();
        }

        await WithDbAsync(async db =>
        {
            (await db.CookbookEntries.CountAsync(e => e.CookbookId == book)).ShouldBe(0);
            (await db.Recipes.CountAsync(r => r.Id == ShoppingSeed.Soup)).ShouldBe(1);
            return 0;
        });
    }

    [Fact]
    public async Task DeletingAUser_CascadesEveryKitchenRow()
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(session.AccessToken, ShoppingSeed.Soup);
        var menu = await CreateMenuIdAsync(session.AccessToken, "Mine", (ShoppingSeed.Soup, "main"));
        await CreateCookbookOkAsync(session.AccessToken, "Mine", ("customMenu", menu));
        await AddEntryOkAsync(session.AccessToken, Today(App), "dinner", "customMenu", menu);

        await using (var db = Database.CreateDbContext())
        {
            db.Users.Where(u => u.Id == user.Id).ExecuteDelete();
        }

        await WithDbAsync(async db =>
        {
            (await db.KitchenMenus.CountAsync(m => m.UserId == user.Id)).ShouldBe(0);
            (await db.Cookbooks.CountAsync(c => c.UserId == user.Id)).ShouldBe(0);
            (await db.MealPlanEntries.CountAsync(e => e.UserId == user.Id, Token)).ShouldBe(0);
            return 0;
        });
    }

    [Fact]
    public async Task Erasing_AnAuthor_WhoseRecipeIsInAnotherUsersKitchen_RemovesItWithoutAForeignKeyError()
    {
        await StartSeededAsync();
        var (author, _) = await SignedInAsync(RoleLevel.User);
        await WithDbAsync(async db =>
        {
            var recipe = await db.Recipes.SingleAsync(r => r.Id == ShoppingSeed.Pasta);
            recipe.AuthorId = author.Id;
            recipe.Visibility = Visibility.Private;
            await db.SaveChangesAsync(Token);
            return 0;
        });

        var (_, owner) = await SignedInAsync(RoleLevel.Pro);
        await SaveRecipesAsync(owner.AccessToken, ShoppingSeed.Pasta, ShoppingSeed.Soup);
        var menu = await CreateMenuIdAsync(
            owner.AccessToken,
            "Mixed",
            (ShoppingSeed.Pasta, "main"),
            (ShoppingSeed.Soup, "starter"));
        await CreateCookbookOkAsync(owner.AccessToken, "Shelf", ("recipe", ShoppingSeed.Pasta));
        var today = Today(App);
        await AddEntryOkAsync(owner.AccessToken, today, "dinner", "recipe", ShoppingSeed.Pasta);

        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var eraser = scope.ServiceProvider.GetRequiredService<IUserContentEraser>();
            await eraser.EraseUserContentAsync(author.Id, Token);
        }

        var menuRead = await TestApp.JsonAsync(await App.GetAsync($"{MenusUrl}/{menu}", owner.AccessToken));
        menuRead.GetProperty("items").GetArrayLength().ShouldBe(1, "only the recipe that still exists stays in the menu");
        var plan = await PlanAsync(owner.AccessToken, today, today);
        plan.GetProperty("entries").GetArrayLength().ShouldBe(0);
        var shelves = await TestApp.JsonAsync(await App.GetAsync(CookbooksUrl, owner.AccessToken));
        shelves.GetProperty("cookbooks")[0].GetProperty("entryCount").GetInt32().ShouldBe(0);
    }
}

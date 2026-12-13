using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Kitchen;

/// <summary>
/// "Add to cookbook" on the recipe page (<c>POST /me/cookbooks/recipe-entries</c>): an existing cookbook (200, the entry
/// appended last) or a new one made inline (201 + Location), the recipe saved first when it is not saved yet, and every
/// refusal (Free 403, someone else's or hidden cookbook 404, unknown recipe 404, the cookbook cap and the saved-recipe cap
/// 409 with nothing written, a full cookbook 400) checked before any write.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class AddToCookbookApiTests(SqlServerFixture database) : KitchenApiTestBase(database)
{
    private const string AddUrl = "/api/v1/me/cookbooks/recipe-entries";

    private Task<HttpResponseMessage> AddToAsync(string bearer, Guid recipe, Guid cookbook) =>
        App.PostAsync(AddUrl, new { recipeId = recipe, cookbookId = cookbook }, bearer);

    private Task<HttpResponseMessage> AddToNewAsync(string bearer, Guid recipe, string name, string? description = null) =>
        App.PostAsync(AddUrl, new { recipeId = recipe, newCookbook = new { name, description } }, bearer);

    private async Task<JsonElement> OkAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using (response)
        {
            response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync(Token));
            return await TestApp.JsonAsync(response);
        }
    }

    private async Task<int> SavedCountAsync(string bearer) =>
        (await TestApp.JsonAsync(await App.GetAsync(DashboardUrl, bearer))).GetProperty("savedRecipeCount").GetInt32();

    private async Task<int> CookbookCountAsync(Guid user) =>
        await WithDbAsync(db => db.Cookbooks.CountAsync(c => c.UserId == user, Token));

    private async Task<Guid[]> EntryRecipesAsync(string bearer, Guid cookbook)
    {
        var book = await TestApp.JsonAsync(await App.GetAsync($"{CookbooksUrl}/{cookbook}", bearer));
        return [.. book.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("recipe").GetProperty("recipeId").GetGuid())];
    }

    // ---------------------------------------------------------------- success

    [Fact]
    public async Task AnUnsavedRecipe_IsSavedAndAppendedLast_ToAnExistingCookbook_200()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        await SaveRecipesAsync(token, ShoppingSeed.Soup);
        var book = (await CreateCookbookOkAsync(token, "Weeknights", ("recipe", ShoppingSeed.Soup))).GetProperty("id").GetGuid();

        var answer = await OkAsync(await AddToAsync(token, ShoppingSeed.Pasta, book));

        answer.GetProperty("cookbookId").GetGuid().ShouldBe(book);
        answer.GetProperty("cookbookName").GetString().ShouldBe("Weeknights");
        answer.GetProperty("alreadyInCookbook").GetBoolean().ShouldBeFalse();
        answer.GetProperty("savedNow").GetBoolean().ShouldBeTrue();
        (await EntryRecipesAsync(token, book)).ShouldBe([ShoppingSeed.Soup, ShoppingSeed.Pasta]);
        (await SavedCountAsync(token)).ShouldBe(2);
    }

    [Fact]
    public async Task ASavedRecipe_AddedToACookbook_IsNotSavedAgain_SavedNowFalse()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        await SaveRecipesAsync(token, ShoppingSeed.Soup);
        var book = (await CreateCookbookOkAsync(token, "Empty")).GetProperty("id").GetGuid();

        var answer = await OkAsync(await AddToAsync(token, ShoppingSeed.Soup, book));

        answer.GetProperty("savedNow").GetBoolean().ShouldBeFalse();
        answer.GetProperty("alreadyInCookbook").GetBoolean().ShouldBeFalse();
        (await EntryRecipesAsync(token, book)).ShouldBe([ShoppingSeed.Soup]);
    }

    [Fact]
    public async Task ARecipeAlreadyInTheCookbook_Is200_AlreadyInCookbook_AndNothingIsSaved()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        await SaveRecipesAsync(token, ShoppingSeed.Soup);
        var book = (await CreateCookbookOkAsync(token, "Has it", ("recipe", ShoppingSeed.Soup))).GetProperty("id").GetGuid();
        // The recipe leaves My Kitchen (an unsave), yet stays in the cookbook: asking again must not save it.
        using (var unsave = await App.SendAsync(HttpMethod.Delete, $"/api/v1/me/saved-recipes/{ShoppingSeed.Soup}", bearer: token))
        {
            unsave.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var answer = await OkAsync(await AddToAsync(token, ShoppingSeed.Soup, book));

        answer.GetProperty("alreadyInCookbook").GetBoolean().ShouldBeTrue();
        answer.GetProperty("savedNow").GetBoolean().ShouldBeFalse();
        (await EntryRecipesAsync(token, book)).ShouldBe([ShoppingSeed.Soup]);
        (await SavedCountAsync(token)).ShouldBe(0, "an already-in-cookbook answer saves nothing, even for an unsaved recipe");
    }

    [Fact]
    public async Task ANewCookbook_IsCreatedInline_201_WithALocation_AndTheRecipeSaved()
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;

        using var response = await AddToNewAsync(token, ShoppingSeed.Stew, "  Sunday  ", "Slow food");

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        var answer = await TestApp.JsonAsync(response);
        var id = answer.GetProperty("cookbookId").GetGuid();
        answer.GetProperty("cookbookName").GetString().ShouldBe("Sunday");
        answer.GetProperty("savedNow").GetBoolean().ShouldBeTrue();
        answer.GetProperty("alreadyInCookbook").GetBoolean().ShouldBeFalse();
        response.Headers.Location.ShouldNotBeNull().ToString().ShouldContain(id.ToString());
        (await CookbookCountAsync(user.Id)).ShouldBe(1);
        (await EntryRecipesAsync(token, id)).ShouldBe([ShoppingSeed.Stew]);
        (await SavedCountAsync(token)).ShouldBe(1);
    }

    // ---------------------------------------------------------------- refusals

    [Fact]
    public async Task AFreeAccount_IsRefused_403_FeatureRequiresPro_AndNothingIsSaved()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);

        using var response = await AddToNewAsync(session.AccessToken, ShoppingSeed.Soup, "Shelf");

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("feature-requires-pro");
        (await SavedCountAsync(session.AccessToken)).ShouldBe(0);
    }

    [Fact]
    public async Task AGuest_IsRefused_401()
    {
        await StartSeededAsync();

        using var response = await App.PostAsync(AddUrl, new { recipeId = ShoppingSeed.Soup, newCookbook = new { name = "X" } });

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AnotherUsersCookbook_IsNotFound_AndTheRecipeIsNotSaved()
    {
        await StartSeededAsync();
        var (_, owner) = await SignedInAsync(RoleLevel.Pro);
        var (_, me) = await SignedInAsync(RoleLevel.Pro);
        var theirs = (await CreateCookbookOkAsync(owner.AccessToken, "Theirs")).GetProperty("id").GetGuid();

        using var response = await AddToAsync(me.AccessToken, ShoppingSeed.Soup, theirs);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        (await SavedCountAsync(me.AccessToken)).ShouldBe(0);
        (await EntryRecipesAsync(owner.AccessToken, theirs)).ShouldBeEmpty();
    }

    [Fact]
    public async Task AHiddenCookbook_IsNotFound()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var book = (await CreateCookbookOkAsync(session.AccessToken, "Hidden")).GetProperty("id").GetGuid();
        await WithDbAsync(db => db.Cookbooks.Where(c => c.Id == book)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.HiddenAt, DateTime.UtcNow).SetProperty(c => c.HiddenFromPlan, Roles.Premium), Token));

        using var response = await AddToAsync(session.AccessToken, ShoppingSeed.Soup, book);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task AnUnknownRecipe_IsNotFound_AndNoCookbookIsCreated()
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Pro);

        using var response = await AddToNewAsync(session.AccessToken, Guid.NewGuid(), "Ghost");

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        (await CookbookCountAsync(user.Id)).ShouldBe(0);
    }

    [Fact]
    public async Task AtTheCookbookCap_ANewCookbook_Is409_CookbookKind_AndNothingIsWritten()
    {
        await StartSeededAsync(SmallProCaps.Settings);
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        var first = (await CreateCookbookOkAsync(token, "One")).GetProperty("id").GetGuid();
        await CreateCookbookOkAsync(token, "Two");

        using var response = await AddToNewAsync(token, ShoppingSeed.Soup, "Three");

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("saved-limit-reached");
        problem.GetProperty("kind").GetString().ShouldBe("cookbook");
        problem.GetProperty("limit").GetInt32().ShouldBe(2);
        (await SavedCountAsync(token)).ShouldBe(0, "the recipe is not saved when the cookbook cannot be made");

        // An existing cookbook still takes the recipe at the cap.
        (await OkAsync(await AddToAsync(token, ShoppingSeed.Soup, first))).GetProperty("savedNow").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task AtTheSaveCap_AnUnsavedRecipe_Is409_RecipeKind_NoCookbookAndNoEntry()
    {
        await StartSeededAsync(SmallProCaps.Settings);
        var (user, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        await SaveRecipesAsync(token, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake);
        var book = (await CreateCookbookOkAsync(token, "Existing")).GetProperty("id").GetGuid();

        using var toNew = await AddToNewAsync(token, ShoppingSeed.Stew, "Fresh");
        var problem = await toNew.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("saved-limit-reached");
        problem.GetProperty("kind").GetString().ShouldBe("recipe");
        problem.GetProperty("limit").GetInt32().ShouldBe(3);
        (await CookbookCountAsync(user.Id)).ShouldBe(1, "no cookbook was created");

        using var toExisting = await AddToAsync(token, ShoppingSeed.Stew, book);
        (await toExisting.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("kind").GetString().ShouldBe("recipe");
        (await EntryRecipesAsync(token, book)).ShouldBeEmpty("no entry was written");
        (await SavedCountAsync(token)).ShouldBe(3);
    }

    [Fact]
    public async Task AtTheSaveCap_AnAlreadySavedRecipe_Succeeds()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        await SaveRecipesAsync(token, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake);

        using var response = await AddToNewAsync(token, ShoppingSeed.Soup, "Soups");

        var answer = await OkAsync(response, HttpStatusCode.Created);
        answer.GetProperty("savedNow").GetBoolean().ShouldBeFalse();
        (await SavedCountAsync(token)).ShouldBe(3);
    }

    [Fact]
    public async Task MyOwnRecipe_IsNeverSaved_AndIsNotCapped()
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        await SaveRecipesAsync(token, ShoppingSeed.Soup, ShoppingSeed.Pasta, ShoppingSeed.Cake);
        var own = await AddOwnRecipeAsync(user.Id, "my-own-pie", Visibility.Private);

        using var response = await AddToNewAsync(token, own, "Mine");

        var answer = await OkAsync(response, HttpStatusCode.Created);
        answer.GetProperty("savedNow").GetBoolean().ShouldBeFalse();
        (await SavedCountAsync(token)).ShouldBe(3, "an own recipe does not count toward the save cap");
        (await WithDbAsync(db => db.SavedRecipes.CountAsync(s => s.UserId == user.Id && s.RecipeId == own, Token))).ShouldBe(0);
    }

    [Fact]
    public async Task AHiddenSave_IsMadeVisible_AndCounted()
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        await SaveRecipesAsync(token, ShoppingSeed.Soup);
        await WithDbAsync(async db =>
        {
            db.SavedRecipes.Add(new SavedRecipe
            {
                UserId = user.Id,
                RecipeId = ShoppingSeed.Pasta,
                SavedAt = DateTime.UtcNow.AddDays(-1),
                HiddenAt = DateTime.UtcNow,
                HiddenFromPlan = Roles.Premium,
            });
            await db.SaveChangesAsync(Token);
            return 0;
        });
        (await SavedCountAsync(token)).ShouldBe(1, "the hidden save is not counted");

        using var response = await AddToNewAsync(token, ShoppingSeed.Pasta, "Back again");

        var answer = await OkAsync(response, HttpStatusCode.Created);
        answer.GetProperty("savedNow").GetBoolean().ShouldBeTrue();
        (await SavedCountAsync(token)).ShouldBe(2);
        (await WithDbAsync(db => db.SavedRecipes.SingleAsync(s => s.UserId == user.Id && s.RecipeId == ShoppingSeed.Pasta, Token))).HiddenAt.ShouldBeNull();
    }

    [Fact]
    public async Task ACookbookWithTwoHundredEntries_Is400_OnCookbookId()
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Pro);
        var token = session.AccessToken;
        await SaveRecipesAsync(token, ShoppingSeed.Soup);
        var book = (await CreateCookbookOkAsync(token, "Full")).GetProperty("id").GetGuid();
        await WithDbAsync(async db =>
        {
            for (var i = 0; i < 200; i++)
            {
                db.CookbookEntries.Add(new CookbookEntry
                {
                    CookbookId = book,
                    Position = i,
                    UserId = user.Id,
                    Kind = KitchenItemKind.Recipe,
                    RecipeId = ShoppingSeed.Soup,
                });
            }

            await db.SaveChangesAsync(Token);
            return 0;
        });

        using var response = await AddToAsync(token, ShoppingSeed.Pasta, book);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain(n => n.Equals("cookbookId", StringComparison.OrdinalIgnoreCase));
        (await SavedCountAsync(token)).ShouldBe(1, "nothing was saved");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task NeitherOrBothOfCookbookAndNewCookbook_IsA400(int mode)
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var book = (await CreateCookbookOkAsync(session.AccessToken, "One")).GetProperty("id").GetGuid();
        object body = mode == 0
            ? new { recipeId = ShoppingSeed.Soup }
            : new { recipeId = ShoppingSeed.Soup, cookbookId = book, newCookbook = new { name = "Also" } };

        using var response = await App.PostAsync(AddUrl, body, session.AccessToken);

        (await response.ShouldBeValidationProblemAsync()).ShouldNotBeEmpty();
    }
}

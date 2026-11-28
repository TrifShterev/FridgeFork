using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.ShoppingList;

/// <summary>
/// The list in each language, and what happens to a source when its recipe is hidden, soft-deleted or hard-deleted
/// after the product was added (names, titles and slugs come live from the catalogue index).
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class ShoppingListLanguageAndLifecycleTests(SqlServerFixture database) : ShoppingListTestBase(database)
{
    private string _token = null!;

    private async Task StartAsUserAsync()
    {
        await StartShoppingAsync();
        _token = (await SignInAsync()).AccessToken;
    }

    // ---------------------------------------------------------------- language

    [Theory]
    [InlineData("en", "Tomato", "Tomato soup", "Creamy pasta")]
    [InlineData("fi", "Tomaatti", "Tomaattikeitto", "Kermapasta")]
    [InlineData("bg", "Домат", "Доматена супа", "Кремообразна паста")]
    public async Task TheLangQuery_DecidesTheNamesAndTheTitles(string lang, string tomato, string soup, string pasta)
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.Soup, ShoppingSeed.Pasta], ShoppingSeed.Tomato);

        var item = ItemOf(await ListAsync(_token, lang), ShoppingSeed.Tomato);

        item.GetProperty("name").GetString().ShouldBe(tomato);
        SourceTitles(item).ShouldBe([soup, pasta], ignoreOrder: true);
    }

    [Theory]
    [InlineData("en", new[] { "Creamy pasta", "Tomato soup", "Tomato stew" })]
    [InlineData("fi", new[] { "Kermapasta", "Tomaattikeitto", "Tomaattipata" })]
    public async Task SourcesAreOrderedByTitleInTheRequestLanguage(string lang, string[] expected)
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.Stew, ShoppingSeed.Soup, ShoppingSeed.Pasta], ShoppingSeed.Tomato);

        SourceTitles(ItemOf(await ListAsync(_token, lang), ShoppingSeed.Tomato)).ShouldBe(expected);
    }

    [Fact]
    public async Task AcceptLanguage_Fi_IsUsedWhenThereIsNoLangQuery()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [], ShoppingSeed.Milk);

        using var response = await App.GetAsync(ListUrl, _token, new Dictionary<string, string> { ["Accept-Language"] = "fi" });

        ItemOf(await TestApp.JsonAsync(response), ShoppingSeed.Milk).GetProperty("name").GetString().ShouldBe("Maito");
    }

    [Fact]
    public async Task TheLangQuery_WinsOverAcceptLanguage()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [], ShoppingSeed.Milk);

        using var response = await App.GetAsync($"{ListUrl}?lang=bg", _token, new Dictionary<string, string> { ["Accept-Language"] = "fi" });

        ItemOf(await TestApp.JsonAsync(response), ShoppingSeed.Milk).GetProperty("name").GetString().ShouldBe("Мляко");
    }

    [Fact]
    public async Task AProductNameThatIsNotYetReviewedInTheLanguage_ShowsTheBulgarianName()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [], ShoppingSeed.Sugar);

        // The English name of sugar is an unreviewed draft (AGENTS.md rule 7): it must not be shown.
        ItemOf(await ListAsync(_token, "en"), ShoppingSeed.Sugar).GetProperty("name").GetString().ShouldBe("Захар");
        ItemOf(await ListAsync(_token, "fi"), ShoppingSeed.Sugar).GetProperty("name").GetString().ShouldBe("Sokeri");
    }

    [Fact]
    public async Task TheAmountsDoNotDependOnTheLanguage()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.Soup, ShoppingSeed.Pasta], ShoppingSeed.Tomato);

        foreach (var lang in new[] { "bg", "en", "fi" })
        {
            TotalOf(ItemOf(await ListAsync(_token, lang), ShoppingSeed.Tomato)).ShouldBe("350 gram", lang);
        }
    }

    // ---------------------------------------------------------------- a recipe that is not listed any more

    private async Task AssertSourceNoLongerListedAsync(Guid recipeId)
    {
        var tomato = ItemOf(await ListAsync(_token), ShoppingSeed.Tomato);

        var gone = tomato.GetProperty("sources").EnumerateArray().Single(s => s.GetProperty("recipeId").GetGuid() == recipeId);
        gone.GetProperty("slug").ValueKind.ShouldBe(JsonValueKind.Null);
        gone.GetProperty("title").ValueKind.ShouldBe(JsonValueKind.Null);
        Amount(gone.GetProperty("quantities").EnumerateArray().Single()).ShouldBe("100 gram", "the copied amount survives");
    }

    [Fact]
    public async Task ARecipeThatWasHiddenSinceTheAdd_KeepsItsSource_WithoutSlugAndTitle_AndSortsLast()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.HideMe, ShoppingSeed.Soup, ShoppingSeed.Pasta], ShoppingSeed.Tomato);
        await WithDbAsync(async db =>
        {
            await db.RecipeTranslations
                .Where(t => t.RecipeId == ShoppingSeed.HideMe && t.Lang == Language.En)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TranslationStatus.Draft), Token);
        });
        await ReloadIndexAsync();

        await AssertSourceNoLongerListedAsync(ShoppingSeed.HideMe);

        var tomato = ItemOf(await ListAsync(_token), ShoppingSeed.Tomato);
        SourceTitles(tomato).ShouldBe(["Creamy pasta", "Tomato soup", null]);
        TotalOf(tomato).ShouldBe("450 gram", "the hidden recipe's amount still counts");
    }

    [Fact]
    public async Task ARecipeThatTurnedPrivate_IsNoLongerListed_Too()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.HideMe], ShoppingSeed.Tomato);
        await WithDbAsync(async db =>
        {
            await db.Recipes
                .Where(r => r.Id == ShoppingSeed.HideMe)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Visibility, FridgeFork.Domain.Recipes.Visibility.Private), Token);
        });
        await ReloadIndexAsync();

        await AssertSourceNoLongerListedAsync(ShoppingSeed.HideMe);
    }

    [Fact]
    public async Task ASoftDeletedRecipe_KeepsItsSource_WithoutSlugAndTitle()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.DeleteMe, ShoppingSeed.Soup], ShoppingSeed.Tomato);
        await WithDbAsync(async db =>
        {
            await db.Recipes
                .Where(r => r.Id == ShoppingSeed.DeleteMe)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.DeletedAt, DateTime.UtcNow), Token);
        });
        await ReloadIndexAsync();

        await AssertSourceNoLongerListedAsync(ShoppingSeed.DeleteMe);
        SourceTitles(ItemOf(await ListAsync(_token), ShoppingSeed.Tomato)).ShouldBe(["Tomato soup", null]);
    }

    [Fact]
    public async Task ASoftDeletedRecipe_CanNoLongerBeAddedFrom()
    {
        await StartAsUserAsync();
        await WithDbAsync(async db =>
        {
            await db.Recipes
                .Where(r => r.Id == ShoppingSeed.DeleteMe)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.DeletedAt, DateTime.UtcNow), Token);
        });
        await ReloadIndexAsync();

        using var response = await AddAsync(_token, [ShoppingSeed.DeleteMe], ShoppingSeed.Tomato);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task ASoftDeletedRecipe_IsInvisibleToTheDatabaseReaderToo_EvenWhenTheIndexIsStale()
    {
        await StartAsUserAsync();
        // The index still lists the recipe (no reload), but its lines are gone from the reader: a 400, never a source.
        await WithDbAsync(async db =>
        {
            await db.Recipes
                .Where(r => r.Id == ShoppingSeed.DeleteMe)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.DeletedAt, DateTime.UtcNow), Token);
        });

        using var response = await AddAsync(_token, [ShoppingSeed.DeleteMe], ShoppingSeed.Tomato);

        (await response.ShouldBeValidationProblemAsync()).ShouldBe(["productIds[0]"]);
        (await ListAsync(_token)).GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task AHardDeletedRecipe_CascadesItsSourceAway_AndTheItemStays()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.PurgeMe, ShoppingSeed.Soup], ShoppingSeed.Tomato);
        await AddOkAsync(_token, [ShoppingSeed.PurgeMe], ShoppingSeed.Tomato);

        await WithDbAsync(async db => await db.Recipes.Where(r => r.Id == ShoppingSeed.PurgeMe).ExecuteDeleteAsync(Token));
        await ReloadIndexAsync();

        (await WithDbAsync(db => Task.FromResult(db.ShoppingListItemSources.Count(s => s.RecipeId == ShoppingSeed.PurgeMe)))).ShouldBe(0);
        var tomato = ItemOf(await ListAsync(_token), ShoppingSeed.Tomato);
        SourceRecipeIds(tomato).ShouldBe([ShoppingSeed.Soup]);
        TotalOf(tomato).ShouldBe("200 gram");
    }

    [Fact]
    public async Task AnItemWhoseOnlyRecipeWasHardDeleted_StaysAsAnItemWithoutSourcesOrTotal()
    {
        await StartAsUserAsync();
        await AddOkAsync(_token, [ShoppingSeed.PurgeMe], ShoppingSeed.Tomato);

        await WithDbAsync(async db => await db.Recipes.Where(r => r.Id == ShoppingSeed.PurgeMe).ExecuteDeleteAsync(Token));
        await ReloadIndexAsync();

        var list = await ListAsync(_token);
        list.GetProperty("totalCount").GetInt32().ShouldBe(1);
        var tomato = ItemOf(list, ShoppingSeed.Tomato);
        tomato.GetProperty("sources").GetArrayLength().ShouldBe(0);
        tomato.GetProperty("isManual").GetBoolean().ShouldBeFalse();
        tomato.GetProperty("total").ValueKind.ShouldBe(JsonValueKind.Null);
        // It can still be ticked off and removed.
        (await CheckAsync(_token, ShoppingSeed.Tomato, true)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await RemoveAsync(_token, ShoppingSeed.Tomato)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    // ---------------------------------------------------------------- the account goes away

    [Fact]
    public async Task DeletingTheAccount_TakesTheListAndItsSourcesWithIt()
    {
        await StartShoppingAsync();
        var user = await App.CreateUserAsync();
        var token = (await App.LoginAsync(user)).AccessToken;
        var other = (await SignInAsync()).AccessToken;
        await AddOkAsync(token, [ShoppingSeed.Soup], ShoppingSeed.Tomato, ShoppingSeed.Salt);
        await AddOkAsync(other, [ShoppingSeed.Soup], ShoppingSeed.Tomato);

        await WithDbAsync(async db => await db.Users.Where(u => u.Id == user.Id).ExecuteDeleteAsync(Token));

        (await WithDbAsync(db => Task.FromResult(db.ShoppingListItems.Count(i => i.UserId == user.Id)))).ShouldBe(0);
        (await WithDbAsync(db => Task.FromResult(db.ShoppingListItemSources.Count(i => i.UserId == user.Id)))).ShouldBe(0);
        ProductIdsOf(await ListAsync(other)).ShouldBe([ShoppingSeed.Tomato], "another user's list is untouched");
    }
}

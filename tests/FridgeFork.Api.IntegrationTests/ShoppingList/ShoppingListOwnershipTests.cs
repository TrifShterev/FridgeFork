using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.ShoppingList;

/// <summary>
/// AGENTS.md rule 5: ids in URLs and bodies are never trusted. User B can neither see nor change user A's list,
/// whatever product ids B names.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class ShoppingListOwnershipTests(SqlServerFixture database) : ShoppingListTestBase(database)
{
    private ApiSession _a = null!;
    private ApiSession _b = null!;

    /// <summary>A has tomato, salt (from the soup) and sugar (by hand); tomato is checked. B has an empty list.</summary>
    private async Task StartWithListOfAAsync()
    {
        await StartShoppingAsync();
        _a = await SignInAsync();
        _b = await SignInAsync();
        await AddOkAsync(_a.AccessToken, [ShoppingSeed.Soup], ShoppingSeed.Tomato, ShoppingSeed.Salt);
        await AddOkAsync(_a.AccessToken, [], ShoppingSeed.Sugar);
        using var check = await CheckAsync(_a.AccessToken, ShoppingSeed.Tomato, true);
        check.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    private async Task AssertAIntactAsync()
    {
        var list = await ListAsync(_a.AccessToken);

        list.GetProperty("totalCount").GetInt32().ShouldBe(3);
        ProductIdsOf(list).ShouldBe([ShoppingSeed.Tomato, ShoppingSeed.Salt, ShoppingSeed.Sugar], ignoreOrder: true);
        ItemOf(list, ShoppingSeed.Tomato).GetProperty("isChecked").GetBoolean().ShouldBeTrue();
        ItemOf(list, ShoppingSeed.Salt).GetProperty("isChecked").GetBoolean().ShouldBeFalse();
        SourceRecipeIds(ItemOf(list, ShoppingSeed.Tomato)).ShouldBe([ShoppingSeed.Soup]);
        (await WithDbAsync(db => Task.FromResult(db.ShoppingListItemSources.Count(s => s.UserId == _a.UserId)))).ShouldBe(2);
    }

    [Fact]
    public async Task B_NeverSees_AsList()
    {
        await StartWithListOfAAsync();

        var listOfB = await ListAsync(_b.AccessToken);

        listOfB.GetProperty("items").GetArrayLength().ShouldBe(0);
        listOfB.GetProperty("totalCount").GetInt32().ShouldBe(0);
        listOfB.GetProperty("checkedCount").GetInt32().ShouldBe(0);
        await AssertAIntactAsync();
    }

    [Fact]
    public async Task BsCheck_OnAsItem_Is404_AndAsItemIsUntouched()
    {
        await StartWithListOfAAsync();

        using var response = await CheckAsync(_b.AccessToken, ShoppingSeed.Salt, true);
        using var uncheck = await CheckAsync(_b.AccessToken, ShoppingSeed.Tomato, false);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        uncheck.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await AssertAIntactAsync();
    }

    [Fact]
    public async Task BsDeleteOfAsItem_IsIdempotent204_AndAsItemStays()
    {
        await StartWithListOfAAsync();

        using var response = await RemoveAsync(_b.AccessToken, ShoppingSeed.Tomato);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await AssertAIntactAsync();
    }

    [Fact]
    public async Task BsRemoveMany_OfAsIds_RemovesNothing()
    {
        await StartWithListOfAAsync();

        using var response = await RemoveManyAsync(_b.AccessToken, ShoppingSeed.Tomato, ShoppingSeed.Salt, ShoppingSeed.Sugar);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(response)).GetProperty("removedCount").GetInt32().ShouldBe(0);
        await AssertAIntactAsync();
    }

    [Fact]
    public async Task BsDeleteList_NeverTouchesAsList()
    {
        await StartWithListOfAAsync();
        await AddOkAsync(_b.AccessToken, [], ShoppingSeed.Milk);

        using var response = await DeleteListAsync(_b.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ListAsync(_b.AccessToken)).GetProperty("totalCount").GetInt32().ShouldBe(0);
        await AssertAIntactAsync();
    }

    [Fact]
    public async Task BAddingTheSameProduct_GetsBsOwnItem_AndAsStaysAsItWas()
    {
        await StartWithListOfAAsync();

        var added = await AddOkAsync(_b.AccessToken, [ShoppingSeed.Pasta], ShoppingSeed.Tomato);

        // For B it is a brand-new item, not a merge into A's checked one.
        added.GetProperty("added").GetInt32().ShouldBe(1);
        added.GetProperty("updated").GetInt32().ShouldBe(0);
        var itemOfB = ItemOf(await ListAsync(_b.AccessToken), ShoppingSeed.Tomato);
        itemOfB.GetProperty("isChecked").GetBoolean().ShouldBeFalse();
        SourceRecipeIds(itemOfB).ShouldBe([ShoppingSeed.Pasta]);
        await AssertAIntactAsync();
    }

    [Fact]
    public async Task BsChecks_AndRemovals_OnBsOwnItem_NeverLeakToA()
    {
        await StartWithListOfAAsync();
        await AddOkAsync(_b.AccessToken, [ShoppingSeed.Soup], ShoppingSeed.Tomato, ShoppingSeed.Salt);

        using var check = await CheckAsync(_b.AccessToken, ShoppingSeed.Salt, true);
        using var remove = await RemoveAsync(_b.AccessToken, ShoppingSeed.Tomato);

        check.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        remove.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        ProductIdsOf(await ListAsync(_b.AccessToken)).ShouldBe([ShoppingSeed.Salt]);
        await AssertAIntactAsync();
    }

    [Fact]
    public async Task TheCapIsPerUser_AFullListOfAOnlyBlocksA()
    {
        await StartShoppingAsync(maxItems: 2);
        var a = await SignInAsync();
        var b = await SignInAsync();
        await AddOkAsync(a.AccessToken, [], ShoppingSeed.Tomato, ShoppingSeed.Salt);

        using var refused = await AddAsync(a.AccessToken, [], ShoppingSeed.Sugar);
        var added = await AddOkAsync(b.AccessToken, [], ShoppingSeed.Sugar, ShoppingSeed.Milk);

        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        added.GetProperty("totalCount").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task AnAdmin_SeesOnlyTheirOwnList_NotAnotherUsers()
    {
        await StartWithListOfAAsync();
        var admin = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));

        var listOfAdmin = await ListAsync(admin.AccessToken);
        using var check = await CheckAsync(admin.AccessToken, ShoppingSeed.Salt, true);

        listOfAdmin.GetProperty("totalCount").GetInt32().ShouldBe(0);
        check.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await AssertAIntactAsync();
    }
}

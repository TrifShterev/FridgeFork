using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.ShoppingList;

/// <summary>Check, remove one, remove many, delete the list: counts, idempotency, and what the database keeps.</summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class ShoppingListMutationTests(SqlServerFixture database) : ShoppingListTestBase(database)
{
    private string _token = null!;

    /// <summary>The list holds tomato and salt (from the soup), flour (from the pasta) and sugar (by hand).</summary>
    private async Task StartWithListAsync()
    {
        await StartShoppingAsync();
        _token = (await SignInAsync()).AccessToken;
        await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato, ShoppingSeed.Salt);
        await AddOkAsync(_token, [ShoppingSeed.Pasta], ShoppingSeed.Flour);
        await AddOkAsync(_token, [], ShoppingSeed.Sugar);
    }

    private async Task<(int Items, int Sources)> RowsAsync() =>
        (await WithDbAsync(db => Task.FromResult(db.ShoppingListItems.Count())),
         await WithDbAsync(db => Task.FromResult(db.ShoppingListItemSources.Count())));

    // ---------------------------------------------------------------- check

    [Fact]
    public async Task Check_TicksAndUnTicks_AndTheCountsFollow()
    {
        await StartWithListAsync();

        using var tick = await CheckAsync(_token, ShoppingSeed.Tomato, true);
        using var tickSugar = await CheckAsync(_token, ShoppingSeed.Sugar, true);
        var ticked = await ListAsync(_token);
        using var untick = await CheckAsync(_token, ShoppingSeed.Tomato, false);
        var unticked = await ListAsync(_token);

        tick.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        tickSugar.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        untick.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        ticked.GetProperty("checkedCount").GetInt32().ShouldBe(2);
        ticked.GetProperty("totalCount").GetInt32().ShouldBe(4);
        ItemOf(ticked, ShoppingSeed.Tomato).GetProperty("isChecked").GetBoolean().ShouldBeTrue();
        unticked.GetProperty("checkedCount").GetInt32().ShouldBe(1);
        ItemOf(unticked, ShoppingSeed.Tomato).GetProperty("isChecked").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Check_IsIdempotent_204EvenWhenTheValueIsAlreadyThere()
    {
        await StartWithListAsync();

        (await CheckAsync(_token, ShoppingSeed.Salt, true)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await CheckAsync(_token, ShoppingSeed.Salt, true)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await CheckAsync(_token, ShoppingSeed.Flour, false)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await ListAsync(_token)).GetProperty("checkedCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Check_OnAProductThatIsNotOnTheList_Is404Problem()
    {
        await StartWithListAsync();

        using var response = await CheckAsync(_token, ShoppingSeed.Milk, true);
        using var unknown = await CheckAsync(_token, Guid.NewGuid(), true);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Check_DoesNotTouchTheSourcesOrTheOrder()
    {
        await StartWithListAsync();
        var before = await ListAsync(_token);

        (await CheckAsync(_token, ShoppingSeed.Tomato, true)).Dispose();

        var after = await ListAsync(_token);
        ProductIdsOf(after).ShouldBe(ProductIdsOf(before));
        SourceRecipeIds(ItemOf(after, ShoppingSeed.Tomato)).ShouldBe(SourceRecipeIds(ItemOf(before, ShoppingSeed.Tomato)));
        TotalOf(ItemOf(after, ShoppingSeed.Tomato)).ShouldBe(TotalOf(ItemOf(before, ShoppingSeed.Tomato)));
    }

    // ---------------------------------------------------------------- remove one

    [Fact]
    public async Task Remove_DeletesTheItemAndItsSources_AndIsIdempotent()
    {
        await StartWithListAsync();

        using var first = await RemoveAsync(_token, ShoppingSeed.Tomato);
        using var second = await RemoveAsync(_token, ShoppingSeed.Tomato);
        using var neverThere = await RemoveAsync(_token, ShoppingSeed.Milk);

        first.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        second.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        neverThere.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        ProductIdsOf(await ListAsync(_token)).ShouldBe([ShoppingSeed.Salt, ShoppingSeed.Flour, ShoppingSeed.Sugar], ignoreOrder: true);
        // soup→tomato and soup→salt, pasta→flour were 3 source rows; tomato's is gone.
        (await RowsAsync()).ShouldBe((3, 2));
    }

    [Fact]
    public async Task AnItemCanBeAddedAgain_AfterItWasRemoved_AsABrandNewOne()
    {
        await StartWithListAsync();
        (await CheckAsync(_token, ShoppingSeed.Tomato, true)).Dispose();
        (await RemoveAsync(_token, ShoppingSeed.Tomato)).Dispose();

        var again = await AddOkAsync(_token, [ShoppingSeed.Pasta], ShoppingSeed.Tomato);

        again.GetProperty("added").GetInt32().ShouldBe(1);
        var tomato = ItemOf(await ListAsync(_token), ShoppingSeed.Tomato);
        tomato.GetProperty("isChecked").GetBoolean().ShouldBeFalse();
        SourceRecipeIds(tomato).ShouldBe([ShoppingSeed.Pasta], "the old sources went with the old item");
    }

    // ---------------------------------------------------------------- remove many

    [Fact]
    public async Task RemoveMany_RemovesExactlyTheGivenIds_AndCountsThem()
    {
        await StartWithListAsync();

        using var response = await RemoveManyAsync(_token, ShoppingSeed.Tomato, ShoppingSeed.Sugar);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(response)).GetProperty("removedCount").GetInt32().ShouldBe(2);
        ProductIdsOf(await ListAsync(_token)).ShouldBe([ShoppingSeed.Salt, ShoppingSeed.Flour], ignoreOrder: true);
        (await RowsAsync()).ShouldBe((2, 2));
    }

    [Fact]
    public async Task RemoveMany_IgnoresIdsThatAreNotOnTheList_AndCountsOnlyTheRemovedOnes()
    {
        await StartWithListAsync();

        using var response = await RemoveManyAsync(_token, ShoppingSeed.Salt, ShoppingSeed.Milk, Guid.NewGuid());

        (await TestApp.JsonAsync(response)).GetProperty("removedCount").GetInt32().ShouldBe(1);
        (await ListAsync(_token)).GetProperty("totalCount").GetInt32().ShouldBe(3);
    }

    [Fact]
    public async Task RemoveMany_RepeatedWithTheSameIds_RemovesZeroTheSecondTime()
    {
        await StartWithListAsync();
        (await RemoveManyAsync(_token, ShoppingSeed.Tomato, ShoppingSeed.Salt)).Dispose();

        using var again = await RemoveManyAsync(_token, ShoppingSeed.Tomato, ShoppingSeed.Salt);

        again.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(again)).GetProperty("removedCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task RemoveMany_OfTheCheckedItems_IsWhatClearBoughtDoes_UncheckedOnesStay()
    {
        await StartWithListAsync();
        (await CheckAsync(_token, ShoppingSeed.Tomato, true)).Dispose();
        (await CheckAsync(_token, ShoppingSeed.Flour, true)).Dispose();
        var list = await ListAsync(_token);
        var checkedIds = list.GetProperty("items").EnumerateArray()
            .Where(i => i.GetProperty("isChecked").GetBoolean())
            .Select(i => i.GetProperty("productId").GetGuid())
            .ToArray();

        using var response = await RemoveManyAsync(_token, checkedIds);

        (await TestApp.JsonAsync(response)).GetProperty("removedCount").GetInt32().ShouldBe(2);
        var left = await ListAsync(_token);
        ProductIdsOf(left).ShouldBe([ShoppingSeed.Salt, ShoppingSeed.Sugar], ignoreOrder: true);
        left.GetProperty("checkedCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task RemoveMany_OfTwoHundredIds_IsAccepted()
    {
        await StartWithListAsync();
        var ids = Enumerable.Range(1, 199).Select(_ => Guid.NewGuid()).Append(ShoppingSeed.Tomato).ToArray();
        ids.Length.ShouldBe(200);

        using var response = await RemoveManyAsync(_token, ids);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(response)).GetProperty("removedCount").GetInt32().ShouldBe(1);
    }

    // ---------------------------------------------------------------- delete the list

    [Fact]
    public async Task DeleteList_RemovesEveryItemAndSource_AndIsIdempotent()
    {
        await StartWithListAsync();

        using var first = await DeleteListAsync(_token);
        using var second = await DeleteListAsync(_token);

        first.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        second.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var list = await ListAsync(_token);
        list.GetProperty("items").GetArrayLength().ShouldBe(0);
        list.GetProperty("totalCount").GetInt32().ShouldBe(0);
        list.GetProperty("checkedCount").GetInt32().ShouldBe(0);
        (await RowsAsync()).ShouldBe((0, 0));
    }

    [Fact]
    public async Task DeleteList_OnAnEmptyList_Is204()
    {
        await StartShoppingAsync();
        var token = (await SignInAsync()).AccessToken;

        using var response = await DeleteListAsync(token);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task AnEmptyList_ReadsAsEmpty_WithTheCap()
    {
        await StartShoppingAsync();
        var token = (await SignInAsync()).AccessToken;

        var list = await ListAsync(token);

        list.GetProperty("items").GetArrayLength().ShouldBe(0);
        list.GetProperty("totalCount").GetInt32().ShouldBe(0);
        list.GetProperty("checkedCount").GetInt32().ShouldBe(0);
        list.GetProperty("limit").GetInt32().ShouldBe(200);
    }

    [Fact]
    public async Task AfterDeletingTheList_ItCanBeBuiltAgain()
    {
        await StartWithListAsync();
        (await DeleteListAsync(_token)).Dispose();

        var added = await AddOkAsync(_token, [ShoppingSeed.Soup], ShoppingSeed.Tomato);

        added.GetProperty("added").GetInt32().ShouldBe(1);
        added.GetProperty("totalCount").GetInt32().ShouldBe(1);
    }
}

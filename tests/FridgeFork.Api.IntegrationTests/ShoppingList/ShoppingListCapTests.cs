using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;

namespace FridgeFork.Api.IntegrationTests.ShoppingList;

/// <summary>
/// The per-user cap (<c>ShoppingList:MaxItems</c>, 3 here): over it is a 409 <c>shopping-list-full</c> that writes
/// nothing, merges into existing items are never refused, and concurrent adds cannot slip past it.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class ShoppingListCapTests(SqlServerFixture database) : ShoppingListTestBase(database)
{
    private const int Cap = 3;

    private async Task<string> StartCappedAsync()
    {
        await StartShoppingAsync(maxItems: Cap);
        return (await SignInAsync()).AccessToken;
    }

    private async Task<int> RowCountAsync() => await WithDbAsync(db => Task.FromResult(db.ShoppingListItems.Count()));

    [Fact]
    public async Task TheLimit_IsEchoedOnTheListAndOnEveryAdd()
    {
        var token = await StartCappedAsync();

        (await ListAsync(token)).GetProperty("limit").GetInt32().ShouldBe(Cap);
        (await AddOkAsync(token, [], ShoppingSeed.Tomato)).GetProperty("limit").GetInt32().ShouldBe(Cap);
    }

    [Fact]
    public async Task TheDefaultCap_Is200_WhenNothingIsConfigured()
    {
        await StartShoppingAsync();
        var token = (await SignInAsync()).AccessToken;

        (await ListAsync(token)).GetProperty("limit").GetInt32().ShouldBe(200);
    }

    [Fact]
    public async Task FillingTheListExactlyToTheCap_Succeeds()
    {
        var token = await StartCappedAsync();

        var added = await AddOkAsync(token, [], ShoppingSeed.Tomato, ShoppingSeed.Salt, ShoppingSeed.Sugar);

        added.GetProperty("added").GetInt32().ShouldBe(3);
        added.GetProperty("totalCount").GetInt32().ShouldBe(3);
    }

    [Fact]
    public async Task OneNewItemOverTheCap_Is409WithTheShoppingListFullCode_AndNothingIsWritten()
    {
        var token = await StartCappedAsync();
        await AddOkAsync(token, [], ShoppingSeed.Tomato, ShoppingSeed.Salt, ShoppingSeed.Sugar);

        using var response = await AddAsync(token, [], ShoppingSeed.Milk);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("shopping-list-full");
        ProductIdsOf(await ListAsync(token)).ShouldBe([ShoppingSeed.Tomato, ShoppingSeed.Salt, ShoppingSeed.Sugar], ignoreOrder: true);
        (await RowCountAsync()).ShouldBe(3);
    }

    [Fact]
    public async Task AnAddThatWouldOverflow_WritesNothingAtAll_NotEvenTheMergesOfItsOtherProducts()
    {
        var token = await StartCappedAsync();
        await AddOkAsync(token, [ShoppingSeed.Soup], ShoppingSeed.Tomato, ShoppingSeed.Salt);
        (await CheckAsync(token, ShoppingSeed.Tomato, true)).Dispose();

        // Tomato is on the list (a merge from the pasta), flour and milk are two new products: 2 + 2 > 3.
        using var response = await AddAsync(token, [ShoppingSeed.Pasta], ShoppingSeed.Tomato, ShoppingSeed.Flour, ShoppingSeed.Milk);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var list = await ListAsync(token);
        list.GetProperty("totalCount").GetInt32().ShouldBe(2);
        var tomato = ItemOf(list, ShoppingSeed.Tomato);
        tomato.GetProperty("isChecked").GetBoolean().ShouldBeTrue("the failed add must not un-check the item");
        SourceRecipeIds(tomato).ShouldBe([ShoppingSeed.Soup], "the failed add must not add the pasta as a source");
        (await WithDbAsync(db => Task.FromResult(db.ShoppingListItemSources.Count()))).ShouldBe(2);
    }

    [Fact]
    public async Task ReAddingWhatIsAlreadyThere_AtTheCap_IsNeverRefused()
    {
        var token = await StartCappedAsync();
        await AddOkAsync(token, [ShoppingSeed.Soup], ShoppingSeed.Tomato, ShoppingSeed.Salt);
        await AddOkAsync(token, [], ShoppingSeed.Sugar);

        var again = await AddOkAsync(token, [ShoppingSeed.Soup], ShoppingSeed.Tomato, ShoppingSeed.Salt);
        var manualAgain = await AddOkAsync(token, [], ShoppingSeed.Sugar);

        again.GetProperty("alreadyOnList").GetInt32().ShouldBe(2);
        again.GetProperty("totalCount").GetInt32().ShouldBe(Cap);
        manualAgain.GetProperty("alreadyOnList").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task AMergeWithANewSource_AtTheCap_IsNotRefused_ItAddsNoItem()
    {
        var token = await StartCappedAsync();
        await AddOkAsync(token, [ShoppingSeed.Soup], ShoppingSeed.Tomato, ShoppingSeed.Salt);
        await AddOkAsync(token, [], ShoppingSeed.Sugar);

        var merged = await AddOkAsync(token, [ShoppingSeed.Pasta], ShoppingSeed.Tomato);

        merged.GetProperty("updated").GetInt32().ShouldBe(1);
        merged.GetProperty("added").GetInt32().ShouldBe(0);
        merged.GetProperty("totalCount").GetInt32().ShouldBe(Cap);
    }

    [Fact]
    public async Task AddsThatFitExactly_MixingExistingAndNewProducts_Succeed()
    {
        var token = await StartCappedAsync();
        await AddOkAsync(token, [], ShoppingSeed.Tomato, ShoppingSeed.Salt);

        // 2 existing + 1 new = 3: fits.
        var added = await AddOkAsync(token, [ShoppingSeed.Pasta], ShoppingSeed.Tomato, ShoppingSeed.Salt, ShoppingSeed.Flour);

        added.GetProperty("added").GetInt32().ShouldBe(1);
        added.GetProperty("updated").GetInt32().ShouldBe(2);
        added.GetProperty("totalCount").GetInt32().ShouldBe(3);
    }

    [Fact]
    public async Task RemovingAnItem_FreesRoom()
    {
        var token = await StartCappedAsync();
        await AddOkAsync(token, [], ShoppingSeed.Tomato, ShoppingSeed.Salt, ShoppingSeed.Sugar);
        (await AddAsync(token, [], ShoppingSeed.Milk)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await RemoveAsync(token, ShoppingSeed.Salt)).Dispose();
        var added = await AddOkAsync(token, [], ShoppingSeed.Milk);

        added.GetProperty("totalCount").GetInt32().ShouldBe(3);
    }

    [Fact]
    public async Task ParallelAddsOfDifferentProducts_EndWithExactlyTheCap_NoServerErrorNoKeyViolation()
    {
        var token = await StartCappedAsync();
        Guid[] products = [ShoppingSeed.Tomato, ShoppingSeed.Flour, ShoppingSeed.Milk, ShoppingSeed.Egg, ShoppingSeed.Salt, ShoppingSeed.Basil, ShoppingSeed.Sugar];

        var responses = await Task.WhenAll(products.Select(async product =>
        {
            using var response = await AddAsync(token, [], product);
            return response.StatusCode;
        }));

        responses.ShouldAllBe(status => status == HttpStatusCode.OK || status == HttpStatusCode.Conflict);
        responses.Count(status => status == HttpStatusCode.OK).ShouldBe(Cap);
        responses.Count(status => status == HttpStatusCode.Conflict).ShouldBe(products.Length - Cap);
        (await ListAsync(token)).GetProperty("totalCount").GetInt32().ShouldBe(Cap);
        (await RowCountAsync()).ShouldBe(Cap);
    }

    [Fact]
    public async Task ParallelAddsOfBatches_NeverOvershootTheCap()
    {
        var token = await StartCappedAsync();
        Guid[][] batches =
        [
            [ShoppingSeed.Tomato, ShoppingSeed.Flour],
            [ShoppingSeed.Milk, ShoppingSeed.Egg],
            [ShoppingSeed.Salt, ShoppingSeed.Sugar],
            [ShoppingSeed.Basil, ShoppingSeed.Tomato],
            [ShoppingSeed.Flour, ShoppingSeed.Milk],
        ];

        var statuses = await Task.WhenAll(batches.Select(async batch =>
        {
            using var response = await AddAsync(token, [], batch);
            return response.StatusCode;
        }));

        statuses.ShouldAllBe(status => status == HttpStatusCode.OK || status == HttpStatusCode.Conflict);
        var count = (await ListAsync(token)).GetProperty("totalCount").GetInt32();
        count.ShouldBeLessThanOrEqualTo(Cap);
        (await RowCountAsync()).ShouldBe(count);
    }

    [Fact]
    public async Task ParallelAddsOfTheSameProductFromARecipe_EndWithOneItemAndOneSource_NoKeyViolation()
    {
        await StartShoppingAsync();
        var token = (await SignInAsync()).AccessToken;

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            using var response = await AddAsync(token, [ShoppingSeed.Soup, ShoppingSeed.Pasta], ShoppingSeed.Tomato, ShoppingSeed.Salt);
            var status = response.StatusCode;
            return (Status: status, Json: status == HttpStatusCode.OK ? await TestApp.JsonAsync(response) : default);
        }));

        answers.ShouldAllBe(a => a.Status == HttpStatusCode.OK);
        answers.Sum(a => a.Json.GetProperty("added").GetInt32()).ShouldBe(2, "exactly one request created each item");
        var list = await ListAsync(token);
        list.GetProperty("totalCount").GetInt32().ShouldBe(2);
        SourceRecipeIds(ItemOf(list, ShoppingSeed.Tomato)).ShouldBe([ShoppingSeed.Soup, ShoppingSeed.Pasta], ignoreOrder: true);
        (await WithDbAsync(db => Task.FromResult(db.ShoppingListItemSources.Count()))).ShouldBe(4, "tomato: soup+pasta, salt: soup+pasta");
    }

    [Fact]
    public async Task ParallelAddsOfTwoUsers_DoNotBlockEachOthersCap()
    {
        await StartShoppingAsync(maxItems: Cap);
        var a = await SignInAsync();
        var b = await SignInAsync();
        Guid[] products = [ShoppingSeed.Tomato, ShoppingSeed.Flour, ShoppingSeed.Milk];

        await Task.WhenAll(products.SelectMany(product => new[] { a, b }.Select(async session =>
        {
            using var response = await AddAsync(session.AccessToken, [], product);
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
        })));

        (await ListAsync(a.AccessToken)).GetProperty("totalCount").GetInt32().ShouldBe(3);
        (await ListAsync(b.AccessToken)).GetProperty("totalCount").GetInt32().ShouldBe(3);
    }
}

using FridgeFork.Api.IntegrationTests.Hosting;
using System.Globalization;
using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Fridge;

/// <summary>
/// The request rules of the fridge routes, answered as RFC 7807 400s that name the field: the item list, the product
/// ids (active catalogue products only), quantities, the expiry window (2000-01-01 to ten years ahead), and the PATCH
/// body (at least one change; a value never together with its clear flag).
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class FridgeValidationTests(SqlServerFixture database) : FridgeTestBase(database)
{
    private async Task<string> StartAsync()
    {
        await StartFridgeAsync();
        return (await SignInAsync()).Token;
    }

    private static string TodayPlus(int years) =>
        DateOnly.FromDateTime(DateTime.UtcNow).AddYears(years).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- the item list

    [Fact]
    public async Task AnEmptyItemList_Is400_NamingItems()
    {
        var token = await StartAsync();

        using var response = await AddAsync(token, new { items = Array.Empty<object>() });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("items");
    }

    [Fact]
    public async Task OneHundredAndOneItems_Are400_NamingItems()
    {
        var token = await StartAsync();
        var items = Enumerable.Range(0, 101).Select(_ => (object)Item(Guid.NewGuid())).ToArray();

        using var response = await AddAsync(token, new { items });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("items");
    }

    [Fact]
    public async Task TheSameProductTwice_Is400()
    {
        var token = await StartAsync();

        using var response = await AddAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato), Item(ShoppingSeed.Tomato) } });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("items");
    }

    [Fact]
    public async Task AnEmptyProductId_Is400_OnThatItem()
    {
        var token = await StartAsync();

        using var response = await AddAsync(token, new { items = new[] { Item(Guid.Empty) } });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("items[0].productId");
    }

    [Fact]
    public async Task AnUnknownProduct_Is400_OnItsIndex_AndNothingIsWritten()
    {
        var token = await StartAsync();
        var unknown = Guid.NewGuid();

        using var response = await AddAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato), Item(unknown) } });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("items[1].productId");
        ProductIdsOf(await FridgeOkAsync(token)).ShouldBeEmpty();
    }

    [Fact]
    public async Task AProductAwaitingReview_IsNotAddable_Is400()
    {
        var token = await StartAsync();

        using var response = await AddAsync(token, new { items = new[] { Item(ShoppingSeed.Mystery) } });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("items[0].productId");
    }

    // ---------------------------------------------------------------- quantities and dates

    [Fact]
    public async Task ANegativeQuantity_Is400_OnTheQuantityAmount()
    {
        var token = await StartAsync();

        using var response = await AddAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato, new { unit = "gram", amount = -1 }) } });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("items[0].quantity.amount");
    }

    [Theory]
    [InlineData("1999-12-31")]
    [InlineData("1900-01-01")]
    public async Task AnExpiryBeforeTheWindow_Is400_OnTheExpiry(string expiresOn)
    {
        var token = await StartAsync();

        using var response = await AddAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato, expiresOn: expiresOn) } });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("items[0].expiresOn");
    }

    [Fact]
    public async Task AnExpiryMoreThanTenYearsAhead_Is400()
    {
        var token = await StartAsync();

        using var response = await AddAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato, expiresOn: TodayPlus(11)) } });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("items[0].expiresOn");
    }

    [Fact]
    public async Task AnExpiryInsideTheWindow_IsAccepted_AtBothEnds()
    {
        var token = await StartAsync();

        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato, expiresOn: "2000-01-01") } });
        using var patch = await PatchItemAsync(token, ShoppingSeed.Tomato, new { expiresOn = TodayPlus(10) });
        patch.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    // ---------------------------------------------------------------- PATCH

    [Fact]
    public async Task APatchWithNoChange_Is400_OnBody()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato) } });

        using var response = await PatchItemAsync(token, ShoppingSeed.Tomato, new { });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("body");
    }

    [Fact]
    public async Task AQuantityWithItsClearFlag_Is400()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato, Gram(100)) } });

        using var response = await PatchItemAsync(token, ShoppingSeed.Tomato, new { quantity = Gram(5), clearQuantity = true });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("clearQuantity");
    }

    [Fact]
    public async Task AnExpiryWithItsClearFlag_Is400()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato) } });

        using var response = await PatchItemAsync(token, ShoppingSeed.Tomato, new { expiresOn = "2027-01-01", clearExpiresOn = true });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("clearExpiresOn");
    }

    [Fact]
    public async Task APatchOfAnItemNotInTheFridge_Is404()
    {
        var token = await StartAsync();

        using var response = await PatchItemAsync(token, ShoppingSeed.Milk, new { clearQuantity = true });

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task RemovingAProductNotThere_IsStill204()
    {
        var token = await StartAsync();

        using var response = await DeleteItemAsync(token, ShoppingSeed.Milk);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }
}

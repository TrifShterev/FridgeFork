using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Fridge;

/// <summary>
/// Changing the fridge item by item: quantity and expiry independently (a cleared quantity reads back null), idempotent
/// removes and clears, the list order (oldest first, then product id), the names in the request language (an English
/// draft falls back to the Bulgarian name), and the expiry round trip.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class FridgeEditTests(SqlServerFixture database) : FridgeTestBase(database)
{
    private async Task<string> StartAsync()
    {
        await StartFridgeAsync();
        return (await SignInAsync()).Token;
    }

    // ---------------------------------------------------------------- PATCH

    [Fact]
    public async Task PatchQuantity_SetsIt_AndLeavesTheExpiryAlone()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato, expiresOn: "2027-06-01") } });

        using var patch = await PatchItemAsync(token, ShoppingSeed.Tomato, new { quantity = Gram(250) });

        patch.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var tomato = ItemOf(await FridgeOkAsync(token), ShoppingSeed.Tomato);
        Amount(tomato.GetProperty("quantity")).ShouldBe("250 gram");
        tomato.GetProperty("expiresOn").GetString().ShouldBe("2027-06-01");
    }

    [Fact]
    public async Task ClearQuantity_ReadsBackAsNull_AndKeepsTheExpiry()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato, Gram(250), expiresOn: "2027-06-01") } });

        using var patch = await PatchItemAsync(token, ShoppingSeed.Tomato, new { clearQuantity = true });

        patch.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var tomato = ItemOf(await FridgeOkAsync(token), ShoppingSeed.Tomato);
        tomato.GetProperty("quantity").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        tomato.GetProperty("expiresOn").GetString().ShouldBe("2027-06-01");
    }

    [Fact]
    public async Task SetAndClearExpiry_AreIndependentOfTheQuantity()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Milk, Piece(2)) } });

        using (var set = await PatchItemAsync(token, ShoppingSeed.Milk, new { expiresOn = "2028-03-03" }))
        {
            set.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var afterSet = ItemOf(await FridgeOkAsync(token), ShoppingSeed.Milk);
        afterSet.GetProperty("expiresOn").GetString().ShouldBe("2028-03-03");
        Amount(afterSet.GetProperty("quantity")).ShouldBe("2 piece");

        using (var clear = await PatchItemAsync(token, ShoppingSeed.Milk, new { clearExpiresOn = true }))
        {
            clear.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var afterClear = ItemOf(await FridgeOkAsync(token), ShoppingSeed.Milk);
        afterClear.GetProperty("expiresOn").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        Amount(afterClear.GetProperty("quantity")).ShouldBe("2 piece");
    }

    [Fact]
    public async Task APatchThatChangesNothing_IsStill204()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato, Gram(100)) } });

        using var patch = await PatchItemAsync(token, ShoppingSeed.Tomato, new { quantity = Gram(100) });

        patch.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    // ---------------------------------------------------------------- DELETE

    [Fact]
    public async Task RemovingOneItem_IsIdempotent()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato), Item(ShoppingSeed.Salt) } });

        using var first = await DeleteItemAsync(token, ShoppingSeed.Tomato);
        using var second = await DeleteItemAsync(token, ShoppingSeed.Tomato);

        first.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        second.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        ProductIdsOf(await FridgeOkAsync(token)).ShouldBe([ShoppingSeed.Salt]);
    }

    [Fact]
    public async Task Clear_Is204_IsIdempotent_AndEmptiesTheFridge()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato), Item(ShoppingSeed.Salt) } });

        using var first = await ClearFridgeAsync(token);
        using var second = await ClearFridgeAsync(token);

        first.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        second.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await FridgeOkAsync(token)).GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Clear_OnlyEmptiesTheCallersFridge()
    {
        await StartFridgeAsync();
        var (mine, _) = await SignInAsync();
        var (theirs, _) = await SignInAsync();
        await AddOkAsync(theirs, new { items = new[] { Item(ShoppingSeed.Egg) } });
        await AddOkAsync(mine, new { items = new[] { Item(ShoppingSeed.Tomato) } });

        using var clear = await ClearFridgeAsync(mine);

        clear.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        ProductIdsOf(await FridgeOkAsync(theirs)).ShouldBe([ShoppingSeed.Egg]);
    }

    // ---------------------------------------------------------------- the list

    [Fact]
    public async Task TheList_IsOldestFirst()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Salt) } });
        AdvanceClock(TimeSpan.FromMinutes(5));
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato) } });
        AdvanceClock(TimeSpan.FromMinutes(5));
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Milk) } });

        ProductIdsOf(await FridgeOkAsync(token)).ShouldBe([ShoppingSeed.Salt, ShoppingSeed.Tomato, ShoppingSeed.Milk]);
    }

    [Fact]
    public async Task TheList_BreaksTiesByProductId()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Salt), Item(ShoppingSeed.Egg) } });

        // Egg (…0004) sorts before Salt (…0005) at the same instant.
        ProductIdsOf(await FridgeOkAsync(token)).ShouldBe([ShoppingSeed.Egg, ShoppingSeed.Salt]);
    }

    [Fact]
    public async Task Names_FollowTheRequestLanguage()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato) } });

        ItemOf(await FridgeOkAsync(token, "en"), ShoppingSeed.Tomato).GetProperty("name").GetString().ShouldBe("Tomato");
        ItemOf(await FridgeOkAsync(token, "fi"), ShoppingSeed.Tomato).GetProperty("name").GetString().ShouldBe("Tomaatti");
        ItemOf(await FridgeOkAsync(token, "bg"), ShoppingSeed.Tomato).GetProperty("name").GetString().ShouldBe("Домат");
    }

    [Fact]
    public async Task AnEnglishDraftName_FallsBackToTheBulgarianName()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Sugar) } });

        // The English name of sugar is an unreviewed draft: English requests show the Bulgarian one.
        ItemOf(await FridgeOkAsync(token, "en"), ShoppingSeed.Sugar).GetProperty("name").GetString().ShouldBe("Захар");
        ItemOf(await FridgeOkAsync(token, "fi"), ShoppingSeed.Sugar).GetProperty("name").GetString().ShouldBe("Sokeri");
    }

    [Fact]
    public async Task AnExpiryAndAQuantity_RoundTripThroughTheList()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Basil, Piece(3), expiresOn: "2027-03-01") } });

        var basil = ItemOf(await FridgeOkAsync(token), ShoppingSeed.Basil);

        basil.GetProperty("expiresOn").GetString().ShouldBe("2027-03-01");
        Amount(basil.GetProperty("quantity")).ShouldBe("3 piece");
        basil.GetProperty("source").GetString().ShouldBe("manual");
        basil.GetProperty("isPantryStaple").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task ThePantryStaple_IsFlaggedOnTheList()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Salt) } });

        ItemOf(await FridgeOkAsync(token), ShoppingSeed.Salt).GetProperty("isPantryStaple").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task AnUnspecifiedQuantity_ReadsBackAsNull()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Flour) } });

        ItemOf(await FridgeOkAsync(token), ShoppingSeed.Flour).GetProperty("quantity").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public async Task AQuantityToTaste_IsStoredAsGiven()
    {
        var token = await StartAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Salt, new { unit = "toTaste" }) } });

        Amount(ItemOf(await FridgeOkAsync(token), ShoppingSeed.Salt).GetProperty("quantity")).ShouldBe("toTaste");
    }
}

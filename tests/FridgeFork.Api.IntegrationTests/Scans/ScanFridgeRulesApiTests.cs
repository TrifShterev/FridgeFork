using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Scans;

/// <summary>
/// The rules that keep the fridge safe (plan sections 8, 11, 18 criteria 6–10): nothing is added before confirm, only the
/// ticked items are saved, the AI never supplies ids, brands, weights or dates, confirm never removes or lowers, and an item
/// already in the fridge stays a single row.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class ScanFridgeRulesApiTests(SqlServerFixture database) : ScanTestBase(database)
{
    /// <summary>Property names no scan or confirm answer may carry: the AI never supplies these.</summary>
    private static readonly string[] ForbiddenNames = ["brand", "weight", "volume", "expiresOn", "bestBefore", "productId", "date"];

    private static object Ticked(Guid detectionId, Guid productId, object? quantity = null, string? expiresOn = null) =>
        new { detectionId, productId, quantity, expiresOn };

    [Fact]
    public async Task TheFridgeIsUnchanged_UntilTheScanIsConfirmed()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        await AddFridgeItemsAsync(pro.Token, new { productId = ShoppingSeed.Salt });

        var scan = await ScanOkAsync(pro.Token, Photo(2000));

        scan.GetProperty("detections").GetArrayLength().ShouldBe(5);
        (await FridgeOkAsync(pro.Token)).GetProperty("items").GetArrayLength().ShouldBe(1);
        (await FridgeRowsAsync(pro.UserId)).ShouldBe(1);
    }

    [Fact]
    public async Task OnlyTheConfirmedItems_AreSaved()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var scan = await ScanOkAsync(pro.Token, Photo(2001));
        var milk = DetectionId(scan, "milk");
        var egg = DetectionId(scan, "egg");

        var answer = await ConfirmOkAsync(pro.Token, ScanId(scan), new
        {
            items = new[]
            {
                Ticked(milk, ShoppingSeed.Milk),
                Ticked(egg, ShoppingSeed.Egg),
            },
        });

        answer.GetProperty("added").GetInt32().ShouldBe(2);
        answer.GetProperty("fridgeCount").GetInt32().ShouldBe(2);
        var fridge = await FridgeOkAsync(pro.Token);
        var ids = fridge.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("productId").GetGuid()).ToArray();
        ids.ShouldBe([ShoppingSeed.Milk, ShoppingSeed.Egg], ignoreOrder: true);
    }

    [Fact]
    public async Task AnUnmatchedDetection_NeedsAProductChosenByTheUser()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var scan = await ScanOkAsync(pro.Token, Photo(2002));
        var yoghurt = Detection(scan, "yoghurt");
        yoghurt.GetProperty("review").GetString().ShouldBe("unmatched");
        yoghurt.GetProperty("match").ValueKind.ShouldBe(JsonValueKind.Null);
        var yoghurtId = yoghurt.GetProperty("id").GetGuid();

        // Ticking it without a product is refused: the productId must be a real catalogue product.
        using (var empty = await ConfirmAsync(pro.Token, ScanId(scan), new { items = new[] { Ticked(yoghurtId, Guid.Empty) } }))
        {
            await empty.ShouldBeValidationProblemAsync();
        }

        using (var unknown = await ConfirmAsync(pro.Token, ScanId(scan), new { items = new[] { Ticked(yoghurtId, Guid.NewGuid()) } }))
        {
            var fields = await unknown.ShouldBeValidationProblemAsync();
            fields.ShouldContain("items[0].productId");
        }

        // With a product the user picked, it is saved.
        var answer = await ConfirmOkAsync(pro.Token, ScanId(scan), new { items = new[] { Ticked(yoghurtId, ShoppingSeed.Flour) } });
        answer.GetProperty("added").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task NoResponseCarriesABrand_WeightVolumeDateOrAiProductId()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var scan = await ScanOkAsync(pro.Token, Photo(2003));
        var confirmed = await ConfirmOkAsync(pro.Token, ScanId(scan), new { items = new[] { Ticked(DetectionId(scan, "milk"), ShoppingSeed.Milk) } });
        var history = await TestApp.JsonAsync(await GetAsync($"{ScansUrl}/{ScanId(scan)}?lang=en", pro.Token));

        foreach (var document in new[] { scan, confirmed, history })
        {
            PropertyNames(document).ShouldNotContain(name => ForbiddenNames.Contains(name));
        }

        // The quantity suggestion is a number the user may tap, never a value in the fridge.
        Detection(scan, "egg").GetProperty("visibleCount").GetInt32().ShouldBe(6);
    }

    [Fact]
    public async Task ConfirmingNeverRemovesAnItem_EvenOneNotInThePhoto()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        await AddFridgeItemsAsync(pro.Token, new { productId = ShoppingSeed.Basil, quantity = new { unit = "gram", amount = 500 } });
        await AddFridgeItemsAsync(pro.Token, new { productId = ShoppingSeed.Salt });
        var scan = await ScanOkAsync(pro.Token, Photo(2004));

        await ConfirmOkAsync(pro.Token, ScanId(scan), new { items = new[] { Ticked(DetectionId(scan, "milk"), ShoppingSeed.Milk) } });

        var fridge = await FridgeOkAsync(pro.Token);
        var items = fridge.GetProperty("items").EnumerateArray().ToList();
        items.Count.ShouldBe(3);
        ItemOf(items, ShoppingSeed.Basil).GetProperty("quantity").GetProperty("amount").GetDecimal().ShouldBe(500m);
    }

    [Fact]
    public async Task ConfirmingNeverLowersAQuantity_TheAiCountIsOnlyASuggestion()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        await AddFridgeItemsAsync(pro.Token, new { productId = ShoppingSeed.Egg, quantity = new { unit = "piece", amount = 10 } });
        var scan = await ScanOkAsync(pro.Token, Photo(2005));
        Detection(scan, "egg").GetProperty("visibleCount").GetInt32().ShouldBe(6);

        await ConfirmOkAsync(pro.Token, ScanId(scan), new { items = new[] { Ticked(DetectionId(scan, "egg"), ShoppingSeed.Egg) } });

        var egg = ItemOf((await FridgeOkAsync(pro.Token)).GetProperty("items").EnumerateArray().ToList(), ShoppingSeed.Egg);
        egg.GetProperty("quantity").GetProperty("amount").GetDecimal().ShouldBe(10m);
    }

    [Fact]
    public async Task AnItemAlreadyInTheFridge_IsFlagged_AndStaysASingleRow()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        await AddFridgeItemsAsync(pro.Token, new { productId = ShoppingSeed.Milk, quantity = new { unit = "litre", amount = 1 } });

        var scan = await ScanOkAsync(pro.Token, Photo(2006));

        var milk = Detection(scan, "milk");
        milk.GetProperty("alreadyInFridge").GetBoolean().ShouldBeTrue();
        milk.GetProperty("currentQuantity").GetProperty("amount").GetDecimal().ShouldBe(1m);

        var answer = await ConfirmOkAsync(pro.Token, ScanId(scan), new { items = new[] { Ticked(milk.GetProperty("id").GetGuid(), ShoppingSeed.Milk) } });

        answer.GetProperty("added").GetInt32().ShouldBe(0);
        answer.GetProperty("unchanged").GetInt32().ShouldBe(1);
        (await FridgeRowsAsync(pro.UserId)).ShouldBe(1);
    }

    [Fact]
    public async Task AQuantityTypedByTheUser_IsKept_AndTheAiNeverSetsOne()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);
        var scan = await ScanOkAsync(pro.Token, Photo(2007));
        Detection(scan, "egg").GetProperty("visibleCount").GetInt32().ShouldBe(6);

        await ConfirmOkAsync(pro.Token, ScanId(scan), new
        {
            items = new[] { Ticked(DetectionId(scan, "egg"), ShoppingSeed.Egg, quantity: new { unit = "piece", amount = 6 }, expiresOn: "2027-06-01") },
        });

        var egg = ItemOf((await FridgeOkAsync(pro.Token)).GetProperty("items").EnumerateArray().ToList(), ShoppingSeed.Egg);
        egg.GetProperty("quantity").GetProperty("amount").GetDecimal().ShouldBe(6m);
        egg.GetProperty("expiresOn").GetString().ShouldBe("2027-06-01");
    }

    [Fact]
    public async Task AScanOfAnotherUser_IsNeverVisibleToAnotherUser_InTheFridgeEither()
    {
        await StartScansAsync();
        var alice = await SignInAtAsync(RoleLevel.Pro);
        var bob = await SignInAtAsync(RoleLevel.Pro);
        var scan = await ScanOkAsync(alice.Token, Photo(2008));

        var answer = await ConfirmAsync(bob.Token, ScanId(scan), new { items = new[] { Ticked(DetectionId(scan, "milk"), ShoppingSeed.Milk) } });

        answer.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await FridgeRowsAsync(bob.UserId)).ShouldBe(0);
        answer.Dispose();
    }

    private static JsonElement ItemOf(List<JsonElement> items, Guid productId) =>
        items.Single(i => i.GetProperty("productId").GetGuid() == productId);
}

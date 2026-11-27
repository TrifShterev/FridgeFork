using FridgeFork.Api.IntegrationTests.Hosting;
using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Fridge;

/// <summary>
/// The cap (<c>Fridge:MaxItems</c>, 3 here) and the guest merge at sign-in. Over the cap is a 409 <c>fridge-full</c>
/// that writes nothing; an add that only touches existing items never hits it. The guest merge leaves the server's
/// items untouched, marks new ones <c>guestMerge</c>, and can be repeated safely.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class FridgeCapAndMergeTests(SqlServerFixture database) : FridgeTestBase(database)
{
    private const int Cap = 3;

    private const string EnglishFullTitle = "Your fridge is full. Remove a few products before adding more.";

    private async Task<(string Token, Guid UserId)> StartCappedAsync()
    {
        await StartFridgeAsync(maxItems: Cap);
        return await SignInAsync();
    }

    // ---------------------------------------------------------------- the cap

    [Fact]
    public async Task TheCap_IsEchoedAsMaxItems_OnTheList()
    {
        var (token, _) = await StartCappedAsync();

        (await FridgeOkAsync(token)).GetProperty("maxItems").GetInt32().ShouldBe(Cap);
    }

    [Fact]
    public async Task TheDefaultCap_IsOneHundred()
    {
        await StartFridgeAsync();
        var (token, _) = await SignInAsync();

        (await FridgeOkAsync(token)).GetProperty("maxItems").GetInt32().ShouldBe(100);
    }

    [Fact]
    public async Task FillingTheFridgeExactlyToTheCap_Succeeds()
    {
        var (token, _) = await StartCappedAsync();

        var added = await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato), Item(ShoppingSeed.Salt), Item(ShoppingSeed.Sugar) } });

        added.GetProperty("added").GetInt32().ShouldBe(3);
        added.GetProperty("totalCount").GetInt32().ShouldBe(3);
    }

    [Fact]
    public async Task OneNewProductOverTheCap_Is409FridgeFull_AndNothingIsWritten()
    {
        var (token, userId) = await StartCappedAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato), Item(ShoppingSeed.Salt), Item(ShoppingSeed.Sugar) } });

        using var response = await AddAsync(token, new { items = new[] { Item(ShoppingSeed.Milk) } });

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("fridge-full");
        ProductIdsOf(await FridgeOkAsync(token)).ShouldBe([ShoppingSeed.Tomato, ShoppingSeed.Salt, ShoppingSeed.Sugar], ignoreOrder: true);
        (await RowCountAsync(userId)).ShouldBe(3);
    }

    [Fact]
    public async Task AFullAddThatAlsoTouchesAnExistingItem_WritesNeitherTheMergeNorTheInsert()
    {
        var (token, _) = await StartCappedAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato, Gram(200)), Item(ShoppingSeed.Salt), Item(ShoppingSeed.Sugar) } });

        using var response = await AddAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato, Gram(999)), Item(ShoppingSeed.Milk) } });

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var tomato = ItemOf(await FridgeOkAsync(token), ShoppingSeed.Tomato);
        Amount(tomato.GetProperty("quantity")).ShouldBe("200 gram", "the merge must not be written either");
    }

    [Fact]
    public async Task AnAddTouchingOnlyExistingItems_SucceedsAtTheCap()
    {
        var (token, _) = await StartCappedAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato), Item(ShoppingSeed.Salt), Item(ShoppingSeed.Sugar) } });

        var answer = await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato, Piece(2)), Item(ShoppingSeed.Sugar) } });

        answer.GetProperty("added").GetInt32().ShouldBe(0);
        answer.GetProperty("updated").GetInt32().ShouldBe(1);
        answer.GetProperty("unchanged").GetInt32().ShouldBe(1);
        answer.GetProperty("totalCount").GetInt32().ShouldBe(3);
    }

    [Fact]
    public async Task ANormalAdd_ReportsAddedUpdatedAndUnchanged()
    {
        var (token, _) = await StartCappedAsync();

        var first = await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato, Gram(200)) } });
        var same = await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato, Gram(200)) } });
        var changed = await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato, Gram(300)) } });

        (first.GetProperty("added").GetInt32(), first.GetProperty("updated").GetInt32(), first.GetProperty("unchanged").GetInt32())
            .ShouldBe((1, 0, 0));
        (same.GetProperty("added").GetInt32(), same.GetProperty("updated").GetInt32(), same.GetProperty("unchanged").GetInt32())
            .ShouldBe((0, 0, 1));
        (changed.GetProperty("added").GetInt32(), changed.GetProperty("updated").GetInt32(), changed.GetProperty("unchanged").GetInt32())
            .ShouldBe((0, 1, 0));
        Amount(ItemOf(await FridgeOkAsync(token), ShoppingSeed.Tomato).GetProperty("quantity")).ShouldBe("300 gram");
    }

    [Theory]
    [InlineData("bg")]
    [InlineData("en")]
    [InlineData("fi")]
    public async Task The409_HasALocalisedTitle_InEachLanguage(string lang)
    {
        var (token, _) = await StartCappedAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato), Item(ShoppingSeed.Salt), Item(ShoppingSeed.Sugar) } });

        using var response = await AddAsync(token, new { items = new[] { Item(ShoppingSeed.Milk) } }, lang);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        var title = problem.GetProperty("title").GetString()!;
        problem.GetProperty("code").GetString().ShouldBe("fridge-full");
        if (lang == "en")
        {
            title.ShouldBe(EnglishFullTitle);
        }
        else
        {
            title.ShouldNotBe(EnglishFullTitle, $"the {lang} title must be translated");
        }
    }

    [Fact]
    public async Task The409Titles_DifferBetweenBulgarianFinnishAndEnglish()
    {
        var (token, _) = await StartCappedAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato), Item(ShoppingSeed.Salt), Item(ShoppingSeed.Sugar) } });

        var titles = new List<string>();
        foreach (var lang in new[] { "bg", "en", "fi" })
        {
            using var response = await AddAsync(token, new { items = new[] { Item(ShoppingSeed.Milk) } }, lang);
            var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
            titles.Add(problem.GetProperty("title").GetString()!);
        }

        titles.Distinct().Count().ShouldBe(3);
    }

    // ---------------------------------------------------------------- the guest merge

    [Fact]
    public async Task GuestMerge_LeavesTheServerItemsUntouched_AndMarksTheNewOnesGuestMerge()
    {
        await StartFridgeAsync();
        var (token, _) = await SignInAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato, Gram(200), expiresOn: "2027-01-01") } });

        var merged = await AddOkAsync(token, new
        {
            guestMerge = true,
            items = new[] { Item(ShoppingSeed.Tomato, Gram(999), expiresOn: "2029-01-01"), Item(ShoppingSeed.Milk, Piece(1)) },
        });

        merged.GetProperty("added").GetInt32().ShouldBe(1);
        merged.GetProperty("unchanged").GetInt32().ShouldBe(1);
        merged.GetProperty("updated").GetInt32().ShouldBe(0);
        var fridge = await FridgeOkAsync(token);
        var tomato = ItemOf(fridge, ShoppingSeed.Tomato);
        Amount(tomato.GetProperty("quantity")).ShouldBe("200 gram");
        tomato.GetProperty("expiresOn").GetString().ShouldBe("2027-01-01");
        tomato.GetProperty("source").GetString().ShouldBe("manual");
        ItemOf(fridge, ShoppingSeed.Milk).GetProperty("source").GetString().ShouldBe("guestMerge");
    }

    [Fact]
    public async Task GuestMerge_IsSafeToRepeat_AndNeverDuplicates()
    {
        await StartFridgeAsync();
        var (token, _) = await SignInAsync();
        var body = new { guestMerge = true, items = new[] { Item(ShoppingSeed.Tomato), Item(ShoppingSeed.Salt) } };
        await AddOkAsync(token, body);

        var again = await AddOkAsync(token, body);

        again.GetProperty("added").GetInt32().ShouldBe(0);
        again.GetProperty("unchanged").GetInt32().ShouldBe(2);
        again.GetProperty("totalCount").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task GuestMerge_OverTheCap_Is409_AndAddsNothing()
    {
        var (token, _) = await StartCappedAsync();
        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato) } });

        using var response = await AddAsync(token, new
        {
            guestMerge = true,
            items = new[] { Item(ShoppingSeed.Salt), Item(ShoppingSeed.Sugar), Item(ShoppingSeed.Milk) },
        });

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("fridge-full");
        ProductIdsOf(await FridgeOkAsync(token)).ShouldBe([ShoppingSeed.Tomato]);
    }

    [Fact]
    public async Task AGuestMerge_IsRefusedForAGuest_Is401()
    {
        await StartFridgeAsync();

        using var response = await AddAsync(null, new { guestMerge = true, items = new[] { Item(ShoppingSeed.Tomato) } });

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}

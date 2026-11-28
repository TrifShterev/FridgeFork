using FridgeFork.Api.IntegrationTests.Hosting;
using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Fridge;

/// <summary>
/// Who may use the server fridge: guests get 401 on every route, a signed-in account gets its own fridge only (another
/// user's product id names nothing of theirs: 404 on change, no effect on remove or clear), and every level of the
/// ladder may use it.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class FridgeAccessTests(SqlServerFixture database) : FridgeTestBase(database)
{
    [Fact]
    public async Task AGuest_Gets401_OnEveryFridgeRoute_AndNothingChanges()
    {
        await StartFridgeAsync();
        var (owner, ownerId) = await SignInAsync();
        await AddOkAsync(owner, new { items = new[] { Item(ShoppingSeed.Tomato) } });

        using (var list = await GetFridgeAsync(bearer: null))
        {
            await list.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        }

        using (var add = await AddAsync(bearer: null, new { items = new[] { Item(ShoppingSeed.Milk) } }))
        {
            await add.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        }

        using (var patch = await PatchItemAsync(bearer: null, ShoppingSeed.Tomato, new { clearQuantity = true }))
        {
            await patch.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        }

        using (var remove = await DeleteItemAsync(bearer: null, ShoppingSeed.Tomato))
        {
            await remove.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        }

        using (var clear = await ClearFridgeAsync(bearer: null))
        {
            await clear.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        }

        (await RowCountAsync(ownerId)).ShouldBe(1);
    }

    [Fact]
    public async Task ATokenThatIsNotAJwt_Gets401_OnTheFridge()
    {
        await StartFridgeAsync();

        using var response = await GetFridgeAsync("not-a-jwt");

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task TheFridgeAnswers_AreNoStore()
    {
        await StartFridgeAsync();
        var (token, _) = await SignInAsync();

        using var response = await GetFridgeAsync(token);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.CacheControl?.NoStore.ShouldBeTrue("the /me group answers no-store");
    }

    [Theory]
    [InlineData(Roles.User)]
    [InlineData(Roles.Pro)]
    [InlineData(Roles.Premium)]
    [InlineData(Roles.Admin)]
    public async Task EveryLevelOfTheLadder_CanAddAndReadItsOwnFridge(string role)
    {
        await StartFridgeAsync();
        var (token, _) = await SignInAsync(role);

        await AddOkAsync(token, new { items = new[] { Item(ShoppingSeed.Tomato, Gram(200)) } });

        ProductIdsOf(await FridgeOkAsync(token)).ShouldBe([ShoppingSeed.Tomato]);
    }

    [Fact]
    public async Task AnAccountWithoutAUserRole_CannotAdd_403_ButCanReadAndEmptyItsFridge()
    {
        await StartFridgeAsync();
        var account = await App.CreateUserAsync(Roles.User);
        await AddOkAsync((await App.LoginAsync(account)).AccessToken, new { items = new[] { Item(ShoppingSeed.Tomato) } });

        // A half-created or downgraded account: its stored roles are gone before the next sign-in.
        await WithDbAsync(async db =>
        {
            db.UserRoles.RemoveRange(db.UserRoles.Where(r => r.UserId == account.Id));
            await db.SaveChangesAsync(Token);
            return 0;
        });
        var token = (await App.LoginAsync(account)).AccessToken;

        using (var add = await AddAsync(token, new { items = new[] { Item(ShoppingSeed.Milk) } }))
        {
            await add.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        }

        ProductIdsOf(await FridgeOkAsync(token)).ShouldBe([ShoppingSeed.Tomato], "reading is still allowed");

        using var clear = await ClearFridgeAsync(token);
        clear.StatusCode.ShouldBe(HttpStatusCode.NoContent, "emptying is still allowed");
    }

    [Fact]
    public async Task IdorOnItems_AnotherUserNeverSeesChangesOrRemovesTheOwnersItems()
    {
        await StartFridgeAsync();
        var (owner, ownerId) = await SignInAsync();
        var (intruder, _) = await SignInAsync();
        await AddOkAsync(owner, new { items = new[] { Item(ShoppingSeed.Tomato, Gram(200)) } });

        ProductIdsOf(await FridgeOkAsync(intruder)).ShouldBeEmpty("the intruder sees only their own fridge");

        using (var patch = await PatchItemAsync(intruder, ShoppingSeed.Tomato, new { quantity = Gram(5) }))
        {
            await patch.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        }

        using (var remove = await DeleteItemAsync(intruder, ShoppingSeed.Tomato))
        {
            remove.StatusCode.ShouldBe(HttpStatusCode.NoContent, "remove is idempotent: nothing of the owner's is touched");
        }

        using (var clear = await ClearFridgeAsync(intruder))
        {
            clear.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        var ownerItem = ItemOf(await FridgeOkAsync(owner), ShoppingSeed.Tomato);
        Amount(ownerItem.GetProperty("quantity")).ShouldBe("200 gram");
        (await RowCountAsync(ownerId)).ShouldBe(1);
    }

    [Fact]
    public async Task AnAddForAProductOnlyAnotherUserHas_IsAddedToTheCallersOwnFridge()
    {
        await StartFridgeAsync();
        var (owner, _) = await SignInAsync();
        var (other, otherId) = await SignInAsync();
        await AddOkAsync(owner, new { items = new[] { Item(ShoppingSeed.Salt) } });

        var added = await AddOkAsync(other, new { items = new[] { Item(ShoppingSeed.Salt) } });

        added.GetProperty("added").GetInt32().ShouldBe(1, "the owner's row is not the caller's");
        (await RowCountAsync(otherId)).ShouldBe(1);
    }
}

using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// A company admin viewing and editing the items of a member's fridges: any visible fridge (the active pointer never moves),
/// the item rules of the member's own fridge (400 for an unknown or pending product, 409 <c>fridge-full</c> with nothing
/// added, <c>guestMerge</c> refused), hidden and foreign fridges are 404, fridges themselves cannot be created, renamed or
/// deleted, and every edit is audited with the company scope.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class CompanyFridgeTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    private sealed record Setup(Tenant Tenant, Member Member, Guid Main, Guid Extra);

    /// <summary>A Pro member with egg in the active main fridge and tomato in the extra fridge "Restaurant 2".</summary>
    private async Task<Setup> StartSetupAsync(IReadOnlyDictionary<string, string?>? settings = null)
    {
        var tenant = await StartTenantAsync(settings);
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);
        // A new extra fridge starts as a copy of the active one, so it is created first and egg goes into the main fridge after.
        var extra = await CreateExtraFridgeAsync(member.Session.AccessToken, "Restaurant 2");
        await AddToOwnFridgeAsync(member.Session.AccessToken, ShoppingSeed.Egg);
        var main = await MainFridgeOfAsync(member.User.Id, tenant.AdminSession.AccessToken);
        using (var add = await SendAsync(
            HttpMethod.Post,
            $"{FridgesUrl(member.User.Id)}/{extra}/items",
            tenant.AdminSession.AccessToken,
            new { items = new[] { new { productId = ShoppingSeed.Tomato } } }))
        {
            add.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        return new Setup(tenant, member, main, extra);
    }

    private static string ItemsUrl(Guid memberId, Guid fridgeId) => $"{FridgesUrl(memberId)}/{fridgeId}/items";

    private async Task<Guid> ActiveFridgeOfAsync(Setup setup)
    {
        var json = await JsonOkAsync(await GetAsync(FridgesUrl(setup.Member.User.Id), setup.Tenant.AdminSession.AccessToken));
        return json.GetProperty("activeFridgeId").GetGuid();
    }

    private async Task<JsonElement> ReadFridgeAsync(Setup setup, Guid fridgeId) =>
        await JsonOkAsync(await GetAsync($"{FridgesUrl(setup.Member.User.Id)}/{fridgeId}?lang=en", setup.Tenant.AdminSession.AccessToken));

    private static Guid[] Products(JsonElement fridge) =>
        [.. fridge.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("productId").GetGuid())];

    // ---------------------------------------------------------------- reading

    [Fact]
    public async Task TheCompanyAdmin_SeesEveryVisibleFridge_AndItsItems()
    {
        var setup = await StartSetupAsync();

        var list = await JsonOkAsync(await GetAsync(FridgesUrl(setup.Member.User.Id), setup.Tenant.AdminSession.AccessToken));
        var main = await ReadFridgeAsync(setup, setup.Main);
        var extra = await ReadFridgeAsync(setup, setup.Extra);

        list.GetProperty("fridges").GetArrayLength().ShouldBe(2);
        list.GetProperty("activeFridgeId").GetGuid().ShouldBe(setup.Main);
        Products(main).ShouldBe([ShoppingSeed.Egg]);
        Products(extra).ShouldBe([ShoppingSeed.Tomato]);
        extra.GetProperty("fridge").GetProperty("name").GetString().ShouldBe("Restaurant 2");
        extra.GetProperty("fridge").GetProperty("isActive").GetBoolean().ShouldBeFalse();
    }

    // ---------------------------------------------------------------- editing

    [Fact]
    public async Task AnEditOfTheNonActiveFridge_LeavesTheActivePointerAlone_AndTheMembersOwnView()
    {
        var setup = await StartSetupAsync();

        using var add = await SendAsync(
            HttpMethod.Post,
            ItemsUrl(setup.Member.User.Id, setup.Extra),
            setup.Tenant.AdminSession.AccessToken,
            new { items = new[] { new { productId = ShoppingSeed.Flour, quantity = new { unit = "gram", amount = 500 } } } });

        var added = await JsonOkAsync(add);
        added.GetProperty("added").GetInt32().ShouldBe(1);
        added.GetProperty("totalCount").GetInt32().ShouldBe(2);
        (await ActiveFridgeOfAsync(setup)).ShouldBe(setup.Main);
        var own = await JsonOkAsync(await GetAsync("/api/v1/me/fridge?lang=en", setup.Member.Session.AccessToken));
        Products(own).ShouldBe([ShoppingSeed.Egg]);
        Products(await ReadFridgeAsync(setup, setup.Extra)).ShouldBe([ShoppingSeed.Tomato, ShoppingSeed.Flour], ignoreOrder: true);
    }

    [Fact]
    public async Task EditingTheActiveFridge_AlsoKeepsThePointer_AndTheEditIsAudited()
    {
        var setup = await StartSetupAsync();

        using var add = await SendAsync(
            HttpMethod.Post,
            ItemsUrl(setup.Member.User.Id, setup.Main),
            setup.Tenant.AdminSession.AccessToken,
            new { items = new[] { new { productId = ShoppingSeed.Milk } } });

        add.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ActiveFridgeOfAsync(setup)).ShouldBe(setup.Main);
        var own = await JsonOkAsync(await GetAsync("/api/v1/me/fridge?lang=en", setup.Member.Session.AccessToken));
        Products(own).ShouldBe([ShoppingSeed.Egg, ShoppingSeed.Milk], ignoreOrder: true);
        var audit = (await AuditDetailsAsync("company.fridge.items-add")).Last();
        audit.Row.ActorId.ShouldBe(setup.Tenant.Admin.Id);
        audit.Row.TargetId.ShouldBe(setup.Member.User.Id.ToString());
        audit.Details.GetProperty("scope").GetString().ShouldBe("company");
        audit.Details.GetProperty("organizationId").GetGuid().ShouldBe(setup.Tenant.OrganizationId);
    }

    [Fact]
    public async Task UpdatingAndRemovingAnItem_Work_AndAreAudited()
    {
        var setup = await StartSetupAsync();
        var url = $"{ItemsUrl(setup.Member.User.Id, setup.Extra)}/{ShoppingSeed.Tomato}";

        using var patch = await SendAsync(HttpMethod.Patch, url, setup.Tenant.AdminSession.AccessToken, new { quantity = new { unit = "gram", amount = 750 } });
        patch.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var item = (await ReadFridgeAsync(setup, setup.Extra)).GetProperty("items").EnumerateArray().Single();
        item.GetProperty("quantity").GetProperty("amount").GetDecimal().ShouldBe(750m);

        using var delete = await SendAsync(HttpMethod.Delete, url, setup.Tenant.AdminSession.AccessToken);
        delete.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        Products(await ReadFridgeAsync(setup, setup.Extra)).ShouldBeEmpty();
        (await App.AuditAsync("company.fridge.item-update")).ShouldHaveSingleItem();
        (await App.AuditAsync("company.fridge.item-remove")).ShouldHaveSingleItem();
        (await ActiveFridgeOfAsync(setup)).ShouldBe(setup.Main);
    }

    [Fact]
    public async Task UpdatingAnItemThatIsNotThere_Is404()
    {
        var setup = await StartSetupAsync();

        using var patch = await SendAsync(
            HttpMethod.Patch,
            $"{ItemsUrl(setup.Member.User.Id, setup.Extra)}/{ShoppingSeed.Basil}",
            setup.Tenant.AdminSession.AccessToken,
            new { quantity = new { unit = "gram", amount = 1 } });

        await AssertNotFoundAsync(patch);
        (await App.AuditAsync("company.fridge.item-update")).ShouldBeEmpty();
    }

    [Fact]
    public async Task GuestMerge_IsRefused_400()
    {
        var setup = await StartSetupAsync();

        using var response = await SendAsync(
            HttpMethod.Post,
            ItemsUrl(setup.Member.User.Id, setup.Extra),
            setup.Tenant.AdminSession.AccessToken,
            new { items = new[] { new { productId = ShoppingSeed.Milk } }, guestMerge = true });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        Products(await ReadFridgeAsync(setup, setup.Extra)).ShouldBe([ShoppingSeed.Tomato]);
    }

    [Fact]
    public async Task APendingProduct_Is400_AndAnUnknownProduct_Is400()
    {
        var setup = await StartSetupAsync();

        using var pending = await SendAsync(
            HttpMethod.Post,
            ItemsUrl(setup.Member.User.Id, setup.Extra),
            setup.Tenant.AdminSession.AccessToken,
            new { items = new[] { new { productId = ShoppingSeed.Mystery } } });
        using var unknown = await SendAsync(
            HttpMethod.Post,
            ItemsUrl(setup.Member.User.Id, setup.Extra),
            setup.Tenant.AdminSession.AccessToken,
            new { items = new[] { new { productId = Guid.NewGuid() } } });

        pending.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        Products(await ReadFridgeAsync(setup, setup.Extra)).ShouldBe([ShoppingSeed.Tomato]);
    }

    [Fact]
    public async Task OverTheCap_Is409FridgeFull_AndNothingIsAdded()
    {
        var setup = await StartSetupAsync(new Dictionary<string, string?> { ["Fridge:MaxItems"] = "2" });

        using var response = await SendAsync(
            HttpMethod.Post,
            ItemsUrl(setup.Member.User.Id, setup.Extra),
            setup.Tenant.AdminSession.AccessToken,
            new { items = new[] { new { productId = ShoppingSeed.Milk }, new { productId = ShoppingSeed.Flour } } });

        await AssertConflictAsync(response, "fridge-full");
        Products(await ReadFridgeAsync(setup, setup.Extra)).ShouldBe([ShoppingSeed.Tomato]);
        (await App.AuditAsync("company.fridge.items-add")).Count.ShouldBe(1); // only the seed add of the setup
    }

    // ---------------------------------------------------------------- refusals

    [Fact]
    public async Task AFridgeOfAnotherMember_IsNotFoundThroughThisMember_AndNothingIsWritten()
    {
        var setup = await StartSetupAsync();
        var colleague = await MemberAsync(setup.Tenant.OrganizationId, RoleLevel.Premium);
        var colleagueMain = await MainFridgeOfAsync(colleague.User.Id, setup.Tenant.AdminSession.AccessToken);

        using var read = await GetAsync($"{FridgesUrl(setup.Member.User.Id)}/{colleagueMain}", setup.Tenant.AdminSession.AccessToken);
        using var add = await SendAsync(
            HttpMethod.Post,
            ItemsUrl(setup.Member.User.Id, colleagueMain),
            setup.Tenant.AdminSession.AccessToken,
            new { items = new[] { new { productId = ShoppingSeed.Milk } } });
        using var unknown = await GetAsync($"{FridgesUrl(setup.Member.User.Id)}/{Guid.NewGuid()}", setup.Tenant.AdminSession.AccessToken);

        await AssertNotFoundAsync(read);
        await AssertNotFoundAsync(add);
        await AssertNotFoundAsync(unknown);
        await using var db = Database.CreateDbContext();
        (await db.UserFridgeItems.AsNoTracking().CountAsync(i => i.FridgeId == colleagueMain, Token)).ShouldBe(0);
    }

    [Fact]
    public async Task EditingTheFridgeOfASoftDeletedMember_Is409_AndTheCompanyAdminsOwnFridgeIsRefused()
    {
        var setup = await StartSetupAsync();
        var ownFridge = await MainFridgeOfAsync(setup.Tenant.Admin.Id, setup.Tenant.AdminSession.AccessToken);
        using var self = await SendAsync(
            HttpMethod.Post,
            ItemsUrl(setup.Tenant.Admin.Id, ownFridge),
            setup.Tenant.AdminSession.AccessToken,
            new { items = new[] { new { productId = ShoppingSeed.Milk } } });
        (await SendAsync(HttpMethod.Delete, UserUrl(setup.Member.User.Id), setup.Tenant.AdminSession.AccessToken)).Dispose();

        using var deleted = await SendAsync(
            HttpMethod.Post,
            ItemsUrl(setup.Member.User.Id, setup.Extra),
            setup.Tenant.AdminSession.AccessToken,
            new { items = new[] { new { productId = ShoppingSeed.Milk } } });

        await AssertForbiddenAsync(self, "cannot-manage-self");
        await AssertConflictAsync(deleted, "user-deleted");
    }

    [Fact]
    public async Task Fridges_CannotBeCreatedRenamedOrDeleted_ThroughTheCompanyTools()
    {
        var setup = await StartSetupAsync();

        using var create = await SendAsync(HttpMethod.Post, FridgesUrl(setup.Member.User.Id), setup.Tenant.AdminSession.AccessToken, new { name = "New" });
        using var rename = await SendAsync(HttpMethod.Patch, $"{FridgesUrl(setup.Member.User.Id)}/{setup.Extra}", setup.Tenant.AdminSession.AccessToken, new { name = "Renamed" });
        using var delete = await SendAsync(HttpMethod.Delete, $"{FridgesUrl(setup.Member.User.Id)}/{setup.Extra}", setup.Tenant.AdminSession.AccessToken);
        using var activate = await SendAsync(HttpMethod.Put, $"{FridgesUrl(setup.Member.User.Id)}/active", setup.Tenant.AdminSession.AccessToken, new { fridgeId = setup.Extra });

        foreach (var response in new[] { create, rename, delete, activate })
        {
            response.StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
        }

        var list = await JsonOkAsync(await GetAsync(FridgesUrl(setup.Member.User.Id), setup.Tenant.AdminSession.AccessToken));
        list.GetProperty("fridges").GetArrayLength().ShouldBe(2);
        list.GetProperty("activeFridgeId").GetGuid().ShouldBe(setup.Main);
    }

    [Fact]
    public async Task TheFridgeAnEditChangedIsWhatTheMemberSeesAfterSwitchingToIt()
    {
        var setup = await StartSetupAsync();
        using var switched = await App.SendAsync(HttpMethod.Put, "/api/v1/me/fridges/active", new { fridgeId = setup.Extra }, setup.Member.Session.AccessToken);
        switched.StatusCode.ShouldBe(HttpStatusCode.OK);

        (await SendAsync(
            HttpMethod.Post,
            ItemsUrl(setup.Member.User.Id, setup.Extra),
            setup.Tenant.AdminSession.AccessToken,
            new { items = new[] { new { productId = ShoppingSeed.Basil } } })).Dispose();

        var own = await JsonOkAsync(await GetAsync("/api/v1/me/fridge?lang=en", setup.Member.Session.AccessToken));
        Products(own).ShouldBe([ShoppingSeed.Tomato, ShoppingSeed.Basil], ignoreOrder: true);
        (await ActiveFridgeOfAsync(setup)).ShouldBe(setup.Extra);
    }
}

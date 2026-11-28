using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// A company admin building a member's shopping list: the picked menus (and a meal-plan range) against the CHOSEN fridge (also a
/// non-active one), quantity-aware (a partial shortfall), into the member's own persisted list; over the cap 409
/// <c>shopping-list-full</c> with nothing written; a preview writes nothing; foreign menus and fridges are 404; audited.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class CompanyShoppingListTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    private sealed record Setup(Tenant Tenant, Member Member, Guid Main, Guid Extra, Guid MenuId);

    /// <summary>
    /// A Premium member whose custom menu "Dinner" is tomato soup (200 g tomato) and creamy pasta (150 g tomato, 300 g flour, 600 ml
    /// milk). The active main fridge holds egg; the extra fridge holds 100 g of tomato.
    /// </summary>
    private async Task<Setup> StartSetupAsync(int? listCap = null)
    {
        var settings = listCap is { } cap ? new Dictionary<string, string?> { ["ShoppingList:MaxItems"] = cap.ToString(System.Globalization.CultureInfo.InvariantCulture) } : null;
        var tenant = await StartTenantAsync(settings);
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Premium);
        await SaveRecipesAsync(member.Session.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta);
        var menuId = await CreateMenuIdAsync(member.Session.AccessToken, "Dinner", (ShoppingSeed.Soup, "starter"), (ShoppingSeed.Pasta, "main"));
        await AddToOwnFridgeAsync(member.Session.AccessToken, ShoppingSeed.Egg);
        var extra = await CreateExtraFridgeAsync(member.Session.AccessToken, "Restaurant 2");
        var main = await MainFridgeOfAsync(member.User.Id, tenant.AdminSession.AccessToken);
        (await SendAsync(
            HttpMethod.Post,
            $"{FridgesUrl(member.User.Id)}/{extra}/items",
            tenant.AdminSession.AccessToken,
            new { items = new[] { new { productId = ShoppingSeed.Tomato, quantity = new { unit = "gram", amount = 100 } } } })).Dispose();
        return new Setup(tenant, member, main, extra, menuId);
    }

    private static string ListOf(Guid userId) => $"{UserUrl(userId)}/shopping-list";

    private static object Body(Guid fridgeId, params Guid[] menus) => new { fridgeId, customMenuIds = menus, savedMenuIds = Array.Empty<Guid>() };

    private async Task<JsonElement> MemberListAsync(Setup setup) =>
        await JsonOkAsync(await GetAsync("/api/v1/me/shopping-list?lang=en", setup.Member.Session.AccessToken));

    private static JsonElement Item(JsonElement list, Guid productId) =>
        list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("productId").GetGuid() == productId);

    private static decimal GramsToBuy(JsonElement previewItem) =>
        previewItem.GetProperty("toBuy").EnumerateArray().Single(q => q.GetProperty("unit").GetString() == "gram").GetProperty("amount").GetDecimal();

    // ---------------------------------------------------------------- preview

    [Fact]
    public async Task ThePreview_UsesTheChosenNonActiveFridge_AndWritesNothing()
    {
        var setup = await StartSetupAsync();

        using var response = await SendAsync(HttpMethod.Post, $"{ListOf(setup.Member.User.Id)}/preview?lang=en", setup.Tenant.AdminSession.AccessToken, Body(setup.Extra, setup.MenuId));

        var preview = await JsonOkAsync(response);
        var tomato = preview.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("productId").GetGuid() == ShoppingSeed.Tomato);
        tomato.GetProperty("coverage").GetString().ShouldBe("partial");
        GramsToBuy(tomato).ShouldBe(250m); // 200 + 150 needed, 100 in the chosen (extra) fridge
        var flour = preview.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("productId").GetGuid() == ShoppingSeed.Flour);
        flour.GetProperty("coverage").GetString().ShouldBe("missing");
        preview.GetProperty("recipeCount").GetInt32().ShouldBe(2);
        preview.GetProperty("currentTotal").GetInt32().ShouldBe(0);
        preview.GetProperty("projectedTotal").GetInt32().ShouldBeGreaterThan(0);
        preview.GetProperty("limit").GetInt32().ShouldBeGreaterThan(0);
        (await MemberListAsync(setup)).GetProperty("totalCount").GetInt32().ShouldBe(0);
        (await App.AuditAsync("company.shopping-list.build")).ShouldBeEmpty();
    }

    [Fact]
    public async Task ThePreviewAgainstTheActiveFridge_DiffersFromTheOneAgainstTheExtraFridge()
    {
        var setup = await StartSetupAsync();

        var onMain = await JsonOkAsync(await SendAsync(HttpMethod.Post, $"{ListOf(setup.Member.User.Id)}/preview?lang=en", setup.Tenant.AdminSession.AccessToken, Body(setup.Main, setup.MenuId)));

        var tomato = onMain.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("productId").GetGuid() == ShoppingSeed.Tomato);
        tomato.GetProperty("coverage").GetString().ShouldBe("missing");
        GramsToBuy(tomato).ShouldBe(350m);
    }

    // ---------------------------------------------------------------- build

    [Fact]
    public async Task TheBuild_PutsTheQuantityAwareMissingProductsOnTheMembersOwnList_AndIsAudited()
    {
        var setup = await StartSetupAsync();

        using var response = await SendAsync(HttpMethod.Post, ListOf(setup.Member.User.Id), setup.Tenant.AdminSession.AccessToken, Body(setup.Extra, setup.MenuId));

        var built = await JsonOkAsync(response);
        built.GetProperty("recipeCount").GetInt32().ShouldBe(2);
        built.GetProperty("skippedCount").GetInt32().ShouldBe(0);
        built.GetProperty("added").GetInt32().ShouldBeGreaterThan(0);
        var list = await MemberListAsync(setup);
        var ids = list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("productId").GetGuid()).ToList();
        ids.ShouldContain(ShoppingSeed.Tomato);
        ids.ShouldContain(ShoppingSeed.Flour);
        ids.ShouldContain(ShoppingSeed.Milk);
        ids.ShouldNotContain(ShoppingSeed.Egg);
        var tomato = Item(list, ShoppingSeed.Tomato).GetProperty("total");
        tomato.GetProperty("unit").GetString().ShouldBe("gram");
        tomato.GetProperty("amount").GetDecimal().ShouldBe(250m);
        var audit = (await AuditDetailsAsync("company.shopping-list.build")).ShouldHaveSingleItem();
        audit.Row.ActorId.ShouldBe(setup.Tenant.Admin.Id);
        audit.Row.TargetId.ShouldBe(setup.Member.User.Id.ToString());
        audit.Details.GetProperty("scope").GetString().ShouldBe("company");
        audit.Details.GetProperty("recipes").GetInt32().ShouldBe(2);
        // The company admin's own list is untouched.
        await using var db = Database.CreateDbContext();
        (await db.ShoppingListItems.AsNoTracking().CountAsync(i => i.UserId == setup.Tenant.Admin.Id, Token)).ShouldBe(0);
    }

    [Fact]
    public async Task AProductTheChosenFridgeCoversInFull_IsNotPutOnTheList()
    {
        var setup = await StartSetupAsync();
        foreach (var (product, amount, unit) in new[] { (ShoppingSeed.Tomato, 400, "gram"), (ShoppingSeed.Flour, 500, "gram"), (ShoppingSeed.Milk, 1000, "millilitre") })
        {
            (await SendAsync(
                HttpMethod.Post,
                $"{FridgesUrl(setup.Member.User.Id)}/{setup.Extra}/items",
                setup.Tenant.AdminSession.AccessToken,
                new { items = new[] { new { productId = product, quantity = new { unit, amount } } } })).Dispose();
        }

        using var response = await SendAsync(HttpMethod.Post, ListOf(setup.Member.User.Id), setup.Tenant.AdminSession.AccessToken, Body(setup.Extra, setup.MenuId));

        var built = await JsonOkAsync(response);
        // To-taste and optional lines (salt, basil) are not quantity-comparable, so they may still be listed; the covered ones never are.
        var ids = (await MemberListAsync(setup)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("productId").GetGuid()).ToList();
        ids.ShouldNotContain(ShoppingSeed.Tomato);
        ids.ShouldNotContain(ShoppingSeed.Flour);
        ids.ShouldNotContain(ShoppingSeed.Milk);
        built.GetProperty("added").GetInt32().ShouldBe(ids.Count);
        built.GetProperty("inFridgeCount").GetInt32().ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task OverTheCap_Is409ShoppingListFull_AndNothingIsWritten()
    {
        var setup = await StartSetupAsync(listCap: 2);

        using var response = await SendAsync(HttpMethod.Post, ListOf(setup.Member.User.Id), setup.Tenant.AdminSession.AccessToken, Body(setup.Extra, setup.MenuId));

        await AssertConflictAsync(response, "shopping-list-full");
        (await MemberListAsync(setup)).GetProperty("totalCount").GetInt32().ShouldBe(0);
        (await App.AuditAsync("company.shopping-list.build")).ShouldBeEmpty();
    }

    [Fact]
    public async Task ThePreview_WarnsWhenTheProjectedTotalPassesTheLimit()
    {
        var setup = await StartSetupAsync(listCap: 2);

        var preview = await JsonOkAsync(await SendAsync(HttpMethod.Post, $"{ListOf(setup.Member.User.Id)}/preview", setup.Tenant.AdminSession.AccessToken, Body(setup.Extra, setup.MenuId)));

        preview.GetProperty("limit").GetInt32().ShouldBe(2);
        preview.GetProperty("projectedTotal").GetInt32().ShouldBeGreaterThan(2);
    }

    [Fact]
    public async Task AMealPlanRange_NeedsThePlanner_AndTheFreeMembersBuildIsRefused()
    {
        var setup = await StartSetupAsync();
        var free = await MemberAsync(setup.Tenant.OrganizationId, RoleLevel.User);
        var freeFridge = await MainFridgeOfAsync(free.User.Id, setup.Tenant.AdminSession.AccessToken);
        var today = Today(App);

        using var response = await SendAsync(
            HttpMethod.Post,
            ListOf(free.User.Id),
            setup.Tenant.AdminSession.AccessToken,
            new { fridgeId = freeFridge, mealPlan = new { from = Iso(today), to = Iso(today.AddDays(2)) } });

        await AssertForbiddenAsync(response, "feature-requires-pro");
    }

    // ---------------------------------------------------------------- refusals

    [Fact]
    public async Task AFridgeOrMenuThatIsNotTheMembers_Is404_AndNothingIsWritten()
    {
        var setup = await StartSetupAsync();
        var colleague = await MemberAsync(setup.Tenant.OrganizationId, RoleLevel.Premium);
        var colleagueFridge = await MainFridgeOfAsync(colleague.User.Id, setup.Tenant.AdminSession.AccessToken);
        await SaveRecipesAsync(colleague.Session.AccessToken, ShoppingSeed.Soup);
        var colleagueMenu = await CreateMenuIdAsync(colleague.Session.AccessToken, "Theirs", (ShoppingSeed.Soup, "main"));

        using var foreignFridge = await SendAsync(HttpMethod.Post, ListOf(setup.Member.User.Id), setup.Tenant.AdminSession.AccessToken, Body(colleagueFridge, setup.MenuId));
        using var foreignMenu = await SendAsync(HttpMethod.Post, ListOf(setup.Member.User.Id), setup.Tenant.AdminSession.AccessToken, Body(setup.Extra, colleagueMenu));

        await AssertNotFoundAsync(foreignFridge);
        await AssertNotFoundAsync(foreignMenu);
        (await MemberListAsync(setup)).GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task AMemberOfAnotherCompany_AndTheCompanyAdminThemselves_AreRefused()
    {
        var setup = await StartSetupAsync();
        var other = await NewTenantAsync("Other Co");
        var foreign = await MemberAsync(other.OrganizationId, RoleLevel.Premium);

        using var outsider = await SendAsync(HttpMethod.Post, ListOf(foreign.User.Id), setup.Tenant.AdminSession.AccessToken, Body(setup.Extra, setup.MenuId));
        using var self = await SendAsync(HttpMethod.Post, ListOf(setup.Tenant.Admin.Id), setup.Tenant.AdminSession.AccessToken, Body(setup.Extra, setup.MenuId));

        await AssertNotFoundAsync(outsider);
        await AssertForbiddenAsync(self, "cannot-manage-self");
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("noFridge")]
    public async Task InvalidBodies_Are400(string kind)
    {
        var setup = await StartSetupAsync();
        object body = kind == "empty"
            ? new { fridgeId = setup.Extra, customMenuIds = Array.Empty<Guid>(), savedMenuIds = Array.Empty<Guid>() }
            : new { fridgeId = Guid.Empty, customMenuIds = new[] { setup.MenuId }, savedMenuIds = Array.Empty<Guid>() };

        using var response = await SendAsync(HttpMethod.Post, ListOf(setup.Member.User.Id), setup.Tenant.AdminSession.AccessToken, body);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}

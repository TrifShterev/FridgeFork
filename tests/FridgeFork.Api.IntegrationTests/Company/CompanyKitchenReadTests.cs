using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// The company admin's read-only view of a member's menus, meal plan and shopping list: it follows the member's plan tier, is
/// limited to the company (404 elsewhere), cannot be written through, and the planner needs Pro or Premium
/// (403 <c>feature-requires-pro</c> for a free member).
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class CompanyKitchenReadTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    private static string MenusOf(Guid userId) => $"{UserUrl(userId)}/menus";

    private static string PlanOf(Guid userId, DateOnly from, DateOnly to) => $"{UserUrl(userId)}/meal-plan?from={Iso(from)}&to={Iso(to)}";

    private async Task<Guid> MemberMenuAsync(Member member, string name)
    {
        await SaveRecipesAsync(member.Session.AccessToken, ShoppingSeed.Soup, ShoppingSeed.Pasta);
        return await CreateMenuIdAsync(member.Session.AccessToken, name, (ShoppingSeed.Soup, "starter"), (ShoppingSeed.Pasta, "main"));
    }

    [Fact]
    public async Task TheCompanyAdmin_SeesTheMembersCustomMenus()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);
        var menuId = await MemberMenuAsync(member, "Dinner");

        var json = await JsonOkAsync(await GetAsync($"{MenusOf(member.User.Id)}?lang=en", tenant.AdminSession.AccessToken));

        json.GetProperty("customMenuCount").GetInt32().ShouldBe(1);
        var menu = json.GetProperty("menus").EnumerateArray().Single(m => m.GetProperty("id").GetGuid() == menuId);
        menu.GetProperty("name").GetString().ShouldBe("Dinner");
        menu.GetProperty("items").GetArrayLength().ShouldBe(2);
    }

    [Fact]
    public async Task TheMenusView_FollowsTheMembersTier_AfterADowngrade()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);
        await MemberMenuAsync(member, "Dinner");

        (await SendAsync(HttpMethod.Put, $"{UserUrl(member.User.Id)}/plan", tenant.AdminSession.AccessToken, new { plan = "user" })).Dispose();

        var json = await JsonOkAsync(await GetAsync(MenusOf(member.User.Id), tenant.AdminSession.AccessToken));
        json.GetProperty("customMenuCount").GetInt32().ShouldBe(0);
        json.GetProperty("hiddenCustomMenuCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task AMemberOfAnotherCompany_IsNotFound_ForMenusPlanAndList()
    {
        var tenant = await StartTenantAsync();
        var other = await NewTenantAsync("Other Co");
        var foreign = await MemberAsync(other.OrganizationId, RoleLevel.Premium);
        var today = Today(App);

        using var menus = await GetAsync(MenusOf(foreign.User.Id), tenant.AdminSession.AccessToken);
        using var plan = await GetAsync(PlanOf(foreign.User.Id, today, today.AddDays(6)), tenant.AdminSession.AccessToken);
        using var list = await GetAsync($"{UserUrl(foreign.User.Id)}/shopping-list", tenant.AdminSession.AccessToken);

        await AssertNotFoundAsync(menus);
        await AssertNotFoundAsync(plan);
        await AssertNotFoundAsync(list);
    }

    [Fact]
    public async Task TheMealPlan_NeedsAPlanThatIncludesThePlanner_403FeatureRequiresPro()
    {
        var tenant = await StartTenantAsync();
        var free = await MemberAsync(tenant.OrganizationId, RoleLevel.User);
        var pro = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);
        var today = Today(App);

        using var forFree = await GetAsync(PlanOf(free.User.Id, today, today.AddDays(6)), tenant.AdminSession.AccessToken);
        using var forPro = await GetAsync(PlanOf(pro.User.Id, today, today.AddDays(6)), tenant.AdminSession.AccessToken);

        await AssertForbiddenAsync(forFree, "feature-requires-pro");
        (await JsonOkAsync(forPro)).GetProperty("entries").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task TheMealPlan_ShowsTheMembersEntries()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Premium);
        await SaveRecipesAsync(member.Session.AccessToken, ShoppingSeed.Soup);
        var today = Today(App);
        await AddEntryOkAsync(member.Session.AccessToken, today.AddDays(1), "dinner", "recipe", ShoppingSeed.Soup);

        var json = await JsonOkAsync(await GetAsync(PlanOf(member.User.Id, today, today.AddDays(6)), tenant.AdminSession.AccessToken));

        json.GetProperty("entries").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task TheMealPlan_IncludesTheMembersEntryTime()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Premium);
        var today = Today(App);
        await AddEntryOkAsync(member.Session.AccessToken, today.AddDays(1), "dinner", "recipe", ShoppingSeed.Soup, time: "19:30:00");

        var json = await JsonOkAsync(await GetAsync(PlanOf(member.User.Id, today, today.AddDays(6)), tenant.AdminSession.AccessToken));

        json.GetProperty("entries").EnumerateArray().ShouldHaveSingleItem().GetProperty("time").GetString().ShouldBe("19:30:00");
    }

    [Fact]
    public async Task Menus_AndThePlan_CannotBeWrittenThroughTheCompanyTools()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Premium);
        var menuId = await MemberMenuAsync(member, "Dinner");
        var today = Today(App);

        using var create = await SendAsync(HttpMethod.Post, MenusOf(member.User.Id), tenant.AdminSession.AccessToken, new { name = "Hack", items = Items((ShoppingSeed.Soup, "main")) });
        using var change = await SendAsync(HttpMethod.Put, $"{MenusOf(member.User.Id)}/{menuId}", tenant.AdminSession.AccessToken, new { name = "Hack", items = Items((ShoppingSeed.Soup, "main")) });
        using var delete = await SendAsync(HttpMethod.Delete, $"{MenusOf(member.User.Id)}/{menuId}", tenant.AdminSession.AccessToken);
        using var entry = await SendAsync(
            HttpMethod.Post,
            $"{UserUrl(member.User.Id)}/meal-plan/entries",
            tenant.AdminSession.AccessToken,
            new { date = Iso(today), slot = "dinner", target = new { kind = "recipe", id = ShoppingSeed.Soup } });

        foreach (var response in new[] { create, change, delete, entry })
        {
            response.StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
        }

        var json = await JsonOkAsync(await GetAsync($"/api/v1/me/menus", member.Session.AccessToken));
        json.GetProperty("customMenuCount").GetInt32().ShouldBe(1);
        json.GetProperty("menus").EnumerateArray().Single(m => m.GetProperty("id").GetGuid() == menuId).GetProperty("name").GetString().ShouldBe("Dinner");
    }

    [Fact]
    public async Task TheShoppingListView_ShowsTheMembersListReadOnly()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);
        using (var add = await App.PostAsync("/api/v1/me/shopping-list/items", new { recipeIds = Array.Empty<Guid>(), productIds = new[] { ShoppingSeed.Milk } }, member.Session.AccessToken))
        {
            add.StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.Created);
        }

        var json = await JsonOkAsync(await GetAsync($"{UserUrl(member.User.Id)}/shopping-list?lang=en", tenant.AdminSession.AccessToken));
        using var write = await SendAsync(HttpMethod.Delete, $"{UserUrl(member.User.Id)}/shopping-list", tenant.AdminSession.AccessToken);

        json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("productId").GetGuid()).ShouldBe([ShoppingSeed.Milk]);
        write.StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
    }
}

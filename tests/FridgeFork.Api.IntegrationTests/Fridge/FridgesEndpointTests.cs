using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Api.IntegrationTests.Spins;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Fridge;

/// <summary>
/// <c>/me/fridges</c> over HTTP: who may call, the plan limits (Free 0, Pro 1, Premium 3), copy without activating,
/// the name rules (case-insensitive, rename to the same name is fine), the main fridge, IDOR as 404, the active fridge
/// (delete falls back to main, activate is idempotent, the item routes follow it), parallel creates at the limit and the
/// hide and restore on a plan change.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class FridgesEndpointTests(SqlServerFixture database) : PlanApiTestBase(database)
{
    private const string Url = "/api/v1/me/fridges";

    private Task<HttpResponseMessage> ListAsync(string? bearer) => App.GetAsync(Url, bearer);

    private Task<HttpResponseMessage> CreateAsync(string? bearer, string name) => App.PostAsync(Url, new { name }, bearer);

    private Task<HttpResponseMessage> RenameAsync(string? bearer, Guid id, string name) =>
        App.SendAsync(HttpMethod.Patch, $"{Url}/{id}", new { name }, bearer);

    private Task<HttpResponseMessage> DeleteAsync(string? bearer, Guid id) =>
        App.SendAsync(HttpMethod.Delete, $"{Url}/{id}", bearer: bearer);

    private Task<HttpResponseMessage> ActivateAsync(string? bearer, Guid id) =>
        App.SendAsync(HttpMethod.Put, $"{Url}/active", new { fridgeId = id }, bearer);

    private async Task<JsonElement> OverviewAsync(string bearer)
    {
        using var response = await ListAsync(bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private async Task<Guid> CreateOkAsync(string bearer, string name)
    {
        using var response = await CreateAsync(bearer, name);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        return (await TestApp.JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static Guid MainOf(JsonElement overview) =>
        overview.GetProperty("fridges").EnumerateArray().Single(f => f.GetProperty("isMain").GetBoolean()).GetProperty("id").GetGuid();

    private static string[] NamesOf(JsonElement overview) =>
        [.. overview.GetProperty("fridges").EnumerateArray().Where(f => !f.GetProperty("isMain").GetBoolean()).Select(f => f.GetProperty("name").GetString()!)];

    private async Task ChangeRoleAsync(Guid user, string role, string superAdminBearer)
    {
        using var response = await App.SendAsync(
            HttpMethod.Put,
            $"/api/v1/admin/users/{user}/role",
            new { role, proExpiresAt = role == "user" ? (DateTimeOffset?)null : App.Clock.GetUtcNow().AddMonths(1) },
            superAdminBearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    private async Task<ApiSession> SuperAdminAsync()
    {
        var admin = await App.CreateUserAsync(Roles.Admin);
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
        {
            (await roles.CreateAsync(new IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
        }

        (await users.AddToRoleAsync((await users.FindByIdAsync(admin.Id.ToString())).ShouldNotBeNull(), Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        return await App.LoginAdminAsync(admin);
    }

    // ---------------------------------------------------------------- access

    [Fact]
    public async Task AGuest_Gets401_OnEveryFridgesRoute()
    {
        await StartSeededAsync();
        var id = Guid.NewGuid();

        using (var list = await ListAsync(null)) { await list.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized"); }
        using (var create = await CreateAsync(null, "Cottage")) { await create.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized"); }
        using (var rename = await RenameAsync(null, id, "Cottage")) { await rename.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized"); }
        using (var delete = await DeleteAsync(null, id)) { await delete.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized"); }
        using (var activate = await ActivateAsync(null, id)) { await activate.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized"); }
    }

    [Fact]
    public async Task AFreeAccount_HasOnlyTheMainFridge_AndCreatingIs403()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.User);

        var overview = await OverviewAsync(session.AccessToken);
        overview.GetProperty("fridges").GetArrayLength().ShouldBe(1);
        overview.GetProperty("extraFridgeLimit").GetInt32().ShouldBe(0);
        overview.GetProperty("activeFridgeId").GetGuid().ShouldBe(MainOf(overview));

        using var create = await CreateAsync(session.AccessToken, "Cottage");
        (await create.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString().ShouldBe("feature-requires-pro");
    }

    // ---------------------------------------------------------------- create, limits, names

    [Fact]
    public async Task AProAccount_CreatesOneCopy_Is201WithALocation_AndTheActiveFridgeDoesNotChange()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var before = await OverviewAsync(session.AccessToken);

        using var response = await CreateAsync(session.AccessToken, "  Cottage  ");

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        response.Headers.Location.ShouldNotBeNull();
        var created = await TestApp.JsonAsync(response);
        created.GetProperty("name").GetString().ShouldBe("Cottage");
        created.GetProperty("isActive").GetBoolean().ShouldBeFalse();
        var after = await OverviewAsync(session.AccessToken);
        after.GetProperty("activeFridgeId").GetGuid().ShouldBe(before.GetProperty("activeFridgeId").GetGuid());
        after.GetProperty("extraFridgeCount").GetInt32().ShouldBe(1);
        after.GetProperty("fridges")[0].GetProperty("isMain").GetBoolean().ShouldBeTrue("the main fridge is listed first");
    }

    [Fact]
    public async Task ACopy_CarriesTheActiveFridgesItems()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        using (var add = await App.PostAsync("/api/v1/me/fridge/items", new { items = new[] { new { productId = ShoppingSeed.Tomato }, new { productId = ShoppingSeed.Milk } } }, session.AccessToken))
        {
            add.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var copy = await CreateOkAsync(session.AccessToken, "Cottage");

        var overview = await OverviewAsync(session.AccessToken);
        overview.GetProperty("fridges").EnumerateArray().Single(f => f.GetProperty("id").GetGuid() == copy).GetProperty("itemCount").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task ASecondExtraFridge_OnPro_Is409SavedLimitReached_OfKindFridge()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        await CreateOkAsync(session.AccessToken, "Cottage");

        using var second = await CreateAsync(session.AccessToken, "Boat");

        var problem = await second.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("code").GetString().ShouldBe("saved-limit-reached");
        problem.GetProperty("kind").GetString().ShouldBe("fridge");
        problem.GetProperty("limit").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task APremiumAccount_MayHaveThree_AndTheFourthIs409()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Premium);
        await CreateOkAsync(session.AccessToken, "One");
        await CreateOkAsync(session.AccessToken, "Two");
        await CreateOkAsync(session.AccessToken, "Three");

        using var fourth = await CreateAsync(session.AccessToken, "Four");

        (await fourth.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("saved-limit-reached");
    }

    [Fact]
    public async Task ParallelCreates_AtALimitOfOne_LeaveExactlyOneFridge()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);

        var gate = new TaskCompletionSource();
        var calls = Enumerable.Range(0, 6).Select(async i =>
        {
            await gate.Task;
            using var response = await CreateAsync(session.AccessToken, $"Fridge {i}");
            return response.StatusCode;
        }).ToArray();
        gate.SetResult();
        var statuses = await Task.WhenAll(calls);

        statuses.Count(s => s == HttpStatusCode.Created).ShouldBe(1);
        statuses.Count(s => s == HttpStatusCode.Conflict).ShouldBe(5);
        (await OverviewAsync(session.AccessToken)).GetProperty("extraFridgeCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task ADuplicateName_IsRefused_ButOnlyAgainstVisibleExtraFridges_CaseAndAccentInsensitive()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Premium);
        var first = await CreateOkAsync(session.AccessToken, "Café");

        using (var same = await CreateAsync(session.AccessToken, "CAFE"))
        {
            (await same.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("fridge-name-taken");
        }

        using (var sameRename = await RenameAsync(session.AccessToken, first, "Café"))
        {
            sameRename.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var second = await CreateOkAsync(session.AccessToken, "Boat");
        using (var clash = await RenameAsync(session.AccessToken, second, "cafe"))
        {
            (await clash.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("fridge-name-taken");
        }
    }

    public static TheoryData<string> BadNames => new() { "", "   ", new string('x', 41), "two\nlines", "bidi‮evil" };

    [Theory]
    [MemberData(nameof(BadNames))]
    public async Task ABadName_Is400(string name)
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);

        using var response = await CreateAsync(session.AccessToken, name);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ---------------------------------------------------------------- the main fridge and other users' fridges

    [Fact]
    public async Task TheMainFridge_CannotBeRenamedOrDeleted()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var main = MainOf(await OverviewAsync(session.AccessToken));

        using (var rename = await RenameAsync(session.AccessToken, main, "Mine")) { (await rename.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("main-fridge"); }
        using (var delete = await DeleteAsync(session.AccessToken, main)) { (await delete.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("main-fridge"); }
    }

    [Fact]
    public async Task AnotherUsersFridge_Is404_OnRenameDeleteAndActivate_AndNothingChanges()
    {
        await StartSeededAsync();
        var (_, owner) = await SignedInAsync(RoleLevel.Pro);
        var (_, intruder) = await SignedInAsync(RoleLevel.Pro);
        var theirs = await CreateOkAsync(owner.AccessToken, "Cottage");

        using (var rename = await RenameAsync(intruder.AccessToken, theirs, "Mine")) { rename.StatusCode.ShouldBe(HttpStatusCode.NotFound); }
        using (var delete = await DeleteAsync(intruder.AccessToken, theirs)) { delete.StatusCode.ShouldBe(HttpStatusCode.NotFound); }
        using (var activate = await ActivateAsync(intruder.AccessToken, theirs)) { activate.StatusCode.ShouldBe(HttpStatusCode.NotFound); }

        NamesOf(await OverviewAsync(owner.AccessToken)).ShouldBe(["Cottage"]);
        (await OverviewAsync(intruder.AccessToken)).GetProperty("extraFridgeCount").GetInt32().ShouldBe(0);
    }

    // ---------------------------------------------------------------- the active fridge

    [Fact]
    public async Task Activating_IsIdempotent_AndTheItemRoutesFollowTheActiveFridge()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var main = MainOf(await OverviewAsync(session.AccessToken));
        var cottage = await CreateOkAsync(session.AccessToken, "Cottage");

        for (var i = 0; i < 2; i++)
        {
            using var activate = await ActivateAsync(session.AccessToken, cottage);
            activate.StatusCode.ShouldBe(HttpStatusCode.OK);
            (await TestApp.JsonAsync(activate)).GetProperty("activeFridgeId").GetGuid().ShouldBe(cottage);
        }

        using (var add = await App.PostAsync("/api/v1/me/fridge/items", new { items = new[] { new { productId = ShoppingSeed.Egg } } }, session.AccessToken)) { add.StatusCode.ShouldBe(HttpStatusCode.OK); }

        var overview = await OverviewAsync(session.AccessToken);
        ItemCount(overview, cottage).ShouldBe(1);
        ItemCount(overview, main).ShouldBe(0);

        using (var back = await ActivateAsync(session.AccessToken, main)) { back.StatusCode.ShouldBe(HttpStatusCode.OK); }
        using var fridge = await App.GetAsync("/api/v1/me/fridge?lang=en", session.AccessToken);
        (await TestApp.JsonAsync(fridge)).GetProperty("items").GetArrayLength().ShouldBe(0, "the main fridge is read now");
    }

    private static int ItemCount(JsonElement overview, Guid id) =>
        overview.GetProperty("fridges").EnumerateArray().Single(f => f.GetProperty("id").GetGuid() == id).GetProperty("itemCount").GetInt32();

    [Fact]
    public async Task DeletingTheActiveFridge_MakesTheMainFridgeActive()
    {
        await StartSeededAsync();
        var (_, session) = await SignedInAsync(RoleLevel.Pro);
        var main = MainOf(await OverviewAsync(session.AccessToken));
        var cottage = await CreateOkAsync(session.AccessToken, "Cottage");
        using (await ActivateAsync(session.AccessToken, cottage)) { }

        using (var delete = await DeleteAsync(session.AccessToken, cottage)) { delete.StatusCode.ShouldBe(HttpStatusCode.NoContent); }

        var overview = await OverviewAsync(session.AccessToken);
        overview.GetProperty("activeFridgeId").GetGuid().ShouldBe(main);
        overview.GetProperty("fridges").EnumerateArray().Count(f => f.GetProperty("isActive").GetBoolean()).ShouldBe(1);
        overview.GetProperty("extraFridgeCount").GetInt32().ShouldBe(0);
    }

    // ---------------------------------------------------------------- plan changes (the plan sync)

    [Fact]
    public async Task ADowngrade_HidesTheExtraFridges_AndMakesMainActive_AnUpgradeRestoresThemInactive()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Premium);
        var main = MainOf(await OverviewAsync(session.AccessToken));
        var cottage = await CreateOkAsync(session.AccessToken, "Cottage");
        await CreateOkAsync(session.AccessToken, "Boat");
        using (await ActivateAsync(session.AccessToken, cottage)) { }

        await ChangeRoleAsync(user.Id, "user", superAdmin.AccessToken);
        var downgraded = await App.LoginAsync(user);
        var hidden = await OverviewAsync(downgraded.AccessToken);

        hidden.GetProperty("fridges").GetArrayLength().ShouldBe(1);
        hidden.GetProperty("hiddenCount").GetInt32().ShouldBe(2);
        hidden.GetProperty("activeFridgeId").GetGuid().ShouldBe(main);

        await ChangeRoleAsync(user.Id, "premium", superAdmin.AccessToken);
        var upgraded = await App.LoginAsync(user);
        var back = await OverviewAsync(upgraded.AccessToken);

        back.GetProperty("hiddenCount").GetInt32().ShouldBe(0);
        back.GetProperty("extraFridgeCount").GetInt32().ShouldBe(2);
        back.GetProperty("activeFridgeId").GetGuid().ShouldBe(main, "restored fridges come back inactive");
    }

    [Fact]
    public async Task AHiddenFridge_Is404_ToActivate()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Pro);
        var cottage = await CreateOkAsync(session.AccessToken, "Cottage");
        await ChangeRoleAsync(user.Id, "user", superAdmin.AccessToken);
        var downgraded = await App.LoginAsync(user);

        using var activate = await ActivateAsync(downgraded.AccessToken, cottage);

        activate.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await using var db = Database.CreateDbContext();
        (await db.Fridges.CountAsync(f => f.UserId == user.Id, Token)).ShouldBe(2, "the hidden fridge is kept, not deleted");
    }
}

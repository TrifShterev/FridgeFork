using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.ShoppingBasket;

/// <summary>
/// The Smart Shopping Basket's personal data: <c>GET /me/export</c> holds the caller's remembered shops and the grants made
/// directly to them (never organization grants, never other users), and a permanent erase removes them.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class BasketPrivacyTests(SqlServerFixture database) : BasketTestBase(database)
{
    private async Task<JsonElement> ExportBasketAsync(string token)
    {
        using var response = await App.GetAsync("/api/v1/me/export?lang=en", token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var text = await response.Content.ReadAsStringAsync(Token);
        using var document = JsonDocument.Parse(text);
        var data = document.RootElement.GetProperty("data");
        data.TryGetProperty("shoppingBasket", out var basket).ShouldBeTrue("the export holds a 'shoppingBasket' section: " + text[..Math.Min(text.Length, 400)]);
        return basket.Clone();
    }

    [Fact]
    public async Task Export_HoldsThePreferencesAndTheDirectGrants_OfTheCallerOnly()
    {
        await StartBasketAsync();
        var fiShop = await AddRetailerAsync("fi-a", "FI", name: "Finnish Shop");
        await AddRetailerAsync("bg-a", "BG", language: Language.Bg, name: "Bulgarian Shop");
        var secret = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted, name: "Secret Shop");
        var orgOnly = await AddRetailerAsync("org-only", visibility: RetailerVisibility.Restricted, name: "Org Only Shop");
        var org = await OrganizationAsync();
        var (user, session) = await MemberAsync(org);
        var (other, otherSession) = await AccountAsync();
        await GrantUserAsync(secret, user.Id, "customer no. 42");
        await GrantOrganizationAsync(orgOnly, org);
        using (await PreferAsync(session.AccessToken, "fi-a")) { }
        using (await PreferAsync(session.AccessToken, "bg-a")) { }
        await GrantUserAsync(secret, other.Id, "someone else");
        using (await PreferAsync(otherSession.AccessToken, "fi-a")) { }
        fiShop.ShouldNotBe(Guid.Empty);

        var basket = await ExportBasketAsync(session.AccessToken);

        var preferences = basket.GetProperty("preferences").EnumerateArray().ToList();
        preferences.Select(p => p.GetProperty("countryCode").GetString()).ShouldBe(["BG", "FI"]);
        preferences.Select(p => p.GetProperty("retailerCode").GetString()).ShouldBe(["bg-a", "fi-a"]);
        preferences.Select(p => p.GetProperty("retailerName").GetString()).ShouldBe(["Bulgarian Shop", "Finnish Shop"]);
        var grants = basket.GetProperty("grants").EnumerateArray().ToList();
        grants.Count.ShouldBe(1, "organization grants are the organization's data");
        grants[0].GetProperty("retailerCode").GetString().ShouldBe("secret");
        grants[0].GetProperty("note").GetString().ShouldBe("customer no. 42");
        var text = basket.GetRawText();
        text.ShouldNotContain("someone else");
        text.ShouldNotContain("org-only");
        text.ShouldNotContain(other.Id.ToString(), Case.Insensitive);
        text.ShouldNotContain("grantedBy", Case.Insensitive);
    }

    [Fact]
    public async Task Export_OfAnAccountWithNoBasketData_HasEmptySections()
    {
        await StartBasketAsync();
        var (_, session) = await AccountAsync();

        var basket = await ExportBasketAsync(session.AccessToken);

        basket.GetProperty("preferences").GetArrayLength().ShouldBe(0);
        basket.GetProperty("grants").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task PermanentErase_RemovesThePreferencesAndTheDirectGrants_ButNotOtherUsersOrOrganizationGrants()
    {
        await StartBasketAsync();
        var (_, superAdmin) = await AdminAsync(superAdmin: true);
        var shop = await AddRetailerAsync("fi-a");
        var secret = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        var org = await OrganizationAsync();
        var (target, targetSession) = await AccountAsync();
        var (other, otherSession) = await AccountAsync();
        await GrantUserAsync(secret, target.Id);
        await GrantUserAsync(secret, other.Id);
        await GrantOrganizationAsync(secret, org);
        using (await PreferAsync(targetSession.AccessToken, "fi-a")) { }
        using (await PreferAsync(otherSession.AccessToken, "fi-a")) { }
        using (await App.SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{target.Id}", bearer: superAdmin.AccessToken)) { }

        using var erased = await App.SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{target.Id}/permanent", bearer: superAdmin.AccessToken);

        erased.StatusCode.ShouldBe(HttpStatusCode.NoContent, await erased.Content.ReadAsStringAsync(Token));
        (await WithDbAsync(db => db.UserShoppingPreferences.CountAsync(p => p.UserId == target.Id, Token))).ShouldBe(0);
        (await WithDbAsync(db => db.RetailerAccessGrants.CountAsync(g => g.UserId == target.Id, Token))).ShouldBe(0);
        (await WithDbAsync(db => db.UserShoppingPreferences.CountAsync(p => p.UserId == other.Id, Token))).ShouldBe(1);
        (await WithDbAsync(db => db.RetailerAccessGrants.CountAsync(Token))).ShouldBe(2, "the other user's and the organization's grants stay");
        (await WithDbAsync(db => db.Retailers.CountAsync(r => r.Id == shop || r.Id == secret, Token))).ShouldBe(2);
    }
}

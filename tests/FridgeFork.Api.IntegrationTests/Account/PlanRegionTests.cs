using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// The price region over the wire (plans + pricing update, plan 3.3): <c>GET /plans</c> by account or by request language,
/// the region stored at registration, a profile edit leaving it alone, <c>PUT /admin/users/{id}/price-region</c> with its
/// audit row and ladder rules, and <c>shopTheForkEnabled</c> for guests and signed-in users.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class PlanRegionTests(SqlServerFixture database) : AccountTestBase(database)
{
    private const string PlansUrl = "/api/v1/plans";

    private async Task<JsonElement> PlansAsync(string query = "", string? bearer = null, string? acceptLanguage = null)
    {
        using var response = await App.GetAsync(PlansUrl + query, bearer, acceptLanguage is null ? null : new Dictionary<string, string> { ["Accept-Language"] = acceptLanguage });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private static decimal ProMonthly(JsonElement plans) => plans.GetProperty("proMonthly").GetProperty("price").GetDecimal();

    // ---------------------------------------------------------------- the response

    [Fact]
    public async Task Plans_AreGrossEuropePrices_WithTheTrialAndTheFourPlans_ForAGuestWithNoLanguage()
    {
        await StartAccountAsync();

        var plans = await PlansAsync();

        plans.GetProperty("region").GetString().ShouldBe("europe");
        plans.GetProperty("pricesIncludeVat").GetBoolean().ShouldBeTrue();
        plans.GetProperty("trialDays").GetInt32().ShouldBe(7);
        plans.GetProperty("currency").GetString().ShouldBe("EUR");
        ProMonthly(plans).ShouldBe(4.99m);
        plans.GetProperty("proYearly").GetProperty("price").GetDecimal().ShouldBe(49.99m);
        plans.GetProperty("proYearly").GetProperty("savePercent").GetInt32().ShouldBe(17);
        plans.GetProperty("premiumMonthly").GetProperty("price").GetDecimal().ShouldBe(8.99m);
        plans.GetProperty("premiumYearly").GetProperty("price").GetDecimal().ShouldBe(89.99m);
        plans.GetProperty("businessMonthly").GetProperty("price").GetDecimal().ShouldBe(99.99m);
        plans.GetProperty("businessYearly").GetProperty("price").GetDecimal().ShouldBe(999m);
        plans.TryGetProperty("canWebSearch", out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData("?lang=bg")]
    public async Task OnlyTheBusinessPrices_AreListedExcludingVat(string query)
    {
        await StartAccountAsync();

        var plans = await PlansAsync(query);

        foreach (var name in new[] { "proMonthly", "proYearly", "premiumMonthly", "premiumYearly" })
        {
            plans.GetProperty(name).GetProperty("taxInclusive").GetBoolean().ShouldBeTrue(name);
        }

        foreach (var name in new[] { "businessMonthly", "businessYearly" })
        {
            plans.GetProperty(name).GetProperty("taxInclusive").GetBoolean().ShouldBeFalse(name);
        }

        plans.GetProperty("pricesIncludeVat").GetBoolean().ShouldBeTrue("kept for Pro and Premium");
    }

    [Fact]
    public async Task Plans_ReportTheLimitsOfEveryPlan_IncludingBusiness()
    {
        await StartAccountAsync();

        var limits = (await PlansAsync()).GetProperty("limits");

        limits.GetProperty("pro").GetProperty("recipeSpins").GetInt32().ShouldBe(9);
        limits.GetProperty("pro").GetProperty("menuSpins").GetInt32().ShouldBe(9);
        limits.GetProperty("pro").GetProperty("savedRecipes").GetInt32().ShouldBe(49);
        limits.GetProperty("pro").GetProperty("savedMenus").GetInt32().ShouldBe(49);
        limits.GetProperty("pro").GetProperty("customMenus").GetInt32().ShouldBe(19);
        limits.GetProperty("pro").GetProperty("cookbooks").GetInt32().ShouldBe(19);
        limits.GetProperty("pro").GetProperty("plannerDaysAhead").GetInt32().ShouldBe(14);
        limits.GetProperty("pro").GetProperty("extraFridges").GetInt32().ShouldBe(1);
        limits.GetProperty("pro").GetProperty("snapPhotos").GetInt32().ShouldBe(9);
        limits.GetProperty("premium").GetProperty("recipeSpins").ValueKind.ShouldBe(JsonValueKind.Null);
        limits.GetProperty("premium").GetProperty("savedRecipes").GetInt32().ShouldBe(99);
        var business = limits.GetProperty("business");
        foreach (var name in new[] { "recipeSpins", "menuSpins", "savedRecipes", "savedMenus", "snapPhotos", "customMenus", "cookbooks", "extraFridges" })
        {
            business.GetProperty(name).ValueKind.ShouldBe(JsonValueKind.Null, name);
        }

        business.GetProperty("plannerDaysAhead").GetInt32().ShouldBe(366);
    }

    // ---------------------------------------------------------------- guests

    [Theory]
    [InlineData("?lang=bg", "bulgaria", 2.99)]
    [InlineData("?lang=en", "europe", 4.99)]
    [InlineData("?lang=fi", "europe", 4.99)]
    [InlineData("?country=BG", "bulgaria", 2.99)]
    [InlineData("?country=bg&lang=en", "bulgaria", 2.99)]
    [InlineData("?country=FI&lang=bg", "europe", 4.99)]
    public async Task AGuest_GetsTheRegionOfTheCountry_ElseOfTheLanguage(string query, string region, double price)
    {
        await StartAccountAsync();

        var plans = await PlansAsync(query);

        plans.GetProperty("region").GetString().ShouldBe(region);
        ProMonthly(plans).ShouldBe((decimal)price);
    }

    [Fact]
    public async Task AGuest_WithABulgarianAcceptLanguageHeaderOnly_GetsBulgaria()
    {
        await StartAccountAsync();

        var plans = await PlansAsync(acceptLanguage: "bg");

        plans.GetProperty("region").GetString().ShouldBe("bulgaria");
    }

    [Theory]
    [InlineData("?country=")]
    [InlineData("?country=B")]
    [InlineData("?country=BGR")]
    [InlineData("?country=1G")]
    public async Task ABadCountry_Is400(string query)
    {
        await StartAccountAsync();

        using var response = await App.GetAsync(PlansUrl + query);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("country");
    }

    // ---------------------------------------------------------------- signed-in callers

    [Theory]
    [InlineData("?country=FI&lang=en")]
    [InlineData("?lang=en")]
    [InlineData("?lang=fi")]
    public async Task ASignedInBulgarianAccount_AlwaysGetsBulgaria_WhateverTheCountryOrLanguage(string query)
    {
        await StartAccountAsync();
        var bg = await RegisterAsync(change: body => body["countryCode"] = "BG");

        var plans = await PlansAsync(query, bg.AccessToken);

        plans.GetProperty("region").GetString().ShouldBe("bulgaria");
        ProMonthly(plans).ShouldBe(2.99m);
    }

    [Theory]
    [InlineData("?lang=bg")]
    [InlineData("?country=BG&lang=bg")]
    public async Task ASignedInEuropeAccount_BrowsingInBulgarian_StillGetsEurope(string query)
    {
        await StartAccountAsync();
        var fi = await RegisterAsync(change: body => body["countryCode"] = "FI");

        var plans = await PlansAsync(query, fi.AccessToken);

        plans.GetProperty("region").GetString().ShouldBe("europe");
        ProMonthly(plans).ShouldBe(4.99m);
    }

    // ---------------------------------------------------------------- the region stored at registration

    [Theory]
    [InlineData("BG", PriceRegion.Bulgaria)]
    [InlineData("bg", PriceRegion.Bulgaria)]
    [InlineData("FI", PriceRegion.Europe)]
    [InlineData("DE", PriceRegion.Europe)]
    public async Task Registration_SetsThePriceRegionFromTheCountry(string country, PriceRegion expected)
    {
        await StartAccountAsync();

        var registered = await RegisterAsync(change: body => body["countryCode"] = country);

        (await StoredUserAsync(registered.UserId)).PriceRegion.ShouldBe(expected);
    }

    [Fact]
    public async Task AProfileEdit_NeverChangesThePriceRegion()
    {
        await StartAccountAsync();
        var bg = await RegisterAsync(change: body => body["countryCode"] = "BG");

        using var put = await PutAsync(
            "/api/v1/me/profile",
            new { displayName = "Ann", phone = "+359881234567", addressLine = (string?)null, city = (string?)null, postCode = (string?)null, countryCode = "FI" },
            bg.AccessToken);
        put.StatusCode.ShouldBe(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Token));

        var stored = await StoredUserAsync(bg.UserId);
        stored.CountryCode.ShouldBe("FI");
        stored.PriceRegion.ShouldBe(PriceRegion.Bulgaria);
        (await PlansAsync(bearer: bg.AccessToken)).GetProperty("region").GetString().ShouldBe("bulgaria");
    }

    // ---------------------------------------------------------------- PUT /admin/users/{id}/price-region

    private async Task<(Guid Id, ApiSession Admin)> TargetWithAdminAsync(string country = "FI")
    {
        var target = await RegisterAsync(change: body => body["countryCode"] = country);
        var admin = await App.CreateUserAsync(Roles.Admin);
        return (target.UserId, await App.LoginAdminAsync(admin));
    }

    private Task<HttpResponseMessage> SetRegionAsync(Guid id, string region, string bearer) =>
        App.SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{id}/price-region", new { region }, bearer);

    [Fact]
    public async Task AnAdmin_ChangesTheRegion_TheNextPlansCallFollows_AndOneAuditRowIsWritten()
    {
        await StartAccountAsync();
        var (id, admin) = await TargetWithAdminAsync("FI");
        var target = await LoginAsRegisteredAsync(id);

        using var response = await SetRegionAsync(id, "bulgaria", admin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(response)).GetProperty("priceRegion").GetString().ShouldBe("bulgaria");
        (await StoredUserAsync(id)).PriceRegion.ShouldBe(PriceRegion.Bulgaria);
        (await PlansAsync(bearer: target)).GetProperty("region").GetString().ShouldBe("bulgaria");
        var audit = await WithDbAsync(db => db.AuditLogs.AsNoTracking().Where(a => a.Action == "users.price-region" && a.TargetId == id.ToString()).ToListAsync(Token));
        audit.Count.ShouldBe(1);
        audit[0].DetailsJson.ShouldNotBeNull().ShouldContain("europe");
        audit[0].DetailsJson!.ShouldContain("bulgaria");
    }

    [Fact]
    public async Task TheSameRegion_ChangesNothing_AndWritesNoAuditRow()
    {
        await StartAccountAsync();
        var (id, admin) = await TargetWithAdminAsync("FI");

        using var response = await SetRegionAsync(id, "europe", admin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "users.price-region", Token))).ShouldBe(0);
    }

    [Fact]
    public async Task AnAdmin_CannotChangeTheirOwnRegion_Or_AnAdminsRegion()
    {
        await StartAccountAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var other = await App.CreateUserAsync(Roles.Admin);
        var session = await App.LoginAdminAsync(admin);

        using var self = await SetRegionAsync(admin.Id, "bulgaria", session.AccessToken);
        using var peer = await SetRegionAsync(other.Id, "bulgaria", session.AccessToken);

        self.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        peer.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AnUnknownUser_Is404_AnInvalidRegion_Is400_AndAPlainUserIsRefused()
    {
        await StartAccountAsync();
        var (id, admin) = await TargetWithAdminAsync();
        var plain = await RegisterAsync();

        using var missing = await SetRegionAsync(Guid.NewGuid(), "bulgaria", admin.AccessToken);
        using var invalid = await SetRegionAsync(id, "mars", admin.AccessToken);
        using var forbidden = await SetRegionAsync(id, "bulgaria", plain.AccessToken);
        using var guest = await App.SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{id}/price-region", new { region = "bulgaria" });

        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---------------------------------------------------------------- Shop the Fork

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public async Task ShopTheForkEnabled_FollowsTheGlobalSwitch_ForAGuestAndForASignedInUser(string enabled)
    {
        await StartAccountAsync(new Dictionary<string, string?> { ["ShoppingBasket:Enabled"] = enabled });
        var user = await RegisterAsync();

        var guest = await PlansAsync();
        var signedIn = await PlansAsync(bearer: user.AccessToken);

        guest.GetProperty("shopTheForkEnabled").GetBoolean().ShouldBe(bool.Parse(enabled));
        signedIn.GetProperty("shopTheForkEnabled").GetBoolean().ShouldBe(bool.Parse(enabled));
    }

    // ---------------------------------------------------------------- helpers

    private async Task<string> LoginAsRegisteredAsync(Guid userId)
    {
        // The account was made by RegisterAsync with StrongPassword; find its e-mail and sign in again.
        var email = (await StoredUserAsync(userId)).Email!;
        using var response = await App.LoginRawAsync(email, StrongPassword);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return (await TestApp.JsonAsync(response)).GetProperty("session").GetProperty("accessToken").GetString()!;
    }
}

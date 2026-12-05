using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.ShoppingBasket;

/// <summary>
/// <c>/admin/retailers</c>: who may call it, create/update/disable (never delete), the validation of every field, the audit
/// rows, the grants (by e-mail, id or organization; duplicates; revoke) and the organization picker.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class AdminRetailerApiTests(SqlServerFixture database) : BasketTestBase(database)
{
    private static object Body(
        string code = "new-shop",
        string name = "New Shop",
        string country = "FI",
        string kind = "consumer",
        string visibility = "public",
        bool enabled = true,
        int? sort = null,
        string? home = null,
        string? search = null,
        string? product = null,
        string lang = "fi")
    {
        home ??= $"https://{HostOf(code.ToLowerInvariant().Trim())}/";
        search ??= $"https://{HostOf(code.ToLowerInvariant().Trim())}/search?q={{q}}";
        return new
        {
            code,
            name,
            countryCode = country,
            kind,
            visibility,
            isEnabled = enabled,
            sortOrder = sort,
            homeUrl = home,
            searchUrlTemplate = search,
            productUrlTemplate = product,
            searchLanguage = lang,
        };
    }

    private Task<HttpResponseMessage> CreateAsync(string token, object body) => App.PostAsync(AdminRetailersUrl, body, token);

    private Task<HttpResponseMessage> UpdateAsync(string token, Guid id, object body) =>
        App.SendAsync(HttpMethod.Put, $"{AdminRetailersUrl}/{id}", body, token);

    private async Task<JsonElement> CreateOkAsync(string token, object body)
    {
        using var response = await CreateAsync(token, body);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private Task<HttpResponseMessage> GrantAsync(string token, Guid retailer, object body) =>
        App.PostAsync($"{AdminRetailersUrl}/{retailer}/grants", body, token);

    private async Task<JsonElement> GrantOkAsync(string token, Guid retailer, object body)
    {
        using var response = await GrantAsync(token, retailer, body);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response) =>
        (await TestApp.JsonAsync(response)).GetProperty("code").GetString();

    // ---------------------------------------------------------------- who may call

    [Fact]
    public async Task Guests_Get401_Users_AndPros_Get403_OnEveryAdminRetailerRoute()
    {
        await StartBasketAsync();
        var retailer = await AddRetailerAsync("shop-a");
        var (_, user) = await AccountAsync(Roles.User);
        var (_, pro) = await AccountAsync(Roles.Pro);
        var routes = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Get, AdminRetailersUrl, null),
            (HttpMethod.Get, $"{AdminRetailersUrl}/{retailer}", null),
            (HttpMethod.Post, AdminRetailersUrl, Body()),
            (HttpMethod.Put, $"{AdminRetailersUrl}/{retailer}", Body("shop-a")),
            (HttpMethod.Get, $"{AdminRetailersUrl}/{retailer}/grants", null),
            (HttpMethod.Post, $"{AdminRetailersUrl}/{retailer}/grants", new { organizationId = Guid.NewGuid() }),
            (HttpMethod.Delete, $"{AdminRetailersUrl}/{retailer}/grants/{Guid.NewGuid()}", null),
            (HttpMethod.Get, $"{AdminRetailersUrl}/organization-options", null),
            (HttpMethod.Get, "/api/v1/admin/shop-hints", null),
            (HttpMethod.Put, $"/api/v1/admin/products/{ShoppingList.ShoppingSeed.Tomato}/shop-hints", new { lang = "fi", approve = true }),
        };

        foreach (var (method, path, body) in routes)
        {
            using var guest = await App.SendAsync(method, path, body);
            using var asUser = await App.SendAsync(method, path, body, user.AccessToken);
            using var asPro = await App.SendAsync(method, path, body, pro.AccessToken);
            guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"{method} {path} guest");
            asUser.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {path} user");
            asPro.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {path} pro");
        }
    }

    [Fact]
    public async Task EveryAdminAnswer_IsNoStore()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        using var list = await App.GetAsync(AdminRetailersUrl, admin.AccessToken);
        using var missing = await App.GetAsync($"{AdminRetailersUrl}/{Guid.NewGuid()}", admin.AccessToken);

        list.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store", Case.Insensitive);
        missing.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store", Case.Insensitive);
    }

    // ---------------------------------------------------------------- create

    [Fact]
    public async Task Create_Returns201WithLocation_NormalisesCodeAndCountry_AndSetsCapabilities()
    {
        await StartBasketAsync();
        var (admin, session) = await AdminAsync();

        using var response = await CreateAsync(session.AccessToken, Body("New-Shop", " New Shop  ", "fi"));

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(response);
        response.Headers.Location!.ToString().ShouldEndWith("/admin/retailers/" + json.GetProperty("id").GetGuid());
        json.GetProperty("code").GetString().ShouldBe("new-shop");
        json.GetProperty("name").GetString().ShouldBe("New Shop");
        json.GetProperty("countryCode").GetString().ShouldBe("FI");
        json.GetProperty("kind").GetString().ShouldBe("consumer");
        json.GetProperty("visibility").GetString().ShouldBe("public");
        json.GetProperty("isEnabled").GetBoolean().ShouldBeTrue();
        json.GetProperty("sortOrder").GetInt32().ShouldBe(0);
        json.GetProperty("grantCount").GetInt32().ShouldBe(0);
        json.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).ShouldBe(["searchLink"]);
        json.GetProperty("productUrlTemplate").ValueKind.ShouldBe(JsonValueKind.Null);
        var audit = (await App.AuditAsync("retailers.create")).ShouldHaveSingleItem();
        audit.ActorId.ShouldBe(admin.Id);
        audit.TargetType.ShouldBe("Retailer");
        audit.TargetId.ShouldBe(json.GetProperty("id").GetString());
        audit.DetailsJson.ShouldNotBeNull().ShouldContain("new-shop");
    }

    [Fact]
    public async Task Create_WithAProductTemplate_AddsTheProductLinkCapability()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        var json = await CreateOkAsync(admin.AccessToken, Body("rich", product: "https://rich.e2e.test/p/{q}"));

        json.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).ShouldBe(["searchLink", "productLink"]);
        json.GetProperty("productUrlTemplate").GetString().ShouldBe("https://rich.e2e.test/p/{q}");
    }

    [Fact]
    public async Task Create_ARestrictedWholesaleRetailer_IsStoredAsGiven_AndInvisibleToShoppers()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var (_, pro) = await AccountAsync();

        var json = await CreateOkAsync(admin.AccessToken, Body("whole", kind: "wholesale", visibility: "restricted", sort: 30));

        json.GetProperty("kind").GetString().ShouldBe("wholesale");
        json.GetProperty("visibility").GetString().ShouldBe("restricted");
        json.GetProperty("sortOrder").GetInt32().ShouldBe(30);
        CodesOf(await RetailersOkAsync(pro.AccessToken, "FI")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Create_ACodeThatIsTaken_Is409_RetailerCodeTaken_InAnyCase_AndWritesNothingNew()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await CreateOkAsync(admin.AccessToken, Body("dup"));

        using var same = await CreateAsync(admin.AccessToken, Body("dup", home: "https://dup.e2e.test/", search: "https://dup.e2e.test/s?q={q}"));
        using var upper = await CreateAsync(admin.AccessToken, Body("DUP", home: "https://dup.e2e.test/", search: "https://dup.e2e.test/s?q={q}"));

        foreach (var response in new[] { same, upper })
        {
            var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
            problem.GetProperty("code").GetString().ShouldBe("retailer-code-taken");
        }

        (await WithDbAsync(db => db.Retailers.CountAsync(Token))).ShouldBe(1);
        (await App.AuditAsync("retailers.create")).Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("code", "a--b")]
    [InlineData("code", "")]
    [InlineData("code", "has space")]
    [InlineData("name", "")]
    [InlineData("name", "two\nlines")]
    [InlineData("country", "FIN")]
    [InlineData("country", "F")]
    [InlineData("sort", "-1")]
    [InlineData("sort", "10001")]
    [InlineData("home", "http://shop.e2e.test/")]
    [InlineData("home", "https://user:pw@shop.e2e.test/")]
    [InlineData("home", "https://shop.e2e.test/#frag")]
    [InlineData("home", "https://shop.example.com/")]
    [InlineData("search", "https://shop.e2e.test/search")]
    [InlineData("search", "https://shop.e2e.test/s?q={q}&r={q}")]
    [InlineData("search", "https://other.e2e.test/s?q={q}")]
    [InlineData("search", "http://shop.e2e.test/s?q={q}")]
    [InlineData("search", "https://shop.e2e.test/s?q={q}#x")]
    [InlineData("product", "https://shop.e2e.test/p")]
    [InlineData("product", "https://other.e2e.test/p/{q}")]
    public async Task Create_InvalidValues_Are400_AndWriteNothing(string field, string value)
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var body = field switch
        {
            "code" => Body(value, home: "https://shop.e2e.test/", search: "https://shop.e2e.test/s?q={q}"),
            "name" => Body("shop", name: value, home: "https://shop.e2e.test/", search: "https://shop.e2e.test/s?q={q}"),
            "country" => Body("shop", country: value, home: "https://shop.e2e.test/", search: "https://shop.e2e.test/s?q={q}"),
            "sort" => Body("shop", sort: int.Parse(value, System.Globalization.CultureInfo.InvariantCulture), home: "https://shop.e2e.test/", search: "https://shop.e2e.test/s?q={q}"),
            "home" => Body("shop", home: value, search: "https://shop.e2e.test/s?q={q}"),
            "search" => Body("shop", home: "https://shop.e2e.test/", search: value),
            _ => Body("shop", home: "https://shop.e2e.test/", search: "https://shop.e2e.test/s?q={q}", product: value),
        };

        using var response = await CreateAsync(admin.AccessToken, body);

        (await response.ShouldBeValidationProblemAsync()).ShouldNotBeEmpty($"{field}={value}");
        (await WithDbAsync(db => db.Retailers.CountAsync(Token))).ShouldBe(0);
        (await App.AuditAsync("retailers.create")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Create_NameOverEightyCharacters_Is400_AndExactlyEightyIsFine()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        using var tooLong = await CreateAsync(admin.AccessToken, Body("long", name: new string('n', 81)));
        using var fits = await CreateAsync(admin.AccessToken, Body("fits", name: new string('n', 80)));

        await tooLong.ShouldBeValidationProblemAsync();
        fits.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Create_MissingRequiredEnums_Is400_NotA500()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        using var noKind = await CreateAsync(admin.AccessToken, new
        {
            code = "x", name = "X", countryCode = "FI", visibility = "public", isEnabled = true,
            homeUrl = "https://x.e2e.test/", searchUrlTemplate = "https://x.e2e.test/s?q={q}", searchLanguage = "fi",
        });
        using var badKind = await CreateAsync(admin.AccessToken, Body("x", kind: "nonsense"));

        noKind.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        badKind.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await WithDbAsync(db => db.Retailers.CountAsync(Token))).ShouldBe(0);
    }

    [Fact]
    public async Task Create_AHostOutsideTheConfiguredAllowlist_Is400()
    {
        await StartBasketAsync(new Dictionary<string, string?> { ["ShoppingBasket:AllowedHostSuffixes:0"] = "s-kaupat.fi" });
        var (_, admin) = await AdminAsync();

        using var outside = await CreateAsync(admin.AccessToken, Body("shop"));
        using var inside = await CreateAsync(admin.AccessToken, Body("kaupat", home: "https://www.s-kaupat.fi/", search: "https://www.s-kaupat.fi/haku?q={q}"));
        using var lookAlike = await CreateAsync(admin.AccessToken, Body("fake", home: "https://evil-s-kaupat.fi/", search: "https://evil-s-kaupat.fi/haku?q={q}"));

        (await outside.ShouldBeValidationProblemAsync()).Select(n => n.ToLowerInvariant()).ShouldContain("homeurl");
        inside.StatusCode.ShouldBe(HttpStatusCode.Created);
        await lookAlike.ShouldBeValidationProblemAsync();
    }

    [Fact(Skip = "Config override cannot express an empty list; covered by unit tests")]
    public async Task Create_WithAnEmptyAllowlist_AllowsAnyHttpsHost()
    {
        await StartBasketAsync(new Dictionary<string, string?> { ["ShoppingBasket:AllowedHostSuffixes:0"] = string.Empty });
        var (_, admin) = await AdminAsync();

        using var response = await CreateAsync(admin.AccessToken, Body("anywhere", home: "https://shop.example.com/", search: "https://shop.example.com/s?q={q}"));

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Token));
    }

    // ---------------------------------------------------------------- list and get

    [Fact]
    public async Task List_ShowsEveryRetailer_Enabled_Or_Not_WithGrantCounts_AndFiltersByCountry()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var one = await AddRetailerAsync("fi-a", "FI", sort: 2);
        await AddRetailerAsync("fi-off", "FI", RetailerVisibility.Restricted, enabled: false, sort: 1);
        await AddRetailerAsync("bg-a", "BG");
        var (user, _) = await AccountAsync();
        await GrantUserAsync(one, user.Id);

        using var all = await App.GetAsync(AdminRetailersUrl, admin.AccessToken);
        using var fi = await App.GetAsync(AdminRetailersUrl + "?country=fi", admin.AccessToken);
        using var bad = await App.GetAsync(AdminRetailersUrl + "?country=FIN", admin.AccessToken);

        var allItems = (await TestApp.JsonAsync(all)).GetProperty("items").EnumerateArray().ToList();
        allItems.Select(i => i.GetProperty("code").GetString()).ShouldBe(["bg-a", "fi-off", "fi-a"]);
        allItems.Single(i => i.GetProperty("code").GetString() == "fi-a").GetProperty("grantCount").GetInt32().ShouldBe(1);
        (await TestApp.JsonAsync(fi)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("code").GetString()).ShouldBe(["fi-off", "fi-a"]);
        await bad.ShouldBeValidationProblemAsync();
    }

    [Fact]
    public async Task Get_ReturnsOne_AndAnUnknownIdIs404()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var id = await AddRetailerAsync("shop-a");

        using var found = await App.GetAsync($"{AdminRetailersUrl}/{id}", admin.AccessToken);
        using var missing = await App.GetAsync($"{AdminRetailersUrl}/{Guid.NewGuid()}", admin.AccessToken);
        using var empty = await App.GetAsync($"{AdminRetailersUrl}/{Guid.Empty}", admin.AccessToken);

        (await TestApp.JsonAsync(found)).GetProperty("code").GetString().ShouldBe("shop-a");
        await missing.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await empty.ShouldBeValidationProblemAsync();
    }

    // ---------------------------------------------------------------- update

    [Fact]
    public async Task Update_ChangesFields_Audits_EachChangeBeforeAndAfter_AndKeepsGrantsAndPreferences()
    {
        await StartBasketAsync();
        var (admin, session) = await AdminAsync();
        var id = await AddRetailerAsync("shop-a", sort: 1);
        var (user, shopper) = await AccountAsync();
        await GrantUserAsync(id, user.Id);
        using (await PreferAsync(shopper.AccessToken, "shop-a")) { }

        using var response = await UpdateAsync(session.AccessToken, id, Body("shop-a", name: "Renamed", sort: 9, visibility: "public"));

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("name").GetString().ShouldBe("Renamed");
        json.GetProperty("sortOrder").GetInt32().ShouldBe(9);
        json.GetProperty("grantCount").GetInt32().ShouldBe(1);
        (await WithDbAsync(db => db.UserShoppingPreferences.CountAsync(Token))).ShouldBe(1);
        var audit = (await App.AuditAsync("retailers.update")).ShouldHaveSingleItem();
        audit.ActorId.ShouldBe(admin.Id);
        using var details = JsonDocument.Parse(audit.DetailsJson!);
        details.RootElement.GetProperty("name").GetString().ShouldBe("Renamed");
        details.RootElement.GetProperty("nameBefore").GetString().ShouldBe("Shop shop-a");
        details.RootElement.GetProperty("sortOrderBefore").GetInt32().ShouldBe(1);
        details.RootElement.GetProperty("sortOrder").GetInt32().ShouldBe(9);
        details.RootElement.TryGetProperty("codeBefore", out _).ShouldBeFalse("unchanged fields are not listed");
    }

    [Fact]
    public async Task Update_ThatChangesNothing_WritesNoAuditRow()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var created = await CreateOkAsync(admin.AccessToken, Body("same", name: "Same", sort: 3));
        var id = created.GetProperty("id").GetGuid();

        using var response = await UpdateAsync(admin.AccessToken, id, Body("same", name: "Same", sort: 3));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await App.AuditAsync("retailers.update")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Update_DisablingAndEnabling_HidesAndShowsTheRetailer_ToShoppers()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var (_, pro) = await AccountAsync();
        var id = (await CreateOkAsync(admin.AccessToken, Body("flip"))).GetProperty("id").GetGuid();
        CodesOf(await RetailersOkAsync(pro.AccessToken, "FI")).ShouldBe(["flip"]);

        using (await UpdateAsync(admin.AccessToken, id, Body("flip", enabled: false))) { }
        CodesOf(await RetailersOkAsync(pro.AccessToken, "FI")).ShouldBeEmpty();
        using (await UpdateAsync(admin.AccessToken, id, Body("flip", enabled: true))) { }

        CodesOf(await RetailersOkAsync(pro.AccessToken, "FI")).ShouldBe(["flip"]);
        (await App.AuditAsync("retailers.update")).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Update_ToAnotherRetailersCode_Is409_AnUnknownIdIs404_ABadValueIs400()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await AddRetailerAsync("one");
        var two = await AddRetailerAsync("two");

        using var taken = await UpdateAsync(admin.AccessToken, two, Body("one"));
        using var missing = await UpdateAsync(admin.AccessToken, Guid.NewGuid(), Body("two"));
        using var invalid = await UpdateAsync(admin.AccessToken, two, Body("two", search: "http://two.e2e.test/s?q={q}"));

        (await taken.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("retailer-code-taken");
        await missing.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await invalid.ShouldBeValidationProblemAsync();
        (await WithDbAsync(db => db.Retailers.Where(r => r.Id == two).Select(r => r.Code).SingleAsync(Token))).ShouldBe("two");
        (await App.AuditAsync("retailers.update")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Update_KeepsCapabilityFlagsTheFormDoesNotControl()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var id = await AddRetailerAsync("shop-a");
        await SetRetailerAsync(id, r => r.Capabilities |= RetailerCapabilities.SharedListImport);

        using var response = await UpdateAsync(admin.AccessToken, id, Body("shop-a", product: "https://shop-a.e2e.test/p/{q}"));

        (await TestApp.JsonAsync(response)).GetProperty("capabilities").EnumerateArray().Select(c => c.GetString())
            .ShouldBe(["searchLink", "productLink", "sharedListImport"]);
    }

    [Fact]
    public async Task ThereIsNoDelete()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var id = await AddRetailerAsync("shop-a");

        using var response = await App.SendAsync(HttpMethod.Delete, $"{AdminRetailersUrl}/{id}", bearer: admin.AccessToken);

        response.StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
        (await WithDbAsync(db => db.Retailers.CountAsync(Token))).ShouldBe(1);
    }

    // ---------------------------------------------------------------- grants

    [Fact]
    public async Task Grant_ByEmail_Is201_ShowsTheUserToTheAdmin_Audits_WithoutTheEmail_AndMakesTheRetailerVisible()
    {
        await StartBasketAsync();
        var (admin, session) = await AdminAsync();
        var id = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        var (user, shopper) = await AccountAsync();
        CodesOf(await RetailersOkAsync(shopper.AccessToken, "FI")).ShouldBeEmpty();

        var grant = await GrantOkAsync(session.AccessToken, id, new { userEmail = user.Email, note = "customer no. 42" });

        grant.GetProperty("userId").GetGuid().ShouldBe(user.Id);
        grant.GetProperty("userEmail").GetString().ShouldBe(user.Email);
        grant.GetProperty("organizationId").ValueKind.ShouldBe(JsonValueKind.Null);
        grant.GetProperty("note").GetString().ShouldBe("customer no. 42");
        grant.GetProperty("grantedByUserId").GetGuid().ShouldBe(admin.Id);
        CodesOf(await RetailersOkAsync(shopper.AccessToken, "FI")).ShouldBe(["secret"]);
        var audit = (await App.AuditAsync("retailers.grant")).ShouldHaveSingleItem();
        audit.DetailsJson.ShouldNotBeNull().ShouldNotContain(user.Email);
        audit.DetailsJson.ShouldContain(user.Id.ToString());
        audit.DetailsJson.ShouldNotContain("customer no. 42");
    }

    [Fact]
    public async Task Grant_ByUserId_AndByOrganization_Work_AndTheOrganizationNameIsShown()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var id = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        var (user, _) = await AccountAsync();
        var org = await OrganizationAsync(name: "Acme Oy");

        var byId = await GrantOkAsync(admin.AccessToken, id, new { userId = user.Id });
        var byOrg = await GrantOkAsync(admin.AccessToken, id, new { organizationId = org });

        byId.GetProperty("userId").GetGuid().ShouldBe(user.Id);
        byOrg.GetProperty("organizationId").GetGuid().ShouldBe(org);
        byOrg.GetProperty("organizationName").GetString().ShouldBe("Acme Oy");
        byOrg.GetProperty("userEmail").ValueKind.ShouldBe(JsonValueKind.Null);
        (await App.AuditAsync("retailers.grant")).Count.ShouldBe(2);
        using var list = await App.GetAsync(AdminRetailersUrl, admin.AccessToken);
        (await TestApp.JsonAsync(list)).GetProperty("items").EnumerateArray().Single().GetProperty("grantCount").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task Grant_ADuplicate_Is409_RetailerGrantExists_ByEmailAndByIdAlike()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var id = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        var (user, _) = await AccountAsync();
        var org = await OrganizationAsync();
        await GrantOkAsync(admin.AccessToken, id, new { userEmail = user.Email });
        await GrantOkAsync(admin.AccessToken, id, new { organizationId = org });

        using var byId = await GrantAsync(admin.AccessToken, id, new { userId = user.Id });
        using var byEmail = await GrantAsync(admin.AccessToken, id, new { userEmail = user.Email.ToUpperInvariant() });
        using var again = await GrantAsync(admin.AccessToken, id, new { organizationId = org });

        foreach (var response in new[] { byId, byEmail, again })
        {
            (await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("retailer-grant-exists");
        }

        (await WithDbAsync(db => db.RetailerAccessGrants.CountAsync(Token))).ShouldBe(2);
        (await App.AuditAsync("retailers.grant")).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Grant_ToAPublicRetailer_IsAllowedAndHarmless()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var id = await AddRetailerAsync("pub");
        var (user, shopper) = await AccountAsync();

        await GrantOkAsync(admin.AccessToken, id, new { userId = user.Id });

        CodesOf(await RetailersOkAsync(shopper.AccessToken, "FI")).ShouldBe(["pub"]);
    }

    [Fact]
    public async Task Grant_UnknownRetailerUserOrOrganization_Is404()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var id = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);

        using var retailer = await GrantAsync(admin.AccessToken, Guid.NewGuid(), new { organizationId = Guid.NewGuid() });
        using var email = await GrantAsync(admin.AccessToken, id, new { userEmail = "nobody@example.test" });
        using var userId = await GrantAsync(admin.AccessToken, id, new { userId = Guid.NewGuid() });
        using var org = await GrantAsync(admin.AccessToken, id, new { organizationId = Guid.NewGuid() });

        foreach (var response in new[] { retailer, email, userId, org })
        {
            await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        }

        (await WithDbAsync(db => db.RetailerAccessGrants.CountAsync(Token))).ShouldBe(0);
        (await App.AuditAsync("retailers.grant")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Grant_NeedsExactlyOneTarget_AndAValidNote()
    {
        await StartBasketAsync();
        var (user, _) = await AccountAsync();
        var (_, admin) = await AdminAsync();
        var id = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);

        using var none = await GrantAsync(admin.AccessToken, id, new { note = "x" });
        using var two = await GrantAsync(admin.AccessToken, id, new { userEmail = user.Email, organizationId = Guid.NewGuid() });
        using var badEmail = await GrantAsync(admin.AccessToken, id, new { userEmail = "not-an-email" });
        using var longNote = await GrantAsync(admin.AccessToken, id, new { userId = user.Id, note = new string('n', 201) });
        using var multiLine = await GrantAsync(admin.AccessToken, id, new { userId = user.Id, note = "a\nb" });

        (await none.ShouldBeValidationProblemAsync()).ShouldContain("target");
        (await two.ShouldBeValidationProblemAsync()).ShouldContain("target");
        await badEmail.ShouldBeValidationProblemAsync();
        (await longNote.ShouldBeValidationProblemAsync()).Select(n => n.ToLowerInvariant()).ShouldContain("note");
        await multiLine.ShouldBeValidationProblemAsync();
        (await WithDbAsync(db => db.RetailerAccessGrants.CountAsync(Token))).ShouldBe(0);
    }

    [Fact]
    public async Task Grants_List_IsNewestFirst_WithEmailOrOrganizationName_AndAnUnknownRetailerIs404()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var id = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        var (user, _) = await AccountAsync();
        var org = await OrganizationAsync(name: "Acme Oy");
        await GrantOkAsync(admin.AccessToken, id, new { userId = user.Id });
        await GrantOkAsync(admin.AccessToken, id, new { organizationId = org });

        using var list = await App.GetAsync($"{AdminRetailersUrl}/{id}/grants", admin.AccessToken);
        using var missing = await App.GetAsync($"{AdminRetailersUrl}/{Guid.NewGuid()}/grants", admin.AccessToken);

        var items = (await TestApp.JsonAsync(list)).GetProperty("items").EnumerateArray().ToList();
        items.Count.ShouldBe(2);
        items[0].GetProperty("organizationName").GetString().ShouldBe("Acme Oy");
        items[1].GetProperty("userEmail").GetString().ShouldBe(user.Email);
        await missing.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task Revoke_Is204_Audits_HidesTheRetailerAtOnce_AndASecondRevokeIs404()
    {
        await StartBasketAsync();
        var (admin, session) = await AdminAsync();
        var id = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        var (user, shopper) = await AccountAsync();
        var grant = await GrantOkAsync(session.AccessToken, id, new { userId = user.Id });
        var grantId = grant.GetProperty("id").GetGuid();
        CodesOf(await RetailersOkAsync(shopper.AccessToken, "FI")).ShouldBe(["secret"]);

        using var revoked = await App.SendAsync(HttpMethod.Delete, $"{AdminRetailersUrl}/{id}/grants/{grantId}", bearer: session.AccessToken);
        using var again = await App.SendAsync(HttpMethod.Delete, $"{AdminRetailersUrl}/{id}/grants/{grantId}", bearer: session.AccessToken);

        revoked.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await again.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        CodesOf(await RetailersOkAsync(shopper.AccessToken, "FI")).ShouldBeEmpty();
        using var basket = await BasketAsync(shopper.AccessToken, "secret");
        basket.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var audit = (await App.AuditAsync("retailers.revoke")).ShouldHaveSingleItem();
        audit.ActorId.ShouldBe(admin.Id);
        audit.DetailsJson.ShouldNotBeNull().ShouldNotContain(user.Email);
        audit.DetailsJson.ShouldContain(grantId.ToString());
    }

    [Fact]
    public async Task Revoke_AGrantOfAnotherRetailer_Is404_AndTheGrantStays()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var one = await AddRetailerAsync("one", visibility: RetailerVisibility.Restricted);
        var two = await AddRetailerAsync("two", visibility: RetailerVisibility.Restricted);
        var (user, _) = await AccountAsync();
        var grantId = (await GrantOkAsync(admin.AccessToken, one, new { userId = user.Id })).GetProperty("id").GetGuid();

        using var wrong = await App.SendAsync(HttpMethod.Delete, $"{AdminRetailersUrl}/{two}/grants/{grantId}", bearer: admin.AccessToken);
        using var unknownRetailer = await App.SendAsync(HttpMethod.Delete, $"{AdminRetailersUrl}/{Guid.NewGuid()}/grants/{grantId}", bearer: admin.AccessToken);

        await wrong.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await unknownRetailer.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        (await WithDbAsync(db => db.RetailerAccessGrants.CountAsync(Token))).ShouldBe(1);
        (await App.AuditAsync("retailers.revoke")).ShouldBeEmpty();
    }

    [Fact]
    public async Task AnOrganizationGrant_AddedByAdmin_ReachesMembers_AndRevokingItRemovesThem()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var id = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        var org = await OrganizationAsync();
        var (_, member) = await MemberAsync(org);

        var grantId = (await GrantOkAsync(admin.AccessToken, id, new { organizationId = org })).GetProperty("id").GetGuid();
        CodesOf(await RetailersOkAsync(member.AccessToken, "FI")).ShouldBe(["secret"]);
        using (await App.SendAsync(HttpMethod.Delete, $"{AdminRetailersUrl}/{id}/grants/{grantId}", bearer: admin.AccessToken)) { }

        CodesOf(await RetailersOkAsync(member.AccessToken, "FI")).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- organization options

    [Fact]
    public async Task OrganizationOptions_HaveTheExpectedShape_NoMemberData_AreSortedByName_AndWriteNoAudit()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var beta = await OrganizationAsync(name: "Beta Oy");
        var alpha = await OrganizationAsync(name: "Alpha Oy");
        var gone = await OrganizationAsync(name: "Gamma Oy", active: false);
        await MemberAsync(alpha);
        var auditBefore = (await App.AuditAsync()).Count;

        using var response = await App.GetAsync(AdminRetailersUrl + "/organization-options", admin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var items = (await TestApp.JsonAsync(response)).GetProperty("items").EnumerateArray().ToList();
        items.Select(i => i.GetProperty("name").GetString()).ShouldBe(["Alpha Oy", "Beta Oy", "Gamma Oy"]);
        items.Select(i => i.GetProperty("id").GetGuid()).ShouldBe([alpha, beta, gone]);
        items.Select(i => i.GetProperty("isActive").GetBoolean()).ShouldBe([true, true, false]);
        items.ShouldAllBe(i => i.EnumerateObject().Select(p => p.Name).OrderBy(n => n).SequenceEqual(new[] { "id", "isActive", "name" }));
        (await App.AuditAsync()).Count.ShouldBe(auditBefore, "the picker is read-only and not audited");
    }

    [Fact]
    public async Task OrganizationOptions_FilterByText_AndHonourTheLimit()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        for (var i = 0; i < 5; i++)
        {
            await OrganizationAsync(name: $"Kauppa {i}");
        }

        await OrganizationAsync(name: "Other Oy");

        using var text = await App.GetAsync(AdminRetailersUrl + "/organization-options?q=kauppa", admin.AccessToken);
        using var limited = await App.GetAsync(AdminRetailersUrl + "/organization-options?limit=2", admin.AccessToken);
        using var none = await App.GetAsync(AdminRetailersUrl + "/organization-options?q=zzzz", admin.AccessToken);

        (await TestApp.JsonAsync(text)).GetProperty("items").GetArrayLength().ShouldBe(5);
        (await TestApp.JsonAsync(limited)).GetProperty("items").GetArrayLength().ShouldBe(2);
        (await TestApp.JsonAsync(none)).GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Theory]
    [InlineData("limit=0")]
    [InlineData("limit=51")]
    [InlineData("limit=-1")]
    [InlineData("q=a%0Ab")]
    public async Task OrganizationOptions_BadQuery_Is400(string query)
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        using var response = await App.GetAsync($"{AdminRetailersUrl}/organization-options?{query}", admin.AccessToken);

        await response.ShouldBeValidationProblemAsync();
    }

    [Fact]
    public async Task OrganizationOptions_TheDefaultLimitIsTwenty_AndFiftyIsAllowed()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        await WithDbAsync(async db =>
        {
            for (var i = 0; i < 55; i++)
            {
                db.Organizations.Add(new Domain.Organizations.Organization
                {
                    Id = Guid.NewGuid(),
                    Name = $"Org {i:00}",
                    RegistryId = $"R-{i}",
                    NormalizedRegistryId = $"R{i}",
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow,
                });
            }

            await db.SaveChangesAsync(Token);
        });

        using var byDefault = await App.GetAsync(AdminRetailersUrl + "/organization-options", admin.AccessToken);
        using var fifty = await App.GetAsync(AdminRetailersUrl + "/organization-options?limit=50", admin.AccessToken);

        (await TestApp.JsonAsync(byDefault)).GetProperty("items").GetArrayLength().ShouldBe(20);
        (await TestApp.JsonAsync(fifty)).GetProperty("items").GetArrayLength().ShouldBe(50);
    }
}

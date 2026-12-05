using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.ShoppingBasket;

/// <summary>
/// The visibility rule (plan §6): a retailer is visible when it is enabled and public, or granted to the user or to the
/// user's active organization; anything else is indistinguishable from an unknown code. Plus the country list, the default
/// country and the shape of what a shopper sees.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class BasketVisibilityTests(SqlServerFixture database) : BasketTestBase(database)
{
    private async Task<bool> ListedAsync(string token, string code, string country = "FI") =>
        CodesOf(await RetailersOkAsync(token, country)).Contains(code);

    private async Task<HttpStatusCode> BasketStatusAsync(string token, string code)
    {
        using var response = await BasketAsync(token, code);
        return response.StatusCode;
    }

    // ---------------------------------------------------------------- the table

    [Fact]
    public async Task APublicRetailer_IsVisible_InTheListAndOnTheBasket()
    {
        await StartBasketAsync();
        await AddRetailerAsync("pub");
        var (_, session) = await AccountAsync();

        (await ListedAsync(session.AccessToken, "pub")).ShouldBeTrue();
        (await BasketStatusAsync(session.AccessToken, "pub")).ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ARestrictedRetailerWithoutAGrant_IsHidden_AndAnswers404()
    {
        await StartBasketAsync();
        await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        var (_, session) = await AccountAsync();

        (await ListedAsync(session.AccessToken, "secret")).ShouldBeFalse();
        using var basket = await BasketAsync(session.AccessToken, "secret");
        using var preference = await PreferAsync(session.AccessToken, "secret");
        await basket.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await preference.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task ARestrictedRetailer_GrantedToTheUser_IsVisible_AndOnlyToThem()
    {
        await StartBasketAsync();
        var id = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        var (granted, grantedSession) = await AccountAsync();
        var (_, otherSession) = await AccountAsync();
        await GrantUserAsync(id, granted.Id);

        (await ListedAsync(grantedSession.AccessToken, "secret")).ShouldBeTrue();
        (await BasketStatusAsync(grantedSession.AccessToken, "secret")).ShouldBe(HttpStatusCode.OK);
        (await ListedAsync(otherSession.AccessToken, "secret")).ShouldBeFalse();
        (await BasketStatusAsync(otherSession.AccessToken, "secret")).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ARestrictedRetailer_GrantedToAnActiveOrganization_IsVisibleToItsMembers_NotToOthers()
    {
        await StartBasketAsync();
        var id = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        var org = await OrganizationAsync();
        var otherOrg = await OrganizationAsync();
        await GrantOrganizationAsync(id, org);
        var (_, member) = await MemberAsync(org);
        var (_, otherMember) = await MemberAsync(otherOrg);
        var (_, outsider) = await AccountAsync();

        (await ListedAsync(member.AccessToken, "secret")).ShouldBeTrue();
        (await BasketStatusAsync(member.AccessToken, "secret")).ShouldBe(HttpStatusCode.OK);
        (await BasketStatusAsync(otherMember.AccessToken, "secret")).ShouldBe(HttpStatusCode.NotFound);
        (await BasketStatusAsync(outsider.AccessToken, "secret")).ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AGrantToADeactivatedOrganization_HasNoEffect_UntilItIsActiveAgain()
    {
        await StartBasketAsync();
        var id = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        var org = await OrganizationAsync();
        await GrantOrganizationAsync(id, org);
        var (_, member) = await MemberAsync(org);
        (await BasketStatusAsync(member.AccessToken, "secret")).ShouldBe(HttpStatusCode.OK);

        await WithDbAsync(async db =>
        {
            (await db.Organizations.SingleAsync(o => o.Id == org, Token)).DeactivatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(Token);
        });

        (await ListedAsync(member.AccessToken, "secret")).ShouldBeFalse();
        (await BasketStatusAsync(member.AccessToken, "secret")).ShouldBe(HttpStatusCode.NotFound);

        await WithDbAsync(async db =>
        {
            (await db.Organizations.SingleAsync(o => o.Id == org, Token)).DeactivatedAt = null;
            await db.SaveChangesAsync(Token);
        });
        (await BasketStatusAsync(member.AccessToken, "secret")).ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ADirectGrant_StillWorks_WhenTheUsersOrganizationIsDeactivated()
    {
        await StartBasketAsync();
        var id = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        var org = await OrganizationAsync(active: false);
        var (user, member) = await MemberAsync(org);
        await GrantUserAsync(id, user.Id);

        (await BasketStatusAsync(member.AccessToken, "secret")).ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ARevokedGrant_HidesTheRetailerOnTheNextRequest()
    {
        await StartBasketAsync();
        var id = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        var (user, session) = await AccountAsync();
        await GrantUserAsync(id, user.Id);
        (await BasketStatusAsync(session.AccessToken, "secret")).ShouldBe(HttpStatusCode.OK);

        await WithDbAsync(db => db.RetailerAccessGrants.Where(g => g.RetailerId == id).ExecuteDeleteAsync(Token));

        (await ListedAsync(session.AccessToken, "secret")).ShouldBeFalse();
        (await BasketStatusAsync(session.AccessToken, "secret")).ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(RetailerVisibility.Public)]
    [InlineData(RetailerVisibility.Restricted)]
    public async Task ADisabledRetailer_IsHiddenFromEveryone_EvenWithAGrant(RetailerVisibility visibility)
    {
        await StartBasketAsync();
        var id = await AddRetailerAsync("off", visibility: visibility, enabled: false);
        var (user, session) = await AccountAsync();
        await GrantUserAsync(id, user.Id);

        (await ListedAsync(session.AccessToken, "off")).ShouldBeFalse();
        (await BasketStatusAsync(session.AccessToken, "off")).ShouldBe(HttpStatusCode.NotFound);
        using var preference = await PreferAsync(session.AccessToken, "off");
        preference.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task EnablingARetailerAgain_ShowsItAtOnce()
    {
        await StartBasketAsync();
        var id = await AddRetailerAsync("flip", enabled: false);
        var (_, session) = await AccountAsync();
        (await BasketStatusAsync(session.AccessToken, "flip")).ShouldBe(HttpStatusCode.NotFound);

        await SetRetailerAsync(id, r => r.IsEnabled = true);

        (await BasketStatusAsync(session.AccessToken, "flip")).ShouldBe(HttpStatusCode.OK);
    }

    // ---------------------------------------------------------------- indistinguishable from unknown

    [Fact]
    public async Task ARestrictedRetailer_AnswersExactlyLikeAnUnknownCode_ForTheSameCode()
    {
        await StartBasketAsync();
        var (_, session) = await AccountAsync();

        using var unknown = await BasketAsync(session.AccessToken, "later-secret");
        using var unknownPreference = await PreferAsync(session.AccessToken, "later-secret");
        var unknownShape = await ProblemShapeAsync(unknown);
        var unknownPreferenceShape = await ProblemShapeAsync(unknownPreference);

        await AddRetailerAsync("later-secret", visibility: RetailerVisibility.Restricted);
        using var restricted = await BasketAsync(session.AccessToken, "later-secret");
        using var restrictedPreference = await PreferAsync(session.AccessToken, "later-secret");

        (await ProblemShapeAsync(restricted)).ShouldBe(unknownShape);
        (await ProblemShapeAsync(restrictedPreference)).ShouldBe(unknownPreferenceShape);
        restricted.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ADisabledRetailer_AnswersExactlyLikeAnUnknownCode()
    {
        await StartBasketAsync();
        var (_, session) = await AccountAsync();
        using var unknown = await BasketAsync(session.AccessToken, "later-off");
        var unknownShape = await ProblemShapeAsync(unknown);

        await AddRetailerAsync("later-off", enabled: false);
        using var disabled = await BasketAsync(session.AccessToken, "later-off");

        (await ProblemShapeAsync(disabled)).ShouldBe(unknownShape);
    }

    [Fact]
    public async Task TheCodeIsMatchedCaseInsensitively()
    {
        await StartBasketAsync();
        await AddRetailerAsync("shop-a");
        var (_, session) = await AccountAsync();

        (await BasketStatusAsync(session.AccessToken, "SHOP-A")).ShouldBe(HttpStatusCode.OK);
        using var preference = await PreferAsync(session.AccessToken, "Shop-A");
        preference.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    // ---------------------------------------------------------------- countries and ordering

    [Fact]
    public async Task Countries_AreThoseWithAVisibleRetailer_Alphabetical_AndHiddenOnesDoNotCount()
    {
        await StartBasketAsync();
        await AddRetailerAsync("fi-a", "FI");
        await AddRetailerAsync("bg-a", "BG");
        await AddRetailerAsync("se-restricted", "SE", RetailerVisibility.Restricted);
        await AddRetailerAsync("de-off", "DE", enabled: false);
        var (_, session) = await AccountAsync();

        var answer = await RetailersOkAsync(session.AccessToken, "FI");

        CountriesOf(answer).ShouldBe(["BG", "FI"]);
    }

    [Fact]
    public async Task Retailers_AreInTheAdminsOrder_SortOrderThenNameThenCode()
    {
        await StartBasketAsync();
        await AddRetailerAsync("c-late", sort: 5, name: "Alpha");
        await AddRetailerAsync("b-first", sort: 1, name: "Zeta");
        await AddRetailerAsync("a-same-b", sort: 5, name: "Beta");
        await AddRetailerAsync("a-same-a", sort: 5, name: "Beta");
        var (_, session) = await AccountAsync();

        CodesOf(await RetailersOkAsync(session.AccessToken, "FI")).ShouldBe(["b-first", "c-late", "a-same-a", "a-same-b"]);
    }

    [Fact]
    public async Task OnlyTheChosenCountrysRetailers_AreReturned_AndAnEmptyCountryIsEmptyNotAnError()
    {
        await StartBasketAsync();
        await AddRetailerAsync("fi-a", "FI");
        await AddRetailerAsync("bg-a", "BG");
        var (_, session) = await AccountAsync();

        var bg = await RetailersOkAsync(session.AccessToken, "bg");
        var se = await RetailersOkAsync(session.AccessToken, "SE");

        bg.GetProperty("country").GetString().ShouldBe("BG");
        CodesOf(bg).ShouldBe(["bg-a"]);
        se.GetProperty("country").GetString().ShouldBe("SE");
        CodesOf(se).ShouldBeEmpty();
        CountriesOf(se).ShouldBe(["BG", "FI"]);
    }

    [Fact]
    public async Task ShopperSeesNoAdminOnlyFields_AndPublicAndRestrictedLookTheSame()
    {
        await StartBasketAsync();
        var id = await AddRetailerAsync("pub", sort: 1, product: "https://pub.e2e.test/p/{q}");
        var secret = await AddRetailerAsync("secret", sort: 2, visibility: RetailerVisibility.Restricted);
        var (user, session) = await AccountAsync();
        await GrantUserAsync(secret, user.Id, "customer number 42");

        var answer = await RetailersOkAsync(session.AccessToken, "FI");

        var rows = answer.GetProperty("retailers").EnumerateArray().ToList();
        rows.Count.ShouldBe(2);
        var names = rows.Select(r => r.EnumerateObject().Select(p => p.Name).Order().ToArray()).ToList();
        names[0].ShouldBe(names[1]);
        names[0].ShouldBe(["capabilities", "code", "countryCode", "homeUrl", "kind", "name", "searchLanguage"]);
        var text = answer.GetRawText();
        text.ShouldNotContain("visibility", Case.Insensitive);
        text.ShouldNotContain("grant", Case.Insensitive);
        text.ShouldNotContain("customer number");
        id.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task ARetailerWithAProductTemplate_ListsProductLinkToo_OneWithoutDoesNot()
    {
        await StartBasketAsync();
        await AddRetailerAsync("plain", sort: 1);
        await AddRetailerAsync("rich", sort: 2, product: "https://rich.e2e.test/p/{q}");
        await SetRetailerAsync(await WithDbAsync(db => db.Retailers.Where(r => r.Code == "rich").Select(r => r.Id).SingleAsync(Token)),
            r => r.Capabilities |= RetailerCapabilities.ProductLink);
        var (_, session) = await AccountAsync();

        var rows = (await RetailersOkAsync(session.AccessToken, "FI")).GetProperty("retailers").EnumerateArray().ToList();

        rows[0].GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).ShouldBe(["searchLink"]);
        rows[1].GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).ShouldBe(["searchLink", "productLink"]);
    }

    // ---------------------------------------------------------------- the default country

    [Fact]
    public async Task DefaultCountry_IsTheUsersCountry_First()
    {
        await StartBasketAsync();
        await AddRetailerAsync("fi-a", "FI");
        await AddRetailerAsync("bg-a", "BG");
        var org = await OrganizationAsync("FI");
        var (user, session) = await MemberAsync(org);
        await SetUserCountryAsync(user.Id, "BG");

        var answer = await RetailersOkAsync(session.AccessToken, lang: "fi");

        answer.GetProperty("country").GetString().ShouldBe("BG");
        CodesOf(answer).ShouldBe(["bg-a"]);
    }

    [Fact]
    public async Task DefaultCountry_FallsToTheOrganizationsCountry_ThenTheUiLanguage_ThenNull()
    {
        await StartBasketAsync();
        await AddRetailerAsync("fi-a", "FI");
        await AddRetailerAsync("bg-a", "BG");
        var org = await OrganizationAsync("BG");
        var (_, member) = await MemberAsync(org);
        var (_, plain) = await AccountAsync();

        (await RetailersOkAsync(member.AccessToken, lang: "fi")).GetProperty("country").GetString().ShouldBe("BG");
        (await RetailersOkAsync(plain.AccessToken, lang: "fi")).GetProperty("country").GetString().ShouldBe("FI");
        (await RetailersOkAsync(plain.AccessToken, lang: "bg")).GetProperty("country").GetString().ShouldBe("BG");
        var english = await RetailersOkAsync(plain.AccessToken, lang: "en");
        english.GetProperty("country").ValueKind.ShouldBe(JsonValueKind.Null);
        CodesOf(english).ShouldBeEmpty();
        CountriesOf(english).ShouldBe(["BG", "FI"]);
    }

    [Fact]
    public async Task DefaultCountry_SkipsACountryWithNoVisibleRetailer()
    {
        await StartBasketAsync();
        await AddRetailerAsync("fi-a", "FI");
        var (user, session) = await AccountAsync();
        await SetUserCountryAsync(user.Id, "SE");

        (await RetailersOkAsync(session.AccessToken, lang: "en")).GetProperty("country").ValueKind.ShouldBe(JsonValueKind.Null);
        (await RetailersOkAsync(session.AccessToken, lang: "fi")).GetProperty("country").GetString().ShouldBe("FI");
    }

    [Fact]
    public async Task AnExplicitCountry_WinsOverEveryDefault()
    {
        await StartBasketAsync();
        await AddRetailerAsync("fi-a", "FI");
        await AddRetailerAsync("bg-a", "BG");
        var (user, session) = await AccountAsync();
        await SetUserCountryAsync(user.Id, "BG");

        (await RetailersOkAsync(session.AccessToken, "FI", "bg")).GetProperty("country").GetString().ShouldBe("FI");
    }

    [Fact]
    public async Task ARetailerOfAHiddenCountryIsStillCountedForTheUserWhoHasAGrant()
    {
        await StartBasketAsync();
        var id = await AddRetailerAsync("se-secret", "SE", RetailerVisibility.Restricted);
        var (user, session) = await AccountAsync();
        await GrantUserAsync(id, user.Id);

        var answer = await RetailersOkAsync(session.AccessToken, "SE");

        CountriesOf(answer).ShouldBe(["SE"]);
        CodesOf(answer).ShouldBe(["se-secret"]);
    }
}

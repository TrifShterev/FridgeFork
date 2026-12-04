using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.ShoppingBasket;

/// <summary>
/// Who may use the three <c>/me/shopping-basket</c> routes: guests 401, below Pro 403 <c>feature-requires-pro</c>, Pro and
/// above 200, the feature switch 403 <c>feature-disabled</c>, the capability flags on <c>GET /me</c>, and 400 for bad input.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class BasketAccessTests(SqlServerFixture database) : BasketTestBase(database)
{
    private static readonly IReadOnlyDictionary<string, string?> Off = new Dictionary<string, string?> { ["ShoppingBasket:Enabled"] = "false" };

    private Task<HttpResponseMessage> CallAsync(string route, string? token) => route switch
    {
        "retailers" => RetailersAsync(token),
        "basket" => BasketAsync(token, "shop-a"),
        _ => PreferAsync(token, "shop-a"),
    };

    public static TheoryData<string> Routes => ["retailers", "basket", "preference"];

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response) =>
        (await TestApp.JsonAsync(response)).TryGetProperty("code", out var code) ? code.GetString() : null;

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AGuest_Gets401(string route)
    {
        await StartBasketAsync();

        using var response = await CallAsync(route, null);

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AUser_Gets403_FeatureRequiresPro(string route)
    {
        await StartBasketAsync();
        await AddRetailerAsync("shop-a");
        var (_, session) = await AccountAsync(Roles.User);

        using var response = await CallAsync(route, session.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("feature-requires-pro");
    }

    [Fact]
    public async Task BelowPro_TheLevelIsCheckedBeforeTheRetailerLookup_SoAnUnknownCodeIs403Not404()
    {
        await StartBasketAsync();
        var (_, user) = await AccountAsync(Roles.User);

        using var basket = await BasketAsync(user.AccessToken, "no-such-shop");
        using var preference = await PreferAsync(user.AccessToken, "no-such-shop");

        basket.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        preference.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData(Roles.Pro)]
    [InlineData(Roles.Premium)]
    public async Task ProAndPremium_Get200_OnEveryRoute(string role)
    {
        await StartBasketAsync();
        await AddRetailerAsync("shop-a");
        var (_, session) = await AccountAsync(role);

        using var retailers = await RetailersAsync(session.AccessToken, "FI");
        using var basket = await BasketAsync(session.AccessToken, "shop-a");
        using var preference = await PreferAsync(session.AccessToken, "shop-a");

        retailers.StatusCode.ShouldBe(HttpStatusCode.OK);
        basket.StatusCode.ShouldBe(HttpStatusCode.OK);
        preference.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task AnAdmin_CanUseIt_Too()
    {
        await StartBasketAsync();
        await AddRetailerAsync("shop-a");
        var (_, admin) = await AdminAsync();

        using var response = await BasketAsync(admin.AccessToken, "shop-a");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task WhenTheFeatureIsOff_EveryProGets403_FeatureDisabled(string route)
    {
        await StartBasketAsync(Off);
        await AddRetailerAsync("shop-a");
        var (_, session) = await AccountAsync(Roles.Pro);

        using var response = await CallAsync(route, session.AccessToken);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("feature-disabled");
    }

    [Fact]
    public async Task WhenTheFeatureIsOff_AGuestIsStill401_AndAUserSeesTheSwitchNotThePlan()
    {
        await StartBasketAsync(Off);
        var (_, user) = await AccountAsync(Roles.User);

        using var guest = await RetailersAsync(null);
        using var below = await RetailersAsync(user.AccessToken);

        guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await CodeOfAsync(below)).ShouldBe("feature-disabled");
    }

    [Fact]
    public async Task WhenTheFeatureIsOff_TheAdminRetailerRoutesStillWork()
    {
        await StartBasketAsync(Off);
        var (_, admin) = await AdminAsync();

        using var response = await App.GetAsync(AdminRetailersUrl, admin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task EveryAnswerIsNoStore()
    {
        await StartBasketAsync();
        await AddRetailerAsync("shop-a");
        var (_, session) = await AccountAsync(Roles.Pro);

        var answers = new[]
        {
            await RetailersAsync(session.AccessToken),
            await BasketAsync(session.AccessToken, "shop-a"),
            await BasketAsync(session.AccessToken, "ghost"),
            await PreferAsync(session.AccessToken, "shop-a"),
        };

        foreach (var response in answers)
        {
            using (response)
            {
                response.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store", Case.Insensitive);
            }
        }
    }

    // ---------------------------------------------------------------- the capability flags on GET /me

    [Theory]
    [InlineData(Roles.User, false)]
    [InlineData(Roles.Pro, true)]
    [InlineData(Roles.Premium, true)]
    public async Task GetMe_ExposesTheBasketCapabilities(string role, bool canUse)
    {
        await StartBasketAsync();
        var (_, session) = await AccountAsync(role);

        using var me = await App.GetAsync("/api/v1/me", session.AccessToken);

        var capabilities = (await TestApp.JsonAsync(me)).GetProperty("capabilities");
        capabilities.GetProperty("canUseSmartBasket").GetBoolean().ShouldBe(canUse);
        capabilities.GetProperty("smartBasketEnabled").GetBoolean().ShouldBeTrue();
    }

    [Theory]
    [InlineData(Roles.User)]
    [InlineData(Roles.Pro)]
    public async Task GetMe_WhenOff_NobodyCanUseIt(string role)
    {
        await StartBasketAsync(Off);
        var (_, session) = await AccountAsync(role);

        using var me = await App.GetAsync("/api/v1/me", session.AccessToken);

        var capabilities = (await TestApp.JsonAsync(me)).GetProperty("capabilities");
        capabilities.GetProperty("canUseSmartBasket").GetBoolean().ShouldBeFalse();
        capabilities.GetProperty("smartBasketEnabled").GetBoolean().ShouldBeFalse();
    }

    // ---------------------------------------------------------------- 400

    [Theory]
    [InlineData("F")]
    [InlineData("FIN")]
    [InlineData("1A")]
    [InlineData("F%20")]
    public async Task ACountryThatIsNotTwoLetters_Is400(string country)
    {
        await StartBasketAsync();
        var (_, session) = await AccountAsync(Roles.Pro);

        using var response = await RetailersAsync(session.AccessToken, country);

        (await response.ShouldBeValidationProblemAsync()).Select(n => n.ToLowerInvariant()).ShouldContain("country");
    }

    [Theory]
    [InlineData("")]
    [InlineData("a--b")]
    [InlineData("-a")]
    [InlineData("a_b")]
    [InlineData("ä")]
    public async Task ABadRetailerCode_Is400_OnTheBasketAndThePreference(string code)
    {
        await StartBasketAsync();
        var (_, session) = await AccountAsync(Roles.Pro);

        using var basket = await BasketAsync(session.AccessToken, Uri.EscapeDataString(code));
        using var preference = await PreferAsync(session.AccessToken, code);

        (await basket.ShouldBeValidationProblemAsync()).ShouldNotBeEmpty();
        (await preference.ShouldBeValidationProblemAsync()).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task AMissingRetailerParameter_Is400()
    {
        await StartBasketAsync();
        var (_, session) = await AccountAsync(Roles.Pro);

        using var response = await App.GetAsync(BasketUrl, session.AccessToken);

        await response.ShouldBeValidationProblemAsync();
    }

    [Fact]
    public async Task ARetailerCodeOverFortyCharacters_Is400()
    {
        await StartBasketAsync();
        var (_, session) = await AccountAsync(Roles.Pro);

        using var response = await BasketAsync(session.AccessToken, new string('a', 41));

        await response.ShouldBeValidationProblemAsync();
    }

    [Fact]
    public async Task AMalformedPreferenceBody_Is400_NotA500()
    {
        await StartBasketAsync();
        var (_, session) = await AccountAsync(Roles.Pro);
        using var request = new HttpRequestMessage(HttpMethod.Put, BasketUrl + "/preference")
        {
            Content = new StringContent("""{"retailerCode": 12}""", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", session.AccessToken);

        using var response = await App.Client.SendAsync(request, Token);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}

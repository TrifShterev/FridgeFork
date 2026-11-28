using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.ShoppingList;

/// <summary>
/// Who may use the six shopping-list routes: guests get 401 everywhere, signed-in accounts get <c>no-store</c> answers,
/// the capability is on <c>GET /me</c>, a request that is wrong in shape is a 400 problem naming the field.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class ShoppingListAccessTests(SqlServerFixture database) : ShoppingListTestBase(database)
{
    private static readonly Guid SomeProduct = ShoppingSeed.Tomato;

    /// <summary>All six routes, each with a body that would be valid, so only the authorization can refuse it.</summary>
    public static TheoryData<string, string, string?> Routes => new()
    {
        { "GET", "/api/v1/me/shopping-list", null },
        { "POST", "/api/v1/me/shopping-list/items", $$"""{"recipeIds":[],"productIds":["{{SomeProduct}}"]}""" },
        { "PATCH", $"/api/v1/me/shopping-list/items/{SomeProduct}", """{"isChecked":true}""" },
        { "DELETE", $"/api/v1/me/shopping-list/items/{SomeProduct}", null },
        { "POST", "/api/v1/me/shopping-list/items/remove", $$"""{"productIds":["{{SomeProduct}}"]}""" },
        { "DELETE", "/api/v1/me/shopping-list", null },
    };

    private Task<HttpResponseMessage> SendRawAsync(string method, string path, string? json, string? bearer = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (json is not null)
        {
            request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        }

        if (bearer is not null)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
        }

        return App.Client.SendAsync(request, Token);
    }

    // ---------------------------------------------------------------- guests

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AGuest_Gets401Problem_OnEveryRoute(string method, string path, string? json)
    {
        await StartShoppingAsync();

        using var response = await SendRawAsync(method, path, json);

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        response.Headers.WwwAuthenticate.ToString().ShouldContain("Bearer");
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task ATokenThatIsNotAJwt_Gets401_OnEveryRoute(string method, string path, string? json)
    {
        await StartShoppingAsync();

        using var response = await SendRawAsync(method, path, json, "not.a.jwt");

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"{method} {path}");
    }

    [Fact]
    public async Task AGuest_NeverChangesAnything()
    {
        await StartShoppingAsync();

        using var add = await App.PostAsync($"{ListUrl}/items", new { recipeIds = Array.Empty<Guid>(), productIds = new[] { SomeProduct } });

        add.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await WithDbAsync(db => Task.FromResult(db.ShoppingListItems.Count()))).ShouldBe(0);
    }

    // ---------------------------------------------------------------- no-store

    [Fact]
    public async Task EveryAnswerOfASignedInUser_IsNoStore()
    {
        await StartShoppingAsync();
        var session = await SignInAsync();
        await AddOkAsync(session.AccessToken, [ShoppingSeed.Soup], ShoppingSeed.Tomato);

        var answers = new List<(string Name, HttpResponseMessage Response)>
        {
            ("GET", await GetListAsync(session.AccessToken)),
            ("POST add", await AddAsync(session.AccessToken, [], ShoppingSeed.Salt)),
            ("PATCH", await CheckAsync(session.AccessToken, ShoppingSeed.Tomato, true)),
            ("PATCH 404", await CheckAsync(session.AccessToken, ShoppingSeed.Flour, true)),
            ("DELETE item", await RemoveAsync(session.AccessToken, ShoppingSeed.Tomato)),
            ("POST remove", await RemoveManyAsync(session.AccessToken, ShoppingSeed.Salt)),
            ("DELETE list", await DeleteListAsync(session.AccessToken)),
            ("POST add 400", await AddAsync(session.AccessToken, [], Array.Empty<Guid>())),
        };

        foreach (var (name, response) in answers)
        {
            using (response)
            {
                response.Header("Cache-Control").ShouldNotBeNull(name).ShouldContain("no-store", Case.Insensitive, name);
            }
        }
    }

    // ---------------------------------------------------------------- the capability

    [Theory]
    [InlineData(Roles.User)]
    [InlineData(Roles.Pro)]
    public async Task GetMe_ExposesCanUseShoppingList_ForUserAndPro(string role)
    {
        await StartShoppingAsync();
        var session = await SignInAsync(role);

        using var me = await App.GetAsync("/api/v1/me", session.AccessToken);

        me.StatusCode.ShouldBe(HttpStatusCode.OK);
        var capabilities = (await TestApp.JsonAsync(me)).GetProperty("capabilities");
        capabilities.GetProperty("canUseShoppingList").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task GetMe_ExposesCanUseShoppingList_ForAnAdminToo()
    {
        await StartShoppingAsync();
        var session = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));

        using var me = await App.GetAsync("/api/v1/me", session.AccessToken);

        (await TestApp.JsonAsync(me)).GetProperty("capabilities").GetProperty("canUseShoppingList").GetBoolean().ShouldBeTrue();
    }

    [Theory]
    [InlineData(Roles.User)]
    [InlineData(Roles.Pro)]
    public async Task EveryUserLevel_CanAdd_AndRead(string role)
    {
        await StartShoppingAsync();
        var session = await SignInAsync(role);

        var added = await AddOkAsync(session.AccessToken, [ShoppingSeed.Soup], ShoppingSeed.Tomato);

        added.GetProperty("added").GetInt32().ShouldBe(1);
        ProductIdsOf(await ListAsync(session.AccessToken)).ShouldBe([ShoppingSeed.Tomato]);
    }

    [Fact]
    public async Task AnAdmin_CanUseTheList()
    {
        await StartShoppingAsync();
        var session = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));

        await AddOkAsync(session.AccessToken, [], ShoppingSeed.Sugar);

        ProductIdsOf(await ListAsync(session.AccessToken)).ShouldBe([ShoppingSeed.Sugar]);
    }

    // ---------------------------------------------------------------- an account that holds no role any more

    /// <summary>A signed-in account whose roles were removed before it signed in (a downgraded or half-created account).</summary>
    private async Task<string> RolelessTokenAsync()
    {
        var user = await App.CreateUserAsync();
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var account = (await users.FindByIdAsync(user.Id.ToString())).ShouldNotBeNull();
            (await users.RemoveFromRoleAsync(account, Roles.User)).Succeeded.ShouldBeTrue();
        }

        return (await App.LoginAsync(user)).AccessToken;
    }

    [Fact]
    public async Task AnAccountWithoutAnyRole_CannotAdd_403_ButCanReadAndCleanUp()
    {
        await StartShoppingAsync();
        var token = await RolelessTokenAsync();

        using var add = await AddAsync(token, [], ShoppingSeed.Salt);
        using var read = await GetListAsync(token);
        using var remove = await RemoveManyAsync(token, ShoppingSeed.Salt);
        using var delete = await DeleteListAsync(token);

        await add.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        read.StatusCode.ShouldBe(HttpStatusCode.OK);
        remove.StatusCode.ShouldBe(HttpStatusCode.OK);
        delete.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task ADowngradedAccount_KeepsAndCanEmptyTheListItBuiltBefore()
    {
        await StartShoppingAsync();
        var user = await App.CreateUserAsync();
        var session = await App.LoginAsync(user);
        await AddOkAsync(session.AccessToken, [], ShoppingSeed.Salt);

        // The role is taken away; the (still valid) token is not what matters here, a new sign-in is.
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var account = (await users.FindByIdAsync(user.Id.ToString())).ShouldNotBeNull();
            await users.RemoveFromRoleAsync(account, Roles.User);
        }

        var downgraded = (await App.LoginAsync(user)).AccessToken;

        ProductIdsOf(await ListAsync(downgraded)).ShouldBe([ShoppingSeed.Salt]);
        using var add = await AddAsync(downgraded, [], ShoppingSeed.Sugar);
        add.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        using var clear = await DeleteListAsync(downgraded);
        clear.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await ListAsync(downgraded)).GetProperty("totalCount").GetInt32().ShouldBe(0);
    }

    // ---------------------------------------------------------------- 400 problems

    [Fact]
    public async Task AnEmptyProductList_Is400_NamingProductIds()
    {
        await StartShoppingAsync();
        var session = await SignInAsync();

        using var response = await AddAsync(session.AccessToken, [ShoppingSeed.Soup], Array.Empty<Guid>());

        (await response.ShouldBeValidationProblemAsync()).Select(Camel).ShouldContain("productIds");
    }

    [Fact]
    public async Task MoreThanThreeHundredRecipes_Is400_NamingRecipeIds()
    {
        await StartShoppingAsync();
        var session = await SignInAsync();
        var recipes = Enumerable.Range(1, 301).Select(_ => Guid.NewGuid()).ToArray();

        using var response = await AddAsync(session.AccessToken, recipes, ShoppingSeed.Tomato);

        (await response.ShouldBeValidationProblemAsync()).Select(Camel).ShouldContain("recipeIds");
    }

    [Fact]
    public async Task MoreThanFiveHundredProducts_Is400()
    {
        await StartShoppingAsync();
        var session = await SignInAsync();
        var products = Enumerable.Range(1, 501).Select(_ => Guid.NewGuid()).ToArray();

        using var response = await AddAsync(session.AccessToken, [], products);

        (await response.ShouldBeValidationProblemAsync()).Select(Camel).ShouldContain("productIds");
    }

    [Fact]
    public async Task DuplicateAndEmptyIds_Are400()
    {
        await StartShoppingAsync();
        var session = await SignInAsync();

        using var duplicates = await AddAsync(session.AccessToken, [], ShoppingSeed.Tomato, ShoppingSeed.Tomato);
        using var empty = await AddAsync(session.AccessToken, [], ShoppingSeed.Tomato, Guid.Empty);
        using var emptyRecipe = await AddAsync(session.AccessToken, [Guid.Empty], ShoppingSeed.Tomato);

        (await duplicates.ShouldBeValidationProblemAsync()).Select(Camel).ShouldContain("productIds");
        (await empty.ShouldBeValidationProblemAsync()).Select(Camel).ShouldContain("productIds[1]");
        (await emptyRecipe.ShouldBeValidationProblemAsync()).Select(Camel).ShouldContain("recipeIds[0]");
        (await WithDbAsync(db => Task.FromResult(db.ShoppingListItems.Count()))).ShouldBe(0);
    }

    [Fact]
    public async Task RemoveMany_RejectsAnEmptyListDuplicatesAndMoreThanTwoHundred()
    {
        await StartShoppingAsync();
        var session = await SignInAsync();

        using var none = await RemoveManyAsync(session.AccessToken);
        using var twice = await RemoveManyAsync(session.AccessToken, ShoppingSeed.Tomato, ShoppingSeed.Tomato);
        using var tooMany = await RemoveManyAsync(session.AccessToken, [.. Enumerable.Range(1, 201).Select(_ => Guid.NewGuid())]);

        (await none.ShouldBeValidationProblemAsync()).Select(Camel).ShouldContain("productIds");
        (await twice.ShouldBeValidationProblemAsync()).Select(Camel).ShouldContain("productIds");
        (await tooMany.ShouldBeValidationProblemAsync()).Select(Camel).ShouldContain("productIds");
    }

    [Fact]
    public async Task AnEmptyProductIdInTheRoute_Is400_NotA500()
    {
        await StartShoppingAsync();
        var session = await SignInAsync();

        using var check = await CheckAsync(session.AccessToken, Guid.Empty, true);
        using var remove = await RemoveAsync(session.AccessToken, Guid.Empty);

        (await check.ShouldBeValidationProblemAsync()).Select(Camel).ShouldContain("productId");
        (await remove.ShouldBeValidationProblemAsync()).Select(Camel).ShouldContain("productId");
    }

    [Fact]
    public async Task AMalformedBody_Is400_NotA500()
    {
        await StartShoppingAsync();
        var session = await SignInAsync();

        using var response = await SendRawAsync("POST", $"{ListUrl}/items", """{"recipeIds": "nope"}""", session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await WithDbAsync(db => Task.FromResult(db.ShoppingListItems.Count()))).ShouldBe(0);
    }

    private static string Camel(string name) =>
        string.Join('.', name.Split('.').Select(part => part.Length == 0 ? part : char.ToLowerInvariant(part[0]) + part[1..]));
}

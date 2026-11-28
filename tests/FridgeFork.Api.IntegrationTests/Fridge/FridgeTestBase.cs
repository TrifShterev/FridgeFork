using System.Globalization;
using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;

namespace FridgeFork.Api.IntegrationTests.Fridge;

/// <summary>
/// The shared plumbing of the server-fridge tests: start the API on the shopping seed (the same products: tomato, flour,
/// milk, egg, salt, basil, sugar with an English draft name, and the pending "mystery"), sign users in, call the routes,
/// read the answers. Each concrete class carries a <c>[Collection(DatabaseCollection.X)]</c> + <c>[Trait("DbGroup", "X")]</c> pair (X = A, B, C, D or Serial) and
/// <c>[Trait("Category", "Database")]</c> itself.
/// </summary>
public abstract class FridgeTestBase(SqlServerFixture database) : DatabaseTest(database)
{
    protected const string FridgeUrl = "/api/v1/me/fridge";
    protected const string ItemsUrl = "/api/v1/me/fridge/items";

    protected static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Starts the API on the shopping seed; <paramref name="maxItems"/> sets <c>Fridge:MaxItems</c>.</summary>
    protected Task StartFridgeAsync(int? maxItems = null)
    {
        IReadOnlyDictionary<string, string?>? settings = maxItems is { } max
            ? new Dictionary<string, string?> { ["Fridge:MaxItems"] = max.ToString(CultureInfo.InvariantCulture) }
            : null;
        return StartAsync(ShoppingSeed.SeedAsync, settings);
    }

    /// <summary>A fresh account of <paramref name="role"/> (no 2FA), signed in; returns the access token and id.</summary>
    protected async Task<(string Token, Guid UserId)> SignInAsync(string role = Roles.User)
    {
        if (role == Roles.Admin)
        {
            // An admin signs in with the authenticator (two steps); the fridge itself needs only a signed-in account.
            var admin = await App.CreateUserAsync(role);
            var adminSession = await App.LoginAdminAsync(admin);
            return (adminSession.AccessToken, admin.Id);
        }

        var session = await App.LoginAsync(await App.CreateUserAsync(role, enrolled: false));
        return (session.AccessToken, session.UserId);
    }

    // ---------------------------------------------------------------- the routes

    protected Task<HttpResponseMessage> GetFridgeAsync(string? bearer, string? lang = "en") =>
        App.GetAsync(lang is null ? FridgeUrl : $"{FridgeUrl}?lang={lang}", bearer);

    protected Task<HttpResponseMessage> AddAsync(string? bearer, object body, string? lang = null) =>
        App.PostAsync(lang is null ? ItemsUrl : $"{ItemsUrl}?lang={lang}", body, bearer);

    protected Task<HttpResponseMessage> PatchItemAsync(string? bearer, Guid productId, object body) =>
        App.SendAsync(HttpMethod.Patch, $"{ItemsUrl}/{productId}", body, bearer);

    protected Task<HttpResponseMessage> DeleteItemAsync(string? bearer, Guid productId) =>
        App.SendAsync(HttpMethod.Delete, $"{ItemsUrl}/{productId}", bearer: bearer);

    protected Task<HttpResponseMessage> ClearFridgeAsync(string? bearer) =>
        App.SendAsync(HttpMethod.Delete, FridgeUrl, bearer: bearer);

    // ---------------------------------------------------------------- bodies

    /// <summary>One item of an add: <c>{ productId, quantity?, expiresOn? }</c>.</summary>
    protected static object Item(Guid productId, object? quantity = null, string? expiresOn = null) =>
        new { productId, quantity, expiresOn };

    protected static object Gram(decimal amount) => new { unit = "gram", amount };

    protected static object Piece(decimal amount) => new { unit = "piece", amount };

    // ---------------------------------------------------------------- reading the answers

    /// <summary>GET the fridge and return its JSON (asserts 200).</summary>
    protected async Task<JsonElement> FridgeOkAsync(string? bearer, string? lang = "en")
    {
        using var response = await GetFridgeAsync(bearer, lang);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    /// <summary>POST an add and return its JSON (asserts 200).</summary>
    protected async Task<JsonElement> AddOkAsync(string? bearer, object body, string? lang = null)
    {
        using var response = await AddAsync(bearer, body, lang);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    protected static JsonElement ItemOf(JsonElement fridge, Guid productId) =>
        fridge.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("productId").GetGuid() == productId);

    protected static Guid[] ProductIdsOf(JsonElement fridge) =>
        [.. fridge.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("productId").GetGuid())];

    /// <summary>"200 gram" / "3 piece" / "null" for a quantity element.</summary>
    protected static string Amount(JsonElement quantity)
    {
        if (quantity.ValueKind == JsonValueKind.Null)
        {
            return "null";
        }

        var unit = quantity.GetProperty("unit").GetString()!;
        return quantity.GetProperty("amount").ValueKind == JsonValueKind.Null
            ? unit
            : quantity.GetProperty("amount").GetDecimal().ToString("0.####", CultureInfo.InvariantCulture) + " " + unit;
    }

    /// <summary>The number of fridge rows of a user, read over the administrator connection.</summary>
    protected async Task<int> RowCountAsync(Guid userId) =>
        await WithDbAsync(db => Task.FromResult(db.UserFridgeItems.Count(i => db.Fridges.Any(f => f.Id == i.FridgeId && f.UserId == userId))));

    protected async Task<T> WithDbAsync<T>(Func<FridgeForkDbContext, Task<T>> action)
    {
        await using var db = Database.CreateDbContext();
        return await action(db);
    }

    protected void AdvanceClock(TimeSpan by) => App.Clock.Advance(by);
}

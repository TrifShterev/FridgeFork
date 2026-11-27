using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.ShoppingList;

/// <summary>
/// The shared plumbing of the shopping-list integration tests: start the API on <see cref="ShoppingSeed"/>, sign users
/// in, call the six routes, read the list. Each test class carries a <c>[Collection(DatabaseCollection.X)]</c> + <c>[Trait("DbGroup", "X")]</c> pair (X = A, B, C, D or Serial) and
/// <c>[Trait("Category", "Database")]</c> itself.
/// </summary>
public abstract class ShoppingListTestBase(SqlServerFixture database) : DatabaseTest(database)
{
    protected const string ListUrl = "/api/v1/me/shopping-list";

    protected static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Starts the API on the shopping seed; <paramref name="maxItems"/> sets <c>ShoppingList:MaxItems</c>.</summary>
    protected Task StartShoppingAsync(int? maxItems = null)
    {
        IReadOnlyDictionary<string, string?>? settings = maxItems is { } max
            ? new Dictionary<string, string?> { ["ShoppingList:MaxItems"] = max.ToString(System.Globalization.CultureInfo.InvariantCulture) }
            : null;
        return StartAsync(ShoppingSeed.SeedAsync, settings);
    }

    /// <summary>A fresh account of <paramref name="role"/> (no 2FA), signed in; returns the session.</summary>
    protected async Task<ApiSession> SignInAsync(string role = Roles.User) => await App.LoginAsync(await App.CreateUserAsync(role));

    // ---------------------------------------------------------------- the six routes

    protected Task<HttpResponseMessage> GetListAsync(string token, string? lang = "en") =>
        App.GetAsync(lang is null ? ListUrl : $"{ListUrl}?lang={lang}", token);

    protected Task<HttpResponseMessage> AddAsync(string token, Guid[] recipes, params Guid[] products) =>
        App.PostAsync($"{ListUrl}/items", new { recipeIds = recipes, productIds = products }, token);

    protected Task<HttpResponseMessage> CheckAsync(string token, Guid productId, bool isChecked) =>
        App.SendAsync(HttpMethod.Patch, $"{ListUrl}/items/{productId}", new { isChecked }, token);

    protected Task<HttpResponseMessage> RemoveAsync(string token, Guid productId) =>
        App.SendAsync(HttpMethod.Delete, $"{ListUrl}/items/{productId}", bearer: token);

    protected Task<HttpResponseMessage> RemoveManyAsync(string token, params Guid[] productIds) =>
        App.PostAsync($"{ListUrl}/items/remove", new { productIds }, token);

    protected Task<HttpResponseMessage> DeleteListAsync(string token) =>
        App.SendAsync(HttpMethod.Delete, ListUrl, bearer: token);

    // ---------------------------------------------------------------- reading the answers

    /// <summary>GET the list and return its JSON (asserts 200).</summary>
    protected async Task<JsonElement> ListAsync(string token, string? lang = "en")
    {
        using var response = await GetListAsync(token, lang);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    /// <summary>POST an add and return its JSON (asserts 200).</summary>
    protected async Task<JsonElement> AddOkAsync(string token, Guid[] recipes, params Guid[] products)
    {
        using var response = await AddAsync(token, recipes, products);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    protected static JsonElement ItemOf(JsonElement list, Guid productId) =>
        list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("productId").GetGuid() == productId);

    protected static Guid[] ProductIdsOf(JsonElement list) =>
        [.. list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("productId").GetGuid())];

    protected static string?[] SourceTitles(JsonElement item) =>
        [.. item.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("title").GetString())];

    protected static Guid[] SourceRecipeIds(JsonElement item) =>
        [.. item.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("recipeId").GetGuid())];

    /// <summary>"350 g" / "1.25 kg" / "3-4 tablespoon" / "null": a quantity element rendered for a readable assertion.</summary>
    protected static string Amount(JsonElement quantity)
    {
        if (quantity.ValueKind == JsonValueKind.Null)
        {
            return "null";
        }

        var unit = quantity.GetProperty("unit").GetString()!;
        if (quantity.GetProperty("amount").ValueKind == JsonValueKind.Null)
        {
            return unit;
        }

        var amount = quantity.GetProperty("amount").GetDecimal().ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        if (quantity.TryGetProperty("amountMax", out var max) && max.ValueKind != JsonValueKind.Null)
        {
            amount += "-" + max.GetDecimal().ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        }

        return $"{amount} {unit}";
    }

    protected static string TotalOf(JsonElement item) => Amount(item.GetProperty("total"));

    // ---------------------------------------------------------------- the database and the in-memory index

    /// <summary>Re-reads the catalogue index from the database, as <c>POST /admin/catalogue/reload</c> does.</summary>
    protected async Task ReloadIndexAsync()
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CatalogueIndexRefresher>().ReloadAsync(Token);
    }

    /// <summary>Runs <paramref name="action"/> on a context over the administrator connection (arrange and assert).</summary>
    protected async Task<T> WithDbAsync<T>(Func<FridgeForkDbContext, Task<T>> action)
    {
        await using var db = Database.CreateDbContext();
        return await action(db);
    }

    protected Task WithDbAsync(Func<FridgeForkDbContext, Task> action) =>
        WithDbAsync(async db =>
        {
            await action(db);
            return 0;
        });
}

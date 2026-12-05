using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Retailers;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.ShoppingBasket;

/// <summary>
/// The remembered shop per country (<c>PUT /me/shopping-basket/preference</c>): the round trip through the retailer list,
/// one row per (user, country), the atomic upsert under concurrency, and the store's foreign-key mapping.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class BasketPreferenceTests(SqlServerFixture database) : BasketTestBase(database)
{
    private Task<List<UserShoppingPreference>> RowsAsync(Guid? userId = null) =>
        WithDbAsync(db => db.UserShoppingPreferences.AsNoTracking().Where(p => userId == null || p.UserId == userId).OrderBy(p => p.CountryCode).ToListAsync(Token));

    private async Task<string?> PreferredAsync(string token, string country)
    {
        var answer = await RetailersOkAsync(token, country);
        return answer.GetProperty("preferredRetailerCode").GetString();
    }

    [Fact]
    public async Task ThePreference_RoundTripsThroughTheRetailerList_PerCountry()
    {
        await StartBasketAsync();
        await AddRetailerAsync("fi-a", "FI");
        await AddRetailerAsync("fi-b", "FI");
        await AddRetailerAsync("bg-a", "BG", language: Language.Bg);
        var (user, session) = await AccountAsync();
        (await PreferredAsync(session.AccessToken, "FI")).ShouldBeNull();

        using (var put = await PreferAsync(session.AccessToken, "fi-b"))
        {
            put.StatusCode.ShouldBe(HttpStatusCode.NoContent);
            (await put.Content.ReadAsStringAsync(Token)).ShouldBeEmpty();
        }

        (await PreferredAsync(session.AccessToken, "FI")).ShouldBe("fi-b");
        (await PreferredAsync(session.AccessToken, "BG")).ShouldBeNull("the preference is per country");
        var rows = await RowsAsync(user.Id);
        rows.Select(r => r.CountryCode).ShouldBe(["FI"]);
    }

    [Fact]
    public async Task TheCountryOfTheRetailer_IsTheKey_AndASecondShopOfTheSameCountryOverwrites()
    {
        await StartBasketAsync();
        var a = await AddRetailerAsync("fi-a", "FI");
        var b = await AddRetailerAsync("fi-b", "FI");
        var bg = await AddRetailerAsync("bg-a", "BG", language: Language.Bg);
        var (user, session) = await AccountAsync();

        using (await PreferAsync(session.AccessToken, "fi-a")) { }
        using (await PreferAsync(session.AccessToken, "bg-a")) { }
        using (await PreferAsync(session.AccessToken, "fi-b")) { }

        var rows = await RowsAsync(user.Id);
        rows.Count.ShouldBe(2);
        rows.Single(r => r.CountryCode == "FI").RetailerId.ShouldBe(b);
        rows.Single(r => r.CountryCode == "BG").RetailerId.ShouldBe(bg);
        a.ShouldNotBe(b);
        (await PreferredAsync(session.AccessToken, "FI")).ShouldBe("fi-b");
        (await PreferredAsync(session.AccessToken, "BG")).ShouldBe("bg-a");
    }

    [Fact]
    public async Task TheUpdateTime_IsRefreshed_OnOverwrite()
    {
        await StartBasketAsync();
        await AddRetailerAsync("fi-a", "FI");
        await AddRetailerAsync("fi-b", "FI");
        var (user, session) = await AccountAsync();
        using (await PreferAsync(session.AccessToken, "fi-a")) { }
        var first = (await RowsAsync(user.Id)).Single().UpdatedAt;

        using (await PreferAsync(session.AccessToken, "fi-b")) { }

        var second = (await RowsAsync(user.Id)).Single();
        second.UpdatedAt.ShouldBeGreaterThanOrEqualTo(first);
        second.UpdatedAt.ShouldBe(App.Clock.GetUtcNow().UtcDateTime, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Preferences_ArePerUser()
    {
        await StartBasketAsync();
        await AddRetailerAsync("fi-a", "FI");
        await AddRetailerAsync("fi-b", "FI");
        var (_, one) = await AccountAsync();
        var (_, two) = await AccountAsync();

        using (await PreferAsync(one.AccessToken, "fi-a")) { }
        using (await PreferAsync(two.AccessToken, "fi-b")) { }

        (await PreferredAsync(one.AccessToken, "FI")).ShouldBe("fi-a");
        (await PreferredAsync(two.AccessToken, "FI")).ShouldBe("fi-b");
    }

    [Fact]
    public async Task APreferenceForAnInvisibleRetailer_Is404_AndWritesNothing()
    {
        await StartBasketAsync();
        await AddRetailerAsync("secret", "FI", RetailerVisibility.Restricted);
        await AddRetailerAsync("off", "FI", enabled: false);
        var (_, session) = await AccountAsync();

        foreach (var code in new[] { "secret", "off", "ghost" })
        {
            using var response = await PreferAsync(session.AccessToken, code);
            await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        }

        (await RowsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task TheRememberedShop_IsNotReturned_WhenItIsNoLongerVisible_ButTheRowStays()
    {
        await StartBasketAsync();
        var a = await AddRetailerAsync("fi-a", "FI");
        await AddRetailerAsync("fi-b", "FI");
        var (_, session) = await AccountAsync();
        using (await PreferAsync(session.AccessToken, "fi-a")) { }

        await SetRetailerAsync(a, r => r.IsEnabled = false);

        (await PreferredAsync(session.AccessToken, "FI")).ShouldBeNull();
        (await RowsAsync()).Count.ShouldBe(1);
        await SetRetailerAsync(a, r => r.IsEnabled = true);
        (await PreferredAsync(session.AccessToken, "FI")).ShouldBe("fi-a");
    }

    [Fact]
    public async Task TheRememberedShop_OfARestrictedRetailer_VanishesWhenTheGrantIsRevoked()
    {
        await StartBasketAsync();
        var id = await AddRetailerAsync("secret", "FI", RetailerVisibility.Restricted);
        var (user, session) = await AccountAsync();
        await GrantUserAsync(id, user.Id);
        using (await PreferAsync(session.AccessToken, "secret")) { }
        (await PreferredAsync(session.AccessToken, "FI")).ShouldBe("secret");

        await WithDbAsync(db => db.RetailerAccessGrants.ExecuteDeleteAsync(Token));

        (await PreferredAsync(session.AccessToken, "FI")).ShouldBeNull();
    }

    // ---------------------------------------------------------------- concurrency

    [Fact]
    public async Task ConcurrentUpserts_OfTheSameKey_AllSucceed_AndLeaveOneRow()
    {
        await StartBasketAsync();
        await AddRetailerAsync("fi-a", "FI");
        await AddRetailerAsync("fi-b", "FI");
        var (user, session) = await AccountAsync();
        const int attempts = 24;
        var gate = new TaskCompletionSource();

        var calls = Enumerable.Range(0, attempts).Select(async i =>
        {
            await gate.Task;
            using var response = await PreferAsync(session.AccessToken, i % 2 == 0 ? "fi-a" : "fi-b");
            return response.StatusCode;
        }).ToList();
        gate.SetResult();
        var statuses = await Task.WhenAll(calls);

        statuses.ShouldAllBe(s => s == HttpStatusCode.NoContent);
        (await RowsAsync(user.Id)).Count.ShouldBe(1);
        (await PreferredAsync(session.AccessToken, "FI")).ShouldBeOneOf("fi-a", "fi-b");
    }

    [Fact]
    public async Task ConcurrentFirstWrites_OfManyUsers_NeverCollide()
    {
        await StartBasketAsync();
        await AddRetailerAsync("fi-a", "FI");
        var accounts = new List<(TestUser User, ApiSession Session)>();
        for (var i = 0; i < 8; i++)
        {
            accounts.Add(await AccountAsync());
        }

        var gate = new TaskCompletionSource();
        var calls = accounts.SelectMany(a => Enumerable.Range(0, 3).Select(async _ =>
        {
            await gate.Task;
            using var response = await PreferAsync(a.Session.AccessToken, "fi-a");
            return response.StatusCode;
        })).ToList();
        gate.SetResult();

        (await Task.WhenAll(calls)).ShouldAllBe(s => s == HttpStatusCode.NoContent);
        (await RowsAsync()).Count.ShouldBe(8);
    }

    // ---------------------------------------------------------------- the store directly

    private async Task<T> WithStoreAsync<T>(Func<IUserShoppingPreferenceStore, Task<T>> action)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IUserShoppingPreferenceStore>());
    }

    [Fact]
    public async Task Store_UnknownRetailer_IsEntityNotFound_AndWritesNothing()
    {
        await StartBasketAsync();
        var (user, _) = await AccountAsync();

        await Should.ThrowAsync<EntityNotFoundException>(async () =>
            await WithStoreAsync(async store =>
            {
                await store.SetAsync(user.Id, "FI", Guid.NewGuid(), Token);
                return 0;
            }));
        (await RowsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Store_UnknownUser_IsEntityNotFound()
    {
        await StartBasketAsync();
        var retailer = await AddRetailerAsync("fi-a");

        await Should.ThrowAsync<EntityNotFoundException>(async () =>
            await WithStoreAsync(async store =>
            {
                await store.SetAsync(Guid.NewGuid(), "FI", retailer, Token);
                return 0;
            }));
        (await RowsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Store_GetRetailerId_ReadsTheOwnRowOnly()
    {
        await StartBasketAsync();
        var retailer = await AddRetailerAsync("fi-a");
        var (user, _) = await AccountAsync();
        var (other, _) = await AccountAsync();
        await WithStoreAsync(async store =>
        {
            await store.SetAsync(user.Id, "FI", retailer, Token);
            return 0;
        });

        (await WithStoreAsync(s => s.GetRetailerIdAsync(user.Id, "FI", Token) as Task<Guid?>)).ShouldBe(retailer);
        (await WithStoreAsync(s => s.GetRetailerIdAsync(other.Id, "FI", Token) as Task<Guid?>)).ShouldBeNull();
        (await WithStoreAsync(s => s.GetRetailerIdAsync(user.Id, "BG", Token) as Task<Guid?>)).ShouldBeNull();
    }
}

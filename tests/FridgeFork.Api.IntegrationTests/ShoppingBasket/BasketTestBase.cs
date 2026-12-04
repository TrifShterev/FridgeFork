using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.ShoppingBasket;

/// <summary>
/// The plumbing of the Smart Shopping Basket integration tests: the shopping seed (products, recipes), retailers inserted
/// straight into the database (the stores read them live, so they may be added after the host started), Pro shoppers,
/// organization members, admins and the calls. Concrete classes carry the collection and the traits themselves.
/// </summary>
public abstract class BasketTestBase(SqlServerFixture database) : ShoppingListTestBase(database)
{
    protected const string BasketUrl = "/api/v1/me/shopping-basket";
    protected const string RetailersUrl = "/api/v1/me/shopping-basket/retailers";
    protected const string AdminRetailersUrl = "/api/v1/admin/retailers";

    /// <summary>A throwaway host name under the Testing allowlist (<c>e2e.test</c>).</summary>
    protected static string HostOf(string code) => $"{code}.e2e.test";

    protected Task StartBasketAsync(IReadOnlyDictionary<string, string?>? settings = null) => StartAsync(ShoppingSeed.SeedAsync, settings);

    // ---------------------------------------------------------------- retailers (database)

    /// <summary>Inserts a retailer (id returned). Defaults: public, enabled, consumer, Finnish terms, <c>https://{code}.e2e.test</c>.</summary>
    protected async Task<Guid> AddRetailerAsync(
        string code,
        string country = "FI",
        RetailerVisibility visibility = RetailerVisibility.Public,
        bool enabled = true,
        int sort = 0,
        RetailerKind kind = RetailerKind.Consumer,
        Language language = Language.Fi,
        string? name = null,
        string? home = null,
        string? search = null,
        string? product = null)
    {
        var id = Guid.NewGuid();
        var host = HostOf(code);
        var now = DateTime.UtcNow;
        await WithDbAsync(async db =>
        {
            db.Retailers.Add(new Retailer
            {
                Id = id,
                Code = code,
                Name = name ?? "Shop " + code,
                CountryCode = country,
                Kind = kind,
                Visibility = visibility,
                IsEnabled = enabled,
                SortOrder = sort,
                HomeUrl = home ?? $"https://{host}/",
                SearchUrlTemplate = search ?? $"https://{host}/search?q={{q}}",
                ProductUrlTemplate = product,
                SearchLanguage = language,
                Capabilities = RetailerCapabilities.SearchLink,
                CreatedAt = now,
                UpdatedAt = now,
            });
            await db.SaveChangesAsync(Token);
        });
        return id;
    }

    protected Task SetRetailerAsync(Guid id, Action<Retailer> change) =>
        WithDbAsync(async db =>
        {
            var retailer = await db.Retailers.SingleAsync(r => r.Id == id, Token);
            change(retailer);
            await db.SaveChangesAsync(Token);
        });

    protected Task GrantUserAsync(Guid retailerId, Guid userId, string? note = null) => GrantAsync(retailerId, userId, null, note);

    protected Task GrantOrganizationAsync(Guid retailerId, Guid organizationId) => GrantAsync(retailerId, null, organizationId, null);

    private Task GrantAsync(Guid retailerId, Guid? userId, Guid? organizationId, string? note) =>
        WithDbAsync(async db =>
        {
            db.RetailerAccessGrants.Add(new RetailerAccessGrant
            {
                Id = Guid.NewGuid(),
                RetailerId = retailerId,
                UserId = userId,
                OrganizationId = organizationId,
                GrantedAt = DateTime.UtcNow,
                GrantedByUserId = userId ?? Guid.Empty,
                Note = note,
            });
            await db.SaveChangesAsync(Token);
        });

    // ---------------------------------------------------------------- hints (database)

    protected Task SetTermAsync(Guid productId, Language lang, string? term, ShopHintStatus? status) =>
        WithDbAsync(async db =>
        {
            var translation = await db.ProductTranslations.SingleAsync(t => t.ProductId == productId && t.Lang == lang, Token);
            translation.ShopSearchTerm = term;
            translation.ShopSearchTermStatus = status;
            await db.SaveChangesAsync(Token);
        });

    protected Task SetPackAsync(Guid productId, Quantity? pack, ShopHintStatus? status) =>
        WithDbAsync(async db =>
        {
            var product = await db.Products.SingleAsync(p => p.Id == productId, Token);
            product.TypicalPack = pack;
            product.TypicalPackStatus = status;
            await db.SaveChangesAsync(Token);
        });

    // ---------------------------------------------------------------- people

    /// <summary>A signed-in account of <paramref name="role"/> (no organization).</summary>
    protected async Task<(TestUser User, ApiSession Session)> AccountAsync(string role = Roles.Pro, string? country = null)
    {
        var user = await App.CreateUserAsync(role);
        if (country is not null)
        {
            await SetUserCountryAsync(user.Id, country);
        }

        return (user, await App.LoginAsync(user));
    }

    protected async Task SetUserCountryAsync(Guid userId, string? country)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var account = (await users.FindByIdAsync(userId.ToString())).ShouldNotBeNull();
        account.CountryCode = country;
        (await users.UpdateAsync(account)).Succeeded.ShouldBeTrue();
    }

    protected async Task<Guid> OrganizationAsync(string? country = null, bool active = true, string? name = null)
    {
        var id = await App.CreateOrganizationAsync(name, active: active);
        if (country is not null)
        {
            await WithDbAsync(async db =>
            {
                (await db.Organizations.SingleAsync(o => o.Id == id, Token)).CountryCode = country;
                await db.SaveChangesAsync(Token);
            });
        }

        return id;
    }

    protected async Task<(TestUser User, ApiSession Session)> MemberAsync(Guid organizationId, RoleLevel level = RoleLevel.Pro)
    {
        var user = await App.CreateOrganizationMemberAsync(organizationId, level);
        return (user, await App.LoginAsync(user));
    }

    protected async Task<(TestUser User, ApiSession Session)> AdminAsync(bool superAdmin = false)
    {
        var user = await App.CreateUserAsync(Roles.Admin);
        if (superAdmin)
        {
            await using var scope = App.Factory.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
            {
                (await roles.CreateAsync(new IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
            }

            (await users.AddToRoleAsync((await users.FindByIdAsync(user.Id.ToString())).ShouldNotBeNull(), Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        }

        return (user, await App.LoginAdminAsync(user));
    }

    // ---------------------------------------------------------------- calls

    protected Task<HttpResponseMessage> RetailersAsync(string? token, string? country = null, string? lang = null)
    {
        var query = new List<string>();
        if (country is not null)
        {
            query.Add("country=" + country);
        }

        if (lang is not null)
        {
            query.Add("lang=" + lang);
        }

        return App.GetAsync(RetailersUrl + (query.Count == 0 ? string.Empty : "?" + string.Join('&', query)), token);
    }

    protected Task<HttpResponseMessage> BasketAsync(string? token, string? retailer, string? lang = "en") =>
        App.GetAsync($"{BasketUrl}?retailer={retailer}" + (lang is null ? string.Empty : $"&lang={lang}"), token);

    protected Task<HttpResponseMessage> PreferAsync(string? token, string retailerCode) =>
        App.SendAsync(HttpMethod.Put, BasketUrl + "/preference", new { retailerCode }, token);

    protected async Task<JsonElement> RetailersOkAsync(string token, string? country = null, string? lang = null)
    {
        using var response = await RetailersAsync(token, country, lang);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    protected async Task<JsonElement> BasketOkAsync(string token, string retailer, string? lang = "en")
    {
        using var response = await BasketAsync(token, retailer, lang);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    protected static string[] CodesOf(JsonElement retailers) =>
        [.. retailers.GetProperty("retailers").EnumerateArray().Select(r => r.GetProperty("code").GetString()!)];

    protected static string[] CountriesOf(JsonElement retailers) =>
        [.. retailers.GetProperty("countries").EnumerateArray().Select(c => c.GetString()!)];

    protected static JsonElement BasketItem(JsonElement basket, Guid productId) =>
        basket.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("productId").GetGuid() == productId);

    /// <summary>The body of a problem answer without its per-request <c>traceId</c>, for comparing two answers.</summary>
    protected static async Task<string> ProblemShapeAsync(HttpResponseMessage response)
    {
        var json = await TestApp.JsonAsync(response);
        return string.Join('|', json.EnumerateObject().Where(p => p.Name is not "traceId").OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => p.Name + "=" + p.Value.GetRawText()))
            + "|status=" + (int)response.StatusCode;
    }
}

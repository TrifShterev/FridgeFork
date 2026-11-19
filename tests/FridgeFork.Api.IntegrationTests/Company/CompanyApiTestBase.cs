using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.Kitchen;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>An organization with its company admin, signed in.</summary>
/// <param name="OrganizationId">The organization.</param>
/// <param name="Admin">The company admin's account.</param>
/// <param name="AdminSession">Their session (no second factor: a company admin signs in with the password only).</param>
public sealed record Tenant(Guid OrganizationId, TestUser Admin, ApiSession AdminSession);

/// <summary>An account and its session.</summary>
public sealed record Member(TestUser User, ApiSession Session);

/// <summary>
/// The shared plumbing of the company tests: the shopping seed (products and recipes), an organization with its company
/// admin, members and outsiders by plan, the <c>/company</c> and <c>/admin/organizations</c> routes and the problem
/// assertions. Concrete classes carry the collection and trait themselves.
/// </summary>
public abstract class CompanyApiTestBase(SqlServerFixture database) : KitchenApiTestBase(database)
{
    protected const string OrganizationsUrl = "/api/v1/admin/organizations";
    protected const string CompanyUrl = "/api/v1/company";
    protected const string MeRecipesUrl = "/api/v1/me/recipes";

    /// <summary>Starts the API on the shopping seed, creates an organization and a signed-in company admin.</summary>
    protected async Task<Tenant> StartTenantAsync(IReadOnlyDictionary<string, string?>? settings = null, string? organizationName = null)
    {
        await StartSeededAsync(settings);
        return await NewTenantAsync(organizationName);
    }

    /// <summary>Another organization with a signed-in company admin (the API is already started).</summary>
    protected async Task<Tenant> NewTenantAsync(string? organizationName = null)
    {
        var organizationId = await App.CreateOrganizationAsync(organizationName);
        var admin = await App.CreateCompanyAdminAsync(organizationId);
        return new Tenant(organizationId, admin, await App.LoginAsync(admin));
    }

    /// <summary>A signed-in member of the organization at <paramref name="level"/>.</summary>
    protected async Task<Member> MemberAsync(Guid organizationId, RoleLevel level = RoleLevel.User)
    {
        var user = await App.CreateOrganizationMemberAsync(organizationId, level);
        return new Member(user, await App.LoginAsync(user));
    }

    /// <summary>A signed-in account with no organization at <paramref name="level"/>.</summary>
    protected async Task<Member> OutsiderAsync(RoleLevel level = RoleLevel.Pro)
    {
        var (user, session) = await SignedInAsync(level);
        return new Member(user, session);
    }

    // ---------------------------------------------------------------- requests

    protected Task<HttpResponseMessage> GetAsync(string path, string? bearer) => App.GetAsync(path, bearer);

    protected Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? bearer, object? body = null, string? ifMatch = null) =>
        App.SendAsync(
            method,
            path,
            body,
            bearer,
            headers: ifMatch is null ? null : new Dictionary<string, string> { ["If-Match"] = ifMatch });

    /// <summary>Asserts <paramref name="expected"/> and returns the body.</summary>
    protected static async Task<JsonElement> JsonOkAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    /// <summary>
    /// Asserts a problem answer: status, problem <c>type</c> slug and, when given, the stable <c>code</c> member.
    /// Disposes the response.
    /// </summary>
    protected static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string slug, string? code = null)
    {
        using (response)
        {
            var problem = await response.ShouldBeProblemAsync(status, slug);
            if (code is not null)
            {
                problem.GetProperty("code").GetString().ShouldBe(code);
            }
        }
    }

    protected static Task AssertForbiddenAsync(HttpResponseMessage response, string? code = null) =>
        AssertProblemAsync(response, HttpStatusCode.Forbidden, "forbidden", code);

    protected static Task AssertNotFoundAsync(HttpResponseMessage response) =>
        AssertProblemAsync(response, HttpStatusCode.NotFound, "not-found");

    protected static Task AssertConflictAsync(HttpResponseMessage response, string code) =>
        AssertProblemAsync(response, HttpStatusCode.Conflict, "conflict", code);

    // ---------------------------------------------------------------- company routes

    protected static string UserUrl(Guid userId) => $"{CompanyUrl}/users/{userId}";

    protected static string FridgesUrl(Guid userId) => $"{UserUrl(userId)}/fridges";

    /// <summary>The member's main fridge id, read through the company tools.</summary>
    protected async Task<Guid> MainFridgeOfAsync(Guid memberId, string companyAdminBearer)
    {
        using var response = await GetAsync(FridgesUrl(memberId), companyAdminBearer);
        var json = await JsonOkAsync(response);
        return json.GetProperty("fridges").EnumerateArray().Single(f => f.GetProperty("isMain").GetBoolean()).GetProperty("id").GetGuid();
    }

    /// <summary>The member creates an extra fridge (needs Pro or Premium) and returns its id.</summary>
    protected async Task<Guid> CreateExtraFridgeAsync(string memberBearer, string name)
    {
        using var response = await App.PostAsync("/api/v1/me/fridges", new { name }, memberBearer);
        return (await JsonOkAsync(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }

    /// <summary>The member adds a product to the fridge they have active (the main one unless switched).</summary>
    protected async Task AddToOwnFridgeAsync(string memberBearer, params Guid[] products)
    {
        using var response = await App.PostAsync("/api/v1/me/fridge/items", new { items = products.Select(p => new { productId = p }).ToArray() }, memberBearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
    }

    // ---------------------------------------------------------------- recipes

    /// <summary>A valid one-ingredient English recipe; <paramref name="visibility"/> is <c>private</c> or <c>public</c>.</summary>
    protected static object RecipeBody(string title, string visibility) => new
    {
        lang = "en",
        title,
        description = (string?)null,
        baseServings = 2,
        minutes = 20,
        prepMinutes = (int?)null,
        cookMinutes = (int?)null,
        difficulty = (string?)null,
        course = "starter",
        cuisine = (string?)null,
        ingredients = new[]
        {
            new { productId = ShoppingSeed.Tomato, quantity = new { unit = "gram", amount = 300 }, isOptional = false, note = (string?)null },
        },
        steps = new[] { "Cook it." },
        visibility,
    };

    /// <summary>Submits a recipe as <paramref name="bearer"/> (asserts 201) and returns its id and slug.</summary>
    protected async Task<(Guid Id, string Slug)> SubmitRecipeAsync(string bearer, string title, string visibility)
    {
        using var response = await App.PostAsync(MeRecipesUrl, RecipeBody(title, visibility), bearer);
        var json = await JsonOkAsync(response, HttpStatusCode.Created);
        return (json.GetProperty("id").GetGuid(), json.GetProperty("slug").GetString()!);
    }

    /// <summary>The recipe's etag as the company admin sees it (<c>If-Match</c> of the decisions).</summary>
    protected async Task<string> CompanyEtagAsync(string companyAdminBearer, Guid recipeId)
    {
        using var response = await GetAsync($"{CompanyUrl}/submissions/{recipeId}", companyAdminBearer);
        return (await JsonOkAsync(response)).GetProperty("etag").GetString()!;
    }

    /// <summary>The company admin approves the recipe (asserts 200) and returns it.</summary>
    protected async Task<JsonElement> CompanyApproveAsync(string companyAdminBearer, Guid recipeId)
    {
        var etag = await CompanyEtagAsync(companyAdminBearer, recipeId);
        using var response = await SendAsync(HttpMethod.Post, $"{CompanyUrl}/submissions/{recipeId}/approve", companyAdminBearer, ifMatch: etag);
        return await JsonOkAsync(response);
    }

    /// <summary>The recipe page as a viewer (guest when <paramref name="bearer"/> is null).</summary>
    protected Task<HttpResponseMessage> OpenRecipeAsync(string slug, string? bearer) =>
        App.GetAsync($"/api/v1/recipes/{slug}?lang=en", bearer);

    // ---------------------------------------------------------------- audit

    /// <summary>The audit rows of an action (oldest first), parsed details included.</summary>
    protected async Task<List<(Domain.Moderation.AuditLog Row, JsonElement Details)>> AuditDetailsAsync(string action)
    {
        var rows = await App.AuditAsync(action);
        return [.. rows.Select(r => (r, r.DetailsJson is { Length: > 0 } text ? JsonDocument.Parse(text).RootElement.Clone() : default))];
    }
}

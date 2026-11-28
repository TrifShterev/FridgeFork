using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// The whole sharing flow: a member submits a private recipe, the company admin approves it, and then every colleague can open
/// it (<c>isCompanyShared</c>) and find it under <c>GET /me/company-recipes</c>, while the public, outsiders, guests and pending
/// or rejected states never see it. It stays out of suggestions, counts against a colleague's saved cap, and survives an
/// organization deactivation but not the author's deletion.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class CompanySharedRecipeFlowTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    private sealed record Flow(Tenant Tenant, Member Author, Member Colleague, Member Outsider, Guid RecipeId, string Slug);

    /// <summary>An approved private recipe of <c>Author</c>, with a colleague in the same company and an outsider with none.</summary>
    private async Task<Flow> StartFlowAsync(bool approve = true)
    {
        var tenant = await StartTenantAsync();
        var author = await MemberAsync(tenant.OrganizationId, RoleLevel.User);
        var colleague = await MemberAsync(tenant.OrganizationId, RoleLevel.User);
        var outsider = await OutsiderAsync(RoleLevel.Premium);
        var (id, slug) = await SubmitRecipeAsync(author.Session.AccessToken, "Shared goulash", "private");
        if (approve)
        {
            await CompanyApproveAsync(tenant.AdminSession.AccessToken, id);
        }

        return new Flow(tenant, author, colleague, outsider, id, slug);
    }

    [Fact]
    public async Task AColleague_OpensTheApprovedRecipe_MarkedAsCompanyShared()
    {
        var flow = await StartFlowAsync();

        using var response = await OpenRecipeAsync(flow.Slug, flow.Colleague.Session.AccessToken);

        var json = await JsonOkAsync(response);
        json.GetProperty("isCompanyShared").GetBoolean().ShouldBeTrue();
        json.GetProperty("isMine").GetBoolean().ShouldBeFalse();
        json.GetProperty("visibility").GetString().ShouldBe("private");
        json.GetProperty("title").GetString().ShouldBe("Shared goulash");
    }

    [Fact]
    public async Task TheCompanyAdmin_AndTheAuthor_AlsoOpenIt()
    {
        var flow = await StartFlowAsync();

        var asAdmin = await JsonOkAsync(await OpenRecipeAsync(flow.Slug, flow.Tenant.AdminSession.AccessToken));
        var asAuthor = await JsonOkAsync(await OpenRecipeAsync(flow.Slug, flow.Author.Session.AccessToken));

        asAdmin.GetProperty("isCompanyShared").GetBoolean().ShouldBeTrue();
        asAuthor.GetProperty("isMine").GetBoolean().ShouldBeTrue();
        asAuthor.GetProperty("isCompanyShared").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task AnOutsider_AndAGuest_GetANotFound_LikeAnUnknownRecipe()
    {
        var flow = await StartFlowAsync();
        var otherCompany = await NewTenantAsync("Other Co");
        var otherMember = await MemberAsync(otherCompany.OrganizationId, RoleLevel.Premium);

        await AssertNotFoundAsync(await OpenRecipeAsync(flow.Slug, flow.Outsider.Session.AccessToken));
        await AssertNotFoundAsync(await OpenRecipeAsync(flow.Slug, otherMember.Session.AccessToken));
        await AssertNotFoundAsync(await OpenRecipeAsync(flow.Slug, otherCompany.AdminSession.AccessToken));
        await AssertNotFoundAsync(await OpenRecipeAsync(flow.Slug, null));
        await AssertNotFoundAsync(await OpenRecipeAsync("no-such-recipe", flow.Colleague.Session.AccessToken));
    }

    [Fact]
    public async Task BeforeTheApproval_AColleagueSeesNothing()
    {
        var flow = await StartFlowAsync(approve: false);

        await AssertNotFoundAsync(await OpenRecipeAsync(flow.Slug, flow.Colleague.Session.AccessToken));
        var list = await JsonOkAsync(await GetAsync("/api/v1/me/company-recipes?lang=en", flow.Colleague.Session.AccessToken));
        list.GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task ARejectedRecipe_IsNotShared()
    {
        var flow = await StartFlowAsync(approve: false);
        var etag = await CompanyEtagAsync(flow.Tenant.AdminSession.AccessToken, flow.RecipeId);
        (await SendAsync(HttpMethod.Post, $"{CompanyUrl}/submissions/{flow.RecipeId}/reject", flow.Tenant.AdminSession.AccessToken, new { note = "More detail." }, etag)).Dispose();

        await AssertNotFoundAsync(await OpenRecipeAsync(flow.Slug, flow.Colleague.Session.AccessToken));
    }

    // ---------------------------------------------------------------- the list

    [Fact]
    public async Task TheCompanyRecipesList_HoldsTheColleaguesPrivateRecipes_NotTheOwnOnes()
    {
        var flow = await StartFlowAsync();

        var asColleague = await JsonOkAsync(await GetAsync("/api/v1/me/company-recipes?lang=en", flow.Colleague.Session.AccessToken));
        var asAuthor = await JsonOkAsync(await GetAsync("/api/v1/me/company-recipes?lang=en", flow.Author.Session.AccessToken));
        var asOutsider = await JsonOkAsync(await GetAsync("/api/v1/me/company-recipes?lang=en", flow.Outsider.Session.AccessToken));

        var item = asColleague.GetProperty("items").EnumerateArray().ShouldHaveSingleItem();
        item.GetProperty("recipe").GetProperty("recipeId").GetGuid().ShouldBe(flow.RecipeId);
        item.GetProperty("authorId").GetGuid().ShouldBe(flow.Author.User.Id);
        asColleague.GetProperty("totalCount").GetInt32().ShouldBe(1);
        asAuthor.GetProperty("items").GetArrayLength().ShouldBe(0);
        asOutsider.GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task TheCompanyRecipesList_NeedsASignedInUser()
    {
        await StartTenantAsync();

        using var guest = await GetAsync("/api/v1/me/company-recipes", null);

        guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---------------------------------------------------------------- never public

    [Fact]
    public async Task TheSharedRecipe_IsNotInSuggestions_Search_OrTheFeaturedList()
    {
        var flow = await StartFlowAsync();

        using var suggestions = await App.PostAsync("/api/v1/suggestions", new { items = new[] { new { productId = ShoppingSeed.Tomato } }, recipeRound = 0, menuRound = 0 }, flow.Colleague.Session.AccessToken);
        using var guestSuggestions = await App.PostAsync("/api/v1/suggestions", new { items = new[] { new { productId = ShoppingSeed.Tomato } }, recipeRound = 0, menuRound = 0 });
        using var featured = await App.GetAsync("/api/v1/recipes/featured?count=12&lang=en", flow.Colleague.Session.AccessToken);

        (await suggestions.Content.ReadAsStringAsync(Token)).ShouldNotContain(flow.Slug);
        (await guestSuggestions.Content.ReadAsStringAsync(Token)).ShouldNotContain(flow.Slug);
        (await featured.Content.ReadAsStringAsync(Token)).ShouldNotContain(flow.Slug);
    }

    // ---------------------------------------------------------------- saves and the cap

    [Fact]
    public async Task ASharedRecipe_CanBeSaved_ByAColleague_AndCountsAgainstTheirCap()
    {
        var flow = await StartFlowAsync();

        using var save = await App.SendAsync(HttpMethod.Put, $"/api/v1/me/saved-recipes/{flow.RecipeId}", bearer: flow.Colleague.Session.AccessToken);
        using var second = await App.SendAsync(HttpMethod.Put, $"/api/v1/me/saved-recipes/{ShoppingSeed.Soup}", bearer: flow.Colleague.Session.AccessToken);

        save.StatusCode.ShouldBe(HttpStatusCode.NoContent, await save.Content.ReadAsStringAsync(Token));
        await AssertConflictAsync(second, "saved-limit-reached"); // the free plan keeps one
    }

    [Fact]
    public async Task TheAuthorsOwnRecipe_IsExemptFromTheSavedCap()
    {
        var flow = await StartFlowAsync();

        using var own = await App.SendAsync(HttpMethod.Put, $"/api/v1/me/saved-recipes/{flow.RecipeId}", bearer: flow.Author.Session.AccessToken);
        using var catalogue = await App.SendAsync(HttpMethod.Put, $"/api/v1/me/saved-recipes/{ShoppingSeed.Soup}", bearer: flow.Author.Session.AccessToken);

        own.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        catalogue.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task AnOutsider_CannotSaveTheSharedRecipe_404()
    {
        var flow = await StartFlowAsync();

        using var save = await App.SendAsync(HttpMethod.Put, $"/api/v1/me/saved-recipes/{flow.RecipeId}", bearer: flow.Outsider.Session.AccessToken);

        await AssertNotFoundAsync(save);
    }

    // ---------------------------------------------------------------- the lifecycle of the sharing

    [Fact]
    public async Task ADeactivatedOrganization_KeepsTheSharedRecipesVisible()
    {
        var flow = await StartFlowAsync();
        var superAdmin = await SuperAdminAsync();
        (await SendAsync(HttpMethod.Post, $"{OrganizationsUrl}/{flow.Tenant.OrganizationId}/deactivate", superAdmin.AccessToken, new { })).Dispose();

        using var response = await OpenRecipeAsync(flow.Slug, flow.Colleague.Session.AccessToken);

        (await JsonOkAsync(response)).GetProperty("isCompanyShared").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task ARevokedCompanyAdmin_DoesNotUnshareApprovedRecipes()
    {
        var flow = await StartFlowAsync();
        var superAdmin = await SuperAdminAsync();
        (await SendAsync(HttpMethod.Delete, $"{OrganizationsUrl}/{flow.Tenant.OrganizationId}/company-admins/{flow.Tenant.Admin.Id}", superAdmin.AccessToken)).Dispose();

        using var response = await OpenRecipeAsync(flow.Slug, flow.Colleague.Session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task OnceTheAuthorIsDeleted_TheRecipeStopsBeingShared()
    {
        var flow = await StartFlowAsync();
        (await SendAsync(HttpMethod.Delete, UserUrl(flow.Author.User.Id), flow.Tenant.AdminSession.AccessToken)).Dispose();

        await AssertNotFoundAsync(await OpenRecipeAsync(flow.Slug, flow.Colleague.Session.AccessToken));
        var list = await JsonOkAsync(await GetAsync("/api/v1/me/company-recipes", flow.Colleague.Session.AccessToken));
        list.GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task ACompanyAdminsOwnApprovedRecipe_IsSharedWithTheMembers()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        var (id, slug) = await SubmitRecipeAsync(tenant.AdminSession.AccessToken, "Boss stew", "private");
        await CompanyApproveAsync(tenant.AdminSession.AccessToken, id);

        var opened = await JsonOkAsync(await OpenRecipeAsync(slug, member.Session.AccessToken));

        opened.GetProperty("isCompanyShared").GetBoolean().ShouldBeTrue();
    }
}

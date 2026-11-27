using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// <c>/company/submissions</c>: the queue of the company's private requests (the company admin's own included), approving and
/// rejecting with <c>If-Match</c> (428 missing, 412 stale), the refusal of everything that is not private (403
/// <c>company-public-approval-forbidden</c>), other companies' recipes (404), the audit rows with the company scope, and the
/// Admins' unchanged global powers over the same recipes.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class CompanySubmissionsTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    private const string Submissions = CompanyUrl + "/submissions";

    private static Guid[] QueueIds(JsonElement queue) =>
        [.. queue.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("recipeId").GetGuid())];

    private async Task<JsonElement> QueueAsync(string bearer) => await JsonOkAsync(await GetAsync(Submissions, bearer));

    private async Task<(Visibility Visibility, Visibility? Requested)> StateAsync(Guid recipeId)
    {
        await using var db = Database.CreateDbContext();
        var row = await db.Recipes.AsNoTracking().SingleAsync(r => r.Id == recipeId, Token);
        return (row.Visibility, row.RequestedVisibility);
    }

    private async Task SetStateAsync(Guid recipeId, Visibility visibility, Visibility? requested)
    {
        await using var db = Database.CreateDbContext();
        await db.Recipes.Where(r => r.Id == recipeId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Visibility, visibility).SetProperty(r => r.RequestedVisibility, requested), Token);
    }

    private Task<HttpResponseMessage> DecideAsync(string bearer, Guid recipeId, string action, string? ifMatch, object? body = null) =>
        SendAsync(HttpMethod.Post, $"{Submissions}/{recipeId}/{action}", bearer, body, ifMatch);

    // ---------------------------------------------------------------- the queue

    [Fact]
    public async Task APrivateRequestOfAMember_IsInTheCompanyQueue_AndNotInAnotherCompanys()
    {
        var tenant = await StartTenantAsync();
        var other = await NewTenantAsync("Other Co");
        var member = await MemberAsync(tenant.OrganizationId);
        var (id, _) = await SubmitRecipeAsync(member.Session.AccessToken, "Member soup", "private");

        var own = await QueueAsync(tenant.AdminSession.AccessToken);
        var foreign = await QueueAsync(other.AdminSession.AccessToken);

        QueueIds(own).ShouldBe([id]);
        var item = own.GetProperty("items").EnumerateArray().Single();
        item.GetProperty("authorId").GetGuid().ShouldBe(member.User.Id);
        item.GetProperty("requestedVisibility").GetString().ShouldBe("private");
        QueueIds(foreign).ShouldBeEmpty();
    }

    [Fact]
    public async Task TheCompanyAdminsOwnPrivateRequest_IsInTheQueueToo()
    {
        var tenant = await StartTenantAsync();
        var (id, _) = await SubmitRecipeAsync(tenant.AdminSession.AccessToken, "Boss stew", "private");

        QueueIds(await QueueAsync(tenant.AdminSession.AccessToken)).ShouldBe([id]);
    }

    [Fact]
    public async Task PublicRequests_AndPrivateToPublicChanges_AreNotInTheCompanyQueue()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        var (publicId, _) = await SubmitRecipeAsync(member.Session.AccessToken, "Public soup", "public");
        var (changeId, _) = await SubmitRecipeAsync(member.Session.AccessToken, "Going public", "private");
        await SetStateAsync(changeId, Visibility.Private, Visibility.Public);
        var (becomingPrivate, _) = await SubmitRecipeAsync(member.Session.AccessToken, "Going private", "public");
        await SetStateAsync(becomingPrivate, Visibility.Public, Visibility.Private);

        QueueIds(await QueueAsync(tenant.AdminSession.AccessToken)).ShouldBe([becomingPrivate]);
        QueueIds(await QueueAsync(tenant.AdminSession.AccessToken)).ShouldNotContain(publicId);
    }

    [Fact]
    public async Task ARecipeOfASoftDeletedMember_LeavesTheQueue_AndIs404()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        var (id, _) = await SubmitRecipeAsync(member.Session.AccessToken, "Member soup", "private");
        (await SendAsync(HttpMethod.Delete, UserUrl(member.User.Id), tenant.AdminSession.AccessToken)).Dispose();

        QueueIds(await QueueAsync(tenant.AdminSession.AccessToken)).ShouldBeEmpty();
        await AssertNotFoundAsync(await GetAsync($"{Submissions}/{id}", tenant.AdminSession.AccessToken));
    }

    // ---------------------------------------------------------------- approving and rejecting

    [Fact]
    public async Task Approving_APrivateRequest_MakesItPrivate_AndAuditsTheCompanyScope()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        var (id, _) = await SubmitRecipeAsync(member.Session.AccessToken, "Member soup", "private");

        var approved = await CompanyApproveAsync(tenant.AdminSession.AccessToken, id);

        approved.GetProperty("id").GetGuid().ShouldBe(id);
        (await StateAsync(id)).ShouldBe((Visibility.Private, (Visibility?)null));
        QueueIds(await QueueAsync(tenant.AdminSession.AccessToken)).ShouldBeEmpty();
        var audit = (await AuditDetailsAsync("user-recipes.approve")).ShouldHaveSingleItem();
        audit.Row.ActorId.ShouldBe(tenant.Admin.Id);
        audit.Details.GetProperty("scope").GetString().ShouldBe("company");
        audit.Details.GetProperty("organizationId").GetGuid().ShouldBe(tenant.OrganizationId);
        audit.Details.GetProperty("visibility").GetString().ShouldBe("private");
    }

    [Fact]
    public async Task TheCompanyAdmin_ApprovesTheirOwnPrivateRecipe()
    {
        var tenant = await StartTenantAsync();
        var (id, _) = await SubmitRecipeAsync(tenant.AdminSession.AccessToken, "Boss stew", "private");

        await CompanyApproveAsync(tenant.AdminSession.AccessToken, id);

        (await StateAsync(id)).ShouldBe((Visibility.Private, (Visibility?)null));
        (await AuditDetailsAsync("user-recipes.approve")).ShouldHaveSingleItem().Row.ActorId.ShouldBe(tenant.Admin.Id);
    }

    [Fact]
    public async Task AMissingIfMatch_Is428_AndAStaleOne_Is412_AndNothingChanges()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        var (id, _) = await SubmitRecipeAsync(member.Session.AccessToken, "Member soup", "private");
        var etag = await CompanyEtagAsync(tenant.AdminSession.AccessToken, id);

        using var missing = await DecideAsync(tenant.AdminSession.AccessToken, id, "approve", null);
        using var stale = await DecideAsync(tenant.AdminSession.AccessToken, id, "approve", "\"AAAAAAAAAAAAAAAA.AAAAAAAAAAAAAAAA\"");

        missing.StatusCode.ShouldBe(HttpStatusCode.PreconditionRequired);
        stale.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
        (await StateAsync(id)).Visibility.ShouldBe(Visibility.Pending);
        etag.ShouldNotBeNullOrWhiteSpace();
        (await App.AuditAsync("user-recipes.approve")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Rejecting_NeedsANote_AndKeepsTheRequestedVisibility()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        var (id, _) = await SubmitRecipeAsync(member.Session.AccessToken, "Member soup", "private");
        var etag = await CompanyEtagAsync(tenant.AdminSession.AccessToken, id);

        using var noNote = await DecideAsync(tenant.AdminSession.AccessToken, id, "reject", etag, new { note = "" });
        noNote.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var rejected = await DecideAsync(tenant.AdminSession.AccessToken, id, "reject", etag, new { note = "Add the steps, please." });

        rejected.StatusCode.ShouldBe(HttpStatusCode.OK, await rejected.Content.ReadAsStringAsync(Token));
        (await StateAsync(id)).ShouldBe((Visibility.Rejected, (Visibility?)Visibility.Private));
        var audit = (await AuditDetailsAsync("user-recipes.reject")).ShouldHaveSingleItem();
        audit.Details.GetProperty("scope").GetString().ShouldBe("company");
        audit.Details.GetProperty("note").GetString().ShouldBe("Add the steps, please.");
    }

    [Fact]
    public async Task DecliningAPublicToPrivateRequest_KeepsTheRecipePublic()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        var (id, _) = await SubmitRecipeAsync(member.Session.AccessToken, "Member soup", "public");
        await SetStateAsync(id, Visibility.Public, Visibility.Private);
        var etag = await CompanyEtagAsync(tenant.AdminSession.AccessToken, id);

        using var response = await DecideAsync(tenant.AdminSession.AccessToken, id, "decline-visibility", etag, new { note = "Keep it public." });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        (await StateAsync(id)).ShouldBe((Visibility.Public, (Visibility?)null));
        (await AuditDetailsAsync("user-recipes.decline-visibility")).ShouldHaveSingleItem()
            .Details.GetProperty("scope").GetString().ShouldBe("company");
    }

    // ---------------------------------------------------------------- what stays with the Admins

    [Theory]
    [InlineData("pendingPublic")]
    [InlineData("privateToPublic")]
    [InlineData("noRequest")]
    public async Task AnythingThatIsNotPrivate_Is403_ForApproveRejectAndDecline(string state)
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        var (id, _) = await SubmitRecipeAsync(member.Session.AccessToken, "Member soup", "public");
        switch (state)
        {
            case "privateToPublic":
                await SetStateAsync(id, Visibility.Private, Visibility.Public);
                break;
            case "noRequest":
                await SetStateAsync(id, Visibility.Pending, null);
                break;
        }

        var etag = await CompanyEtagAsync(tenant.AdminSession.AccessToken, id);
        var before = await StateAsync(id);

        await AssertForbiddenAsync(await DecideAsync(tenant.AdminSession.AccessToken, id, "approve", etag), "company-public-approval-forbidden");
        await AssertForbiddenAsync(await DecideAsync(tenant.AdminSession.AccessToken, id, "reject", etag, new { note = "No." }), "company-public-approval-forbidden");
        if (state == "privateToPublic")
        {
            await AssertForbiddenAsync(await DecideAsync(tenant.AdminSession.AccessToken, id, "decline-visibility", etag, new { note = "No." }), "company-public-approval-forbidden");
        }

        (await StateAsync(id)).ShouldBe(before);
        (await App.AuditAsync("user-recipes.approve")).ShouldBeEmpty();
        (await App.AuditAsync("user-recipes.reject")).ShouldBeEmpty();
    }

    [Fact]
    public async Task AnAdmin_StillApprovesAMembersPrivateRecipe_WithTheirGlobalPower()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        var (id, _) = await SubmitRecipeAsync(member.Session.AccessToken, "Member soup", "private");
        var admin = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));
        using var read = await GetAsync($"/api/v1/admin/recipes/{id}", admin.AccessToken);
        var etag = (await JsonOkAsync(read)).GetProperty("etag").GetString()!;

        using var response = await SendAsync(HttpMethod.Post, $"/api/v1/admin/submissions/{id}/approve", admin.AccessToken, ifMatch: etag);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        (await StateAsync(id)).Visibility.ShouldBe(Visibility.Private);
    }

    // ---------------------------------------------------------------- scope and roles

    [Fact]
    public async Task ARecipeOfAnotherCompany_Is404_ForReadAndEveryDecision()
    {
        var tenant = await StartTenantAsync();
        var other = await NewTenantAsync("Other Co");
        var foreign = await MemberAsync(other.OrganizationId);
        var (id, _) = await SubmitRecipeAsync(foreign.Session.AccessToken, "Foreign soup", "private");
        var etag = await CompanyEtagAsync(other.AdminSession.AccessToken, id);

        await AssertNotFoundAsync(await GetAsync($"{Submissions}/{id}", tenant.AdminSession.AccessToken));
        await AssertNotFoundAsync(await DecideAsync(tenant.AdminSession.AccessToken, id, "approve", etag));
        await AssertNotFoundAsync(await DecideAsync(tenant.AdminSession.AccessToken, id, "reject", etag, new { note = "No." }));
        await AssertNotFoundAsync(await DecideAsync(tenant.AdminSession.AccessToken, id, "decline-visibility", etag, new { note = "No." }));
        (await StateAsync(id)).Visibility.ShouldBe(Visibility.Pending);
    }

    [Fact]
    public async Task ACatalogueRecipe_AndAnUnknownId_Are404()
    {
        var tenant = await StartTenantAsync();

        await AssertNotFoundAsync(await GetAsync($"{Submissions}/{ShoppingSeed.Soup}", tenant.AdminSession.AccessToken));
        await AssertNotFoundAsync(await GetAsync($"{Submissions}/{Guid.NewGuid()}", tenant.AdminSession.AccessToken));
    }

    [Fact]
    public async Task OnlyACompanyAdmin_UsesTheQueue()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Premium);
        var admin = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));

        using var asMember = await GetAsync(Submissions, member.Session.AccessToken);
        using var asAdmin = await GetAsync(Submissions, admin.AccessToken);
        using var guest = await GetAsync(Submissions, null);

        asMember.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        asAdmin.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ARevokedCompanyAdmin_CannotDecideAnyMore()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        var (id, _) = await SubmitRecipeAsync(member.Session.AccessToken, "Member soup", "private");
        var etag = await CompanyEtagAsync(tenant.AdminSession.AccessToken, id);
        var superAdmin = await SuperAdminAsync();
        (await SendAsync(HttpMethod.Delete, $"{OrganizationsUrl}/{tenant.OrganizationId}/company-admins/{tenant.Admin.Id}", superAdmin.AccessToken)).Dispose();

        using var response = await DecideAsync(tenant.AdminSession.AccessToken, id, "approve", etag);

        response.StatusCode.ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized);
        (await StateAsync(id)).Visibility.ShouldBe(Visibility.Pending);
    }
}

using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// <c>/admin/organizations</c> (SuperAdmin only): create, the registry id's uniqueness after normalization, update, deactivate
/// and reactivate, delete (blocked by members, soft-deleted ones included), validation, the audit rows, and the refusals of
/// every other role.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class OrganizationManagementTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    private async Task<Guid> CreateOkAsync(string bearer, string name, string registryId, string? country = null)
    {
        using var response = await App.PostAsync(OrganizationsUrl, new { name, registryId, countryCode = country }, bearer);
        return (await JsonOkAsync(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task SuperAdmin_CreatesAnOrganization_WithTheNormalizedRegistryId_AndAnAuditRow()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();

        using var response = await App.PostAsync(OrganizationsUrl, new { name = "Shterev TD", registryId = "2757634-1", countryCode = "fi" }, superAdmin.AccessToken);

        var json = await JsonOkAsync(response, HttpStatusCode.Created);
        json.GetProperty("name").GetString().ShouldBe("Shterev TD");
        json.GetProperty("registryId").GetString().ShouldBe("2757634-1");
        json.GetProperty("normalizedRegistryId").GetString().ShouldBe("27576341");
        json.GetProperty("isActive").GetBoolean().ShouldBeTrue();
        json.GetProperty("memberCount").GetInt32().ShouldBe(0);
        var audit = (await AuditDetailsAsync("organizations.create")).ShouldHaveSingleItem();
        audit.Row.ActorId.ShouldBe(superAdmin.UserId);
        audit.Row.TargetId.ShouldBe(json.GetProperty("id").GetString());
    }

    [Fact]
    public async Task ARegistryId_ThatNormalizesToAnExistingOne_Is409_RegistryIdTaken()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        await CreateOkAsync(superAdmin.AccessToken, "First", "2757634-1");

        using var response = await App.PostAsync(OrganizationsUrl, new { name = "Second", registryId = " 27576341 ", countryCode = (string?)null }, superAdmin.AccessToken);

        await AssertConflictAsync(response, "registry-id-taken");
        (await App.AuditAsync("organizations.create")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task CompanyNames_MayRepeat()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();

        await CreateOkAsync(superAdmin.AccessToken, "Same Name", "A-1");
        await CreateOkAsync(superAdmin.AccessToken, "Same Name", "A-2");
    }

    [Theory]
    [InlineData("", "X-1", null)]
    [InlineData("   ", "X-1", null)]
    [InlineData("Name", "", null)]
    [InlineData("Name", "- . -", null)]
    [InlineData("Name", "X-1", "FIN")]
    [InlineData("Name", "X-1", "1A")]
    public async Task InvalidInput_Is400_AndNothingIsCreated(string name, string registryId, string? country)
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();

        using var response = await App.PostAsync(OrganizationsUrl, new { name, registryId, countryCode = country }, superAdmin.AccessToken);

        (await response.ShouldBeValidationProblemAsync()).ShouldNotBeEmpty();
        (await App.AuditAsync("organizations.create")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Update_ToItsOwnRegistryId_IsFine_ButToAnotherOrganizationsId_Is409()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var first = await CreateOkAsync(superAdmin.AccessToken, "First", "AAA-1");
        await CreateOkAsync(superAdmin.AccessToken, "Second", "BBB-2");

        using var own = await SendAsync(HttpMethod.Put, $"{OrganizationsUrl}/{first}", superAdmin.AccessToken, new { name = "First renamed", registryId = "aaa 1", countryCode = "bg" });
        using var clash = await SendAsync(HttpMethod.Put, $"{OrganizationsUrl}/{first}", superAdmin.AccessToken, new { name = "First", registryId = "BBB.2", countryCode = (string?)null });

        var json = await JsonOkAsync(own);
        json.GetProperty("name").GetString().ShouldBe("First renamed");
        json.GetProperty("normalizedRegistryId").GetString().ShouldBe("AAA1");
        await AssertConflictAsync(clash, "registry-id-taken");
        (await App.AuditAsync("organizations.update")).Count.ShouldBe(1);
    }

    [Fact]
    public async Task UpdatingAnUnknownOrganization_Is404()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();

        using var response = await SendAsync(HttpMethod.Put, $"{OrganizationsUrl}/{Guid.NewGuid()}", superAdmin.AccessToken, new { name = "x", registryId = "X-9", countryCode = (string?)null });

        await AssertNotFoundAsync(response);
    }

    [Fact]
    public async Task DeactivateAndReactivate_ToggleTheState_AndAreIdempotent()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var id = await CreateOkAsync(superAdmin.AccessToken, "Toggle", "T-1");

        using var first = await SendAsync(HttpMethod.Post, $"{OrganizationsUrl}/{id}/deactivate", superAdmin.AccessToken, new { });
        using var second = await SendAsync(HttpMethod.Post, $"{OrganizationsUrl}/{id}/deactivate", superAdmin.AccessToken, new { });
        (await JsonOkAsync(first)).GetProperty("isActive").GetBoolean().ShouldBeFalse();
        (await JsonOkAsync(second)).GetProperty("isActive").GetBoolean().ShouldBeFalse();

        using var back = await SendAsync(HttpMethod.Post, $"{OrganizationsUrl}/{id}/reactivate", superAdmin.AccessToken, new { });
        using var backAgain = await SendAsync(HttpMethod.Post, $"{OrganizationsUrl}/{id}/reactivate", superAdmin.AccessToken, new { });
        (await JsonOkAsync(back)).GetProperty("isActive").GetBoolean().ShouldBeTrue();
        (await JsonOkAsync(backAgain)).GetProperty("isActive").GetBoolean().ShouldBeTrue();

        (await App.AuditAsync("organizations.deactivate")).ShouldNotBeEmpty();
        (await App.AuditAsync("organizations.reactivate")).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task ADeactivatedOrganization_ClosesTheCompanyTools_AtOnce_AndReactivatingOpensThem()
    {
        var tenant = await StartTenantAsync();
        var superAdmin = await SuperAdminAsync();

        using (var open = await GetAsync($"{CompanyUrl}/users", tenant.AdminSession.AccessToken))
        {
            open.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await SendAsync(HttpMethod.Post, $"{OrganizationsUrl}/{tenant.OrganizationId}/deactivate", superAdmin.AccessToken, new { })).Dispose();

        await AssertForbiddenAsync(await GetAsync($"{CompanyUrl}/users", tenant.AdminSession.AccessToken), "company-inactive");
        await AssertForbiddenAsync(await GetAsync(CompanyUrl, tenant.AdminSession.AccessToken), "company-inactive");

        (await SendAsync(HttpMethod.Post, $"{OrganizationsUrl}/{tenant.OrganizationId}/reactivate", superAdmin.AccessToken, new { })).Dispose();

        using var reopened = await GetAsync($"{CompanyUrl}/users", tenant.AdminSession.AccessToken);
        reopened.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Delete_OfAnEmptyOrganization_Is204_AndAudited()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var id = await CreateOkAsync(superAdmin.AccessToken, "Gone", "G-1");

        using var response = await SendAsync(HttpMethod.Delete, $"{OrganizationsUrl}/{id}", superAdmin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await AssertNotFoundAsync(await GetAsync($"{OrganizationsUrl}/{id}", superAdmin.AccessToken));
        (await App.AuditAsync("organizations.delete")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Delete_WithAMember_Is409_OrganizationNotEmpty()
    {
        var tenant = await StartTenantAsync();
        var superAdmin = await SuperAdminAsync();

        using var response = await SendAsync(HttpMethod.Delete, $"{OrganizationsUrl}/{tenant.OrganizationId}", superAdmin.AccessToken);

        await AssertConflictAsync(response, "organization-not-empty");
        using var still = await GetAsync($"{OrganizationsUrl}/{tenant.OrganizationId}", superAdmin.AccessToken);
        still.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await App.AuditAsync("organizations.delete")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Delete_WithOnlyASoftDeletedMember_IsStillBlocked()
    {
        var tenant = await StartTenantAsync();
        var superAdmin = await SuperAdminAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        using (var deleted = await SendAsync(HttpMethod.Delete, UserUrl(member.User.Id), tenant.AdminSession.AccessToken))
        {
            deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        // Revoke the company admin too, so the soft-deleted member is the only reason left.
        using (var revoked = await SendAsync(HttpMethod.Delete, $"{OrganizationsUrl}/{tenant.OrganizationId}/company-admins/{tenant.Admin.Id}", superAdmin.AccessToken))
        {
            revoked.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using var response = await SendAsync(HttpMethod.Delete, $"{OrganizationsUrl}/{tenant.OrganizationId}", superAdmin.AccessToken);

        await AssertConflictAsync(response, "organization-not-empty");
    }

    [Fact]
    public async Task TheList_FiltersByTextAndStatus_AndCountsMembers()
    {
        var tenant = await StartTenantAsync(organizationName: "Alpha Restaurants");
        var superAdmin = await SuperAdminAsync();
        var inactive = await App.CreateOrganizationAsync("Beta Bistro", active: false);
        await MemberAsync(tenant.OrganizationId);

        var all = await JsonOkAsync(await GetAsync($"{OrganizationsUrl}?status=all", superAdmin.AccessToken));
        var byText = await JsonOkAsync(await GetAsync($"{OrganizationsUrl}?q=alpha", superAdmin.AccessToken));
        var inactiveOnly = await JsonOkAsync(await GetAsync($"{OrganizationsUrl}?status=deactivated", superAdmin.AccessToken));

        all.GetProperty("totalCount").GetInt32().ShouldBe(2);
        var alpha = byText.GetProperty("items").EnumerateArray().ShouldHaveSingleItem();
        alpha.GetProperty("memberCount").GetInt32().ShouldBe(2);
        alpha.GetProperty("companyAdminCount").GetInt32().ShouldBe(1);
        inactiveOnly.GetProperty("items").EnumerateArray().ShouldHaveSingleItem().GetProperty("id").GetGuid().ShouldBe(inactive);
    }

    [Fact]
    public async Task TheDetail_ListsTheCompanyAdmins_AndTheMemberCounts()
    {
        var tenant = await StartTenantAsync();
        var superAdmin = await SuperAdminAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        (await SendAsync(HttpMethod.Delete, UserUrl(member.User.Id), tenant.AdminSession.AccessToken)).Dispose();

        var detail = await JsonOkAsync(await GetAsync($"{OrganizationsUrl}/{tenant.OrganizationId}", superAdmin.AccessToken));

        detail.GetProperty("companyAdmins").EnumerateArray().ShouldHaveSingleItem().GetProperty("userId").GetGuid().ShouldBe(tenant.Admin.Id);
        detail.GetProperty("memberCount").GetInt32().ShouldBe(1);
        detail.GetProperty("deletedMemberCount").GetInt32().ShouldBe(1);
    }

    // ---------------------------------------------------------------- who may call

    [Fact]
    public async Task OnlyTheSuperAdmin_ManagesOrganizations()
    {
        var tenant = await StartTenantAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        var adminSession = await App.LoginAdminAsync(admin);
        var user = await MemberAsync(tenant.OrganizationId);

        foreach (var bearer in new[] { adminSession.AccessToken, tenant.AdminSession.AccessToken, user.Session.AccessToken })
        {
            using var list = await GetAsync(OrganizationsUrl, bearer);
            using var create = await App.PostAsync(OrganizationsUrl, new { name = "x", registryId = "X-1", countryCode = (string?)null }, bearer);
            list.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            create.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        using var guest = await GetAsync(OrganizationsUrl, null);
        guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await App.AuditAsync("organizations.create")).ShouldBeEmpty();
    }
}

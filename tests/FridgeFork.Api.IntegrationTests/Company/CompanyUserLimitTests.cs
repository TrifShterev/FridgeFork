using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// The company admin's user limit: a SuperAdmin sets how many live accounts one company admin may create (required when the
/// company admin is created, editable later). Only live accounts count (a soft-deleted member frees a seat), a missing limit is
/// 0, and a limit below the used count only blocks new creations. Covers the create/validate/read/edit routes, the 409 with its
/// <c>limit</c> and <c>used</c> (localized), the seat accounting under concurrency, the authorization of the edit route and the
/// <c>CreatedBy</c> bookkeeping of every creation path and of an erase.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class CompanyUserLimitTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    private const string Password = "Company-Admin-Passw0rd!";
    private const string MemberPassword = "Member-Passw0rd-Long!";

    // ---------------------------------------------------------------- helpers

    private static string NewEmail(string prefix = "member") => $"{prefix}-{Guid.NewGuid():N}@example.test";

    private static string LimitUrl(Guid organizationId, Guid userId) => $"{OrganizationsUrl}/{organizationId}/company-admins/{userId}/user-limit";

    /// <summary>An organization with a signed-in company admin who has <paramref name="limit"/> seats (null stores no limit).</summary>
    private async Task<Tenant> LimitedTenantAsync(int? limit, Guid? organizationId = null)
    {
        var organization = organizationId ?? await App.CreateOrganizationAsync();
        var admin = await App.CreateCompanyAdminAsync(organization, companyUserLimit: limit);
        return new Tenant(organization, admin, await App.LoginAsync(admin));
    }

    private Task<HttpResponseMessage> CreateMemberAsync(string bearer, string? query = null) =>
        App.PostAsync(
            $"{CompanyUrl}/users{query}",
            new { email = NewEmail(), displayName = "New Member", plan = "pro", password = MemberPassword },
            bearer);

    /// <summary>Creates a member (asserts 201) and returns its id.</summary>
    private async Task<Guid> CreateOkAsync(string bearer)
    {
        using var response = await CreateMemberAsync(bearer);
        return (await JsonOkAsync(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }

    private async Task<JsonElement> CompanyAsync(string bearer) => await JsonOkAsync(await GetAsync(CompanyUrl, bearer));

    private async Task<JsonElement> OrgAdminAsync(string superAdminBearer, Guid organizationId, Guid companyAdminId)
    {
        var detail = await JsonOkAsync(await GetAsync($"{OrganizationsUrl}/{organizationId}", superAdminBearer));
        return detail.GetProperty("companyAdmins").EnumerateArray().Single(a => a.GetProperty("userId").GetGuid() == companyAdminId);
    }

    private async Task<ApplicationUser> RowAsync(Guid userId)
    {
        await using var db = Database.CreateDbContext();
        return await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId, Token);
    }

    private async Task<int> LiveCreatedAsync(Guid creatorId)
    {
        await using var db = Database.CreateDbContext();
        return await db.Users.CountAsync(u => u.CreatedBy == creatorId && u.DeletedAt == null, Token);
    }

    private async Task AssertLimitReachedAsync(HttpResponseMessage response, int limit, int used)
    {
        using (response)
        {
            var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
            problem.GetProperty("code").GetString().ShouldBe("company-user-limit-reached");
            problem.GetProperty("limit").GetInt32().ShouldBe(limit);
            problem.GetProperty("used").GetInt32().ShouldBe(used);
        }
    }

    // ---------------------------------------------------------------- creating a company admin

    [Fact]
    public async Task CreatingACompanyAdmin_WithALimitOfTwo_StoresIt_Audits_AndTheOrganizationShowsTwoOfZero()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var organizationId = await App.CreateOrganizationAsync();
        var email = NewEmail("ca");

        using var response = await App.PostAsync(
            $"{OrganizationsUrl}/{organizationId}/company-admins",
            new { email, displayName = "Boss", password = Password, userLimit = 2 },
            superAdmin.AccessToken);

        var created = await JsonOkAsync(response, HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        var row = await RowAsync(id);
        row.CompanyUserLimit.ShouldBe(2);
        row.CreatedBy.ShouldBe(superAdmin.UserId, "the SuperAdmin is recorded as the creator");
        var audit = (await AuditDetailsAsync("company-admins.create")).ShouldHaveSingleItem();
        audit.Details.GetProperty("userLimit").GetInt32().ShouldBe(2);
        audit.Row.DetailsJson.ShouldNotBeNull().ShouldNotContain(Password);
        var admin = await OrgAdminAsync(superAdmin.AccessToken, organizationId, id);
        admin.GetProperty("userLimit").GetInt32().ShouldBe(2);
        admin.GetProperty("usersCreated").GetInt32().ShouldBe(0);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10_001)]
    public async Task CreatingACompanyAdmin_WithALimitOutOfRange_Is400OnUserLimit_AndCreatesNothing(int limit)
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var organizationId = await App.CreateOrganizationAsync();

        using var response = await App.PostAsync(
            $"{OrganizationsUrl}/{organizationId}/company-admins",
            new { email = NewEmail("ca"), displayName = "Boss", password = Password, userLimit = limit },
            superAdmin.AccessToken);

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("userLimit");
        (await App.AuditAsync("company-admins.create")).ShouldBeEmpty();
        await using var db = Database.CreateDbContext();
        (await db.Users.CountAsync(u => u.OrganizationId == organizationId, Token)).ShouldBe(0);
    }

    [Fact]
    public async Task CreatingACompanyAdmin_WithoutALimit_Is400_NotASilentDefault()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var organizationId = await App.CreateOrganizationAsync();

        using var response = await App.PostAsync(
            $"{OrganizationsUrl}/{organizationId}/company-admins",
            new { email = NewEmail("ca"), displayName = "Boss", password = Password },
            superAdmin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await App.AuditAsync("company-admins.create")).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10_000)]
    public async Task TheBoundaryLimits_AreAccepted(int limit)
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var organizationId = await App.CreateOrganizationAsync();

        using var response = await App.PostAsync(
            $"{OrganizationsUrl}/{organizationId}/company-admins",
            new { email = NewEmail("ca"), displayName = "Boss", password = Password, userLimit = limit },
            superAdmin.AccessToken);

        var id = (await JsonOkAsync(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        (await RowAsync(id)).CompanyUserLimit.ShouldBe(limit);
    }

    // ---------------------------------------------------------------- creating members against the limit

    [Fact]
    public async Task TwoCreatesFitALimitOfTwo_TheThirdIs409WithCodeLimitAndUsed_AndNoRowIsWritten()
    {
        await StartSeededAsync();
        var tenant = await LimitedTenantAsync(2);
        var bearer = tenant.AdminSession.AccessToken;
        await CreateOkAsync(bearer);
        await CreateOkAsync(bearer);

        var email = NewEmail();
        using var third = await App.PostAsync($"{CompanyUrl}/users", new { email, displayName = "Third", plan = "user", password = MemberPassword }, bearer);

        await AssertLimitReachedAsync(third, limit: 2, used: 2);
        await using var db = Database.CreateDbContext();
        (await db.Users.AnyAsync(u => u.Email == email, Token)).ShouldBeFalse("a refused creation writes no account");
        (await LiveCreatedAsync(tenant.Admin.Id)).ShouldBe(2);
        (await App.AuditAsync("company.users.create")).Count.ShouldBe(2, "a refusal writes no audit row");
    }

    [Fact]
    public async Task TheCompanyEndpoint_FlipsCanCreateUsers_WhenTheLastSeatIsTaken()
    {
        await StartSeededAsync();
        var tenant = await LimitedTenantAsync(2);
        var bearer = tenant.AdminSession.AccessToken;

        var empty = await CompanyAsync(bearer);
        empty.GetProperty("userLimit").GetInt32().ShouldBe(2);
        empty.GetProperty("usersCreated").GetInt32().ShouldBe(0);
        empty.GetProperty("canCreateUsers").GetBoolean().ShouldBeTrue();

        await CreateOkAsync(bearer);
        (await CompanyAsync(bearer)).GetProperty("canCreateUsers").GetBoolean().ShouldBeTrue();

        await CreateOkAsync(bearer);
        var full = await CompanyAsync(bearer);
        full.GetProperty("usersCreated").GetInt32().ShouldBe(2);
        full.GetProperty("canCreateUsers").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task SoftDeletingAMember_FreesASeat()
    {
        await StartSeededAsync();
        var tenant = await LimitedTenantAsync(2);
        var bearer = tenant.AdminSession.AccessToken;
        var first = await CreateOkAsync(bearer);
        await CreateOkAsync(bearer);
        await AssertLimitReachedAsync(await CreateMemberAsync(bearer), 2, 2);

        (await SendAsync(HttpMethod.Delete, UserUrl(first), bearer)).Dispose();

        (await CompanyAsync(bearer)).GetProperty("usersCreated").GetInt32().ShouldBe(1);
        await CreateOkAsync(bearer);
        await AssertLimitReachedAsync(await CreateMemberAsync(bearer), 2, 2);
    }

    [Fact]
    public async Task RestoringAMember_CanPushTheCountOverTheLimit_AndThenCreatingIsBlocked()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var tenant = await LimitedTenantAsync(2);
        var bearer = tenant.AdminSession.AccessToken;
        var first = await CreateOkAsync(bearer);
        await CreateOkAsync(bearer);
        (await SendAsync(HttpMethod.Delete, UserUrl(first), bearer)).Dispose();
        await CreateOkAsync(bearer);

        using var restore = await SendAsync(HttpMethod.Post, $"/api/v1/admin/users/{first}/restore", superAdmin.AccessToken, new { });
        restore.StatusCode.ShouldBe(HttpStatusCode.OK);

        var company = await CompanyAsync(bearer);
        company.GetProperty("usersCreated").GetInt32().ShouldBe(3);
        company.GetProperty("canCreateUsers").GetBoolean().ShouldBeFalse();
        await AssertLimitReachedAsync(await CreateMemberAsync(bearer), limit: 2, used: 3);
    }

    [Fact]
    public async Task TheLimitIsPerCompanyAdmin_TwoAdminsOfOneOrganizationDoNotShareSeats()
    {
        await StartSeededAsync();
        var first = await LimitedTenantAsync(1);
        var second = await LimitedTenantAsync(1, first.OrganizationId);
        await CreateOkAsync(first.AdminSession.AccessToken);

        await AssertLimitReachedAsync(await CreateMemberAsync(first.AdminSession.AccessToken), 1, 1);
        await CreateOkAsync(second.AdminSession.AccessToken);
        await AssertLimitReachedAsync(await CreateMemberAsync(second.AdminSession.AccessToken), 1, 1);
        (await LiveCreatedAsync(first.Admin.Id)).ShouldBe(1);
        (await LiveCreatedAsync(second.Admin.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task AMissingLimit_CountsAsZero_Is409WithLimitZero()
    {
        await StartSeededAsync();
        var tenant = await LimitedTenantAsync(null);
        var bearer = tenant.AdminSession.AccessToken;

        await AssertLimitReachedAsync(await CreateMemberAsync(bearer), limit: 0, used: 0);

        var company = await CompanyAsync(bearer);
        company.GetProperty("userLimit").GetInt32().ShouldBe(0);
        company.GetProperty("canCreateUsers").GetBoolean().ShouldBeFalse();
    }

    [Theory]
    [InlineData("?lang=bg", "Използвахте всички места")]
    [InlineData("?lang=fi", "Olet käyttänyt kaikki")]
    [InlineData("?lang=en", "You have used all the user seats")]
    public async Task TheRefusalTitle_IsLocalized_AndKeepsTheStableCodeAndNumbers(string query, string titleStart)
    {
        await StartSeededAsync();
        var tenant = await LimitedTenantAsync(0);

        using var response = await CreateMemberAsync(tenant.AdminSession.AccessToken, query);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("title").GetString().ShouldStartWith(titleStart);
        problem.GetProperty("code").GetString().ShouldBe("company-user-limit-reached");
        problem.GetProperty("limit").GetInt32().ShouldBe(0);
        problem.GetProperty("used").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task ADuplicateEmail_IsStill409EmailTaken_NotALimitRefusal_WhenSeatsRemain()
    {
        await StartSeededAsync();
        var tenant = await LimitedTenantAsync(3);
        var bearer = tenant.AdminSession.AccessToken;
        var email = NewEmail();
        using (var first = await App.PostAsync($"{CompanyUrl}/users", new { email, displayName = "A", plan = "user", password = MemberPassword }, bearer))
        {
            first.StatusCode.ShouldBe(HttpStatusCode.Created);
        }

        using var again = await App.PostAsync($"{CompanyUrl}/users", new { email, displayName = "A", plan = "user", password = MemberPassword }, bearer);

        await AssertConflictAsync(again, "email-taken");
        (await LiveCreatedAsync(tenant.Admin.Id)).ShouldBe(1);
    }

    // ---------------------------------------------------------------- concurrency

    private async Task<HttpStatusCode[]> CreateInParallelAsync(string bearer, int attempts)
    {
        var gate = new TaskCompletionSource();
        var calls = Enumerable.Range(0, attempts).Select(async _ =>
        {
            await gate.Task;
            using var response = await CreateMemberAsync(bearer);
            return response.StatusCode;
        }).ToArray();
        gate.SetResult();
        return await Task.WhenAll(calls);
    }

    [Fact]
    public async Task TwoParallelCreates_WithOneFreeSeat_YieldExactlyOneAccount_EveryTime()
    {
        await StartSeededAsync();
        for (var round = 0; round < 10; round++)
        {
            var tenant = await LimitedTenantAsync(1);

            var statuses = await CreateInParallelAsync(tenant.AdminSession.AccessToken, 2);

            statuses.Count(s => s == HttpStatusCode.Created).ShouldBe(1, $"round {round}: {string.Join(", ", statuses)}");
            statuses.Count(s => s == HttpStatusCode.Conflict).ShouldBe(1, $"round {round}: {string.Join(", ", statuses)}");
            (await LiveCreatedAsync(tenant.Admin.Id)).ShouldBe(1, $"round {round}");
        }
    }

    [Fact]
    public async Task FiveParallelCreates_WithTwoFreeSeats_YieldExactlyTwoAccounts()
    {
        await StartSeededAsync();
        var tenant = await LimitedTenantAsync(2);

        var statuses = await CreateInParallelAsync(tenant.AdminSession.AccessToken, 5);

        statuses.Count(s => s == HttpStatusCode.Created).ShouldBe(2, string.Join(", ", statuses));
        statuses.Count(s => s == HttpStatusCode.Conflict).ShouldBe(3, string.Join(", ", statuses));
        (await LiveCreatedAsync(tenant.Admin.Id)).ShouldBe(2);
        (await App.AuditAsync("company.users.create")).Count.ShouldBe(2);
    }

    // ---------------------------------------------------------------- PUT user-limit

    [Fact]
    public async Task SettingTheLimit_Is200_ChangesTheRow_ReturnsTheQuota_AndAuditsFromAndTo()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var tenant = await LimitedTenantAsync(2);
        await CreateOkAsync(tenant.AdminSession.AccessToken);

        using var response = await SendAsync(HttpMethod.Put, LimitUrl(tenant.OrganizationId, tenant.Admin.Id), superAdmin.AccessToken, new { userLimit = 7 });

        var json = await JsonOkAsync(response);
        json.GetProperty("userId").GetGuid().ShouldBe(tenant.Admin.Id);
        json.GetProperty("userLimit").GetInt32().ShouldBe(7);
        json.GetProperty("usersCreated").GetInt32().ShouldBe(1);
        (await RowAsync(tenant.Admin.Id)).CompanyUserLimit.ShouldBe(7);
        var audit = (await AuditDetailsAsync("company-admins.user-limit-changed")).ShouldHaveSingleItem();
        audit.Row.ActorId.ShouldBe(superAdmin.UserId);
        audit.Row.TargetId.ShouldBe(tenant.Admin.Id.ToString());
        audit.Details.GetProperty("organizationId").GetGuid().ShouldBe(tenant.OrganizationId);
        audit.Details.GetProperty("from").GetInt32().ShouldBe(2);
        audit.Details.GetProperty("to").GetInt32().ShouldBe(7);
    }

    [Fact]
    public async Task ASameValuePut_IsAccepted_ButWritesNoAuditRow()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var tenant = await LimitedTenantAsync(2);

        using var response = await SendAsync(HttpMethod.Put, LimitUrl(tenant.OrganizationId, tenant.Admin.Id), superAdmin.AccessToken, new { userLimit = 2 });

        (await JsonOkAsync(response)).GetProperty("userLimit").GetInt32().ShouldBe(2);
        (await App.AuditAsync("company-admins.user-limit-changed")).ShouldBeEmpty();
    }

    [Fact]
    public async Task ALimitBelowTheUsedCount_IsAllowed_BlocksNewCreations_AndRaisingItUnblocks()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var tenant = await LimitedTenantAsync(3);
        var bearer = tenant.AdminSession.AccessToken;
        for (var i = 0; i < 3; i++)
        {
            await CreateOkAsync(bearer);
        }

        using var lower = await SendAsync(HttpMethod.Put, LimitUrl(tenant.OrganizationId, tenant.Admin.Id), superAdmin.AccessToken, new { userLimit = 1 });

        var json = await JsonOkAsync(lower);
        json.GetProperty("userLimit").GetInt32().ShouldBe(1);
        json.GetProperty("usersCreated").GetInt32().ShouldBe(3, "existing members are untouched");
        await AssertLimitReachedAsync(await CreateMemberAsync(bearer), limit: 1, used: 3);

        (await SendAsync(HttpMethod.Put, LimitUrl(tenant.OrganizationId, tenant.Admin.Id), superAdmin.AccessToken, new { userLimit = 4 })).Dispose();

        await CreateOkAsync(bearer);
        await AssertLimitReachedAsync(await CreateMemberAsync(bearer), limit: 4, used: 4);
    }

    [Fact]
    public async Task ZeroIsAValidLimit_AndBlocksEveryCreation()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var tenant = await LimitedTenantAsync(5);

        (await SendAsync(HttpMethod.Put, LimitUrl(tenant.OrganizationId, tenant.Admin.Id), superAdmin.AccessToken, new { userLimit = 0 })).Dispose();

        await AssertLimitReachedAsync(await CreateMemberAsync(tenant.AdminSession.AccessToken), 0, 0);
    }

    [Fact]
    public async Task ChangingTheLimit_DoesNotEndTheCompanyAdminsSessions()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var tenant = await LimitedTenantAsync(2);

        (await SendAsync(HttpMethod.Put, LimitUrl(tenant.OrganizationId, tenant.Admin.Id), superAdmin.AccessToken, new { userLimit = 9 })).Dispose();

        using var refresh = await App.RefreshAsync(tenant.AdminSession.RefreshToken);
        refresh.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await CompanyAsync(tenant.AdminSession.AccessToken)).GetProperty("userLimit").GetInt32().ShouldBe(9);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10_001)]
    public async Task ALimitOutOfRange_Is400OnUserLimit_AndNothingChanges(int limit)
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var tenant = await LimitedTenantAsync(2);

        using var response = await SendAsync(HttpMethod.Put, LimitUrl(tenant.OrganizationId, tenant.Admin.Id), superAdmin.AccessToken, new { userLimit = limit });

        (await response.ShouldBeValidationProblemAsync()).ShouldContain("userLimit");
        (await RowAsync(tenant.Admin.Id)).CompanyUserLimit.ShouldBe(2);
        (await App.AuditAsync("company-admins.user-limit-changed")).ShouldBeEmpty();
    }

    [Fact]
    public async Task AnEmptyBody_Is400_NotAnImplicitZero()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var tenant = await LimitedTenantAsync(2);

        using var response = await SendAsync(HttpMethod.Put, LimitUrl(tenant.OrganizationId, tenant.Admin.Id), superAdmin.AccessToken, new { });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await RowAsync(tenant.Admin.Id)).CompanyUserLimit.ShouldBe(2);
    }

    // ---------------------------------------------------------------- PUT user-limit: who and which account

    [Fact]
    public async Task ACompanyAdminOfAnotherOrganization_Is404_AndTheirLimitIsUntouched()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var mine = await LimitedTenantAsync(2);
        var theirs = await LimitedTenantAsync(2);

        // The route names my organization, the account is a company admin of theirs.
        using var response = await SendAsync(HttpMethod.Put, LimitUrl(mine.OrganizationId, theirs.Admin.Id), superAdmin.AccessToken, new { userLimit = 50 });

        await AssertNotFoundAsync(response);
        (await RowAsync(theirs.Admin.Id)).CompanyUserLimit.ShouldBe(2);
    }

    [Fact]
    public async Task AMemberWhoIsNotACompanyAdmin_Is404()
    {
        var tenant = await StartTenantAsync();
        var superAdmin = await SuperAdminAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);

        using var response = await SendAsync(HttpMethod.Put, LimitUrl(tenant.OrganizationId, member.User.Id), superAdmin.AccessToken, new { userLimit = 3 });

        await AssertNotFoundAsync(response);
        (await RowAsync(member.User.Id)).CompanyUserLimit.ShouldBeNull();
    }

    [Fact]
    public async Task ARevokedCompanyAdmin_Is404()
    {
        var tenant = await StartTenantAsync();
        var superAdmin = await SuperAdminAsync();
        (await SendAsync(HttpMethod.Delete, $"{OrganizationsUrl}/{tenant.OrganizationId}/company-admins/{tenant.Admin.Id}", superAdmin.AccessToken)).Dispose();

        using var response = await SendAsync(HttpMethod.Put, LimitUrl(tenant.OrganizationId, tenant.Admin.Id), superAdmin.AccessToken, new { userLimit = 3 });

        await AssertNotFoundAsync(response);
    }

    [Fact]
    public async Task UnknownIds_Are404()
    {
        var tenant = await StartTenantAsync();
        var superAdmin = await SuperAdminAsync();

        using var unknownUser = await SendAsync(HttpMethod.Put, LimitUrl(tenant.OrganizationId, Guid.NewGuid()), superAdmin.AccessToken, new { userLimit = 3 });
        using var unknownOrganization = await SendAsync(HttpMethod.Put, LimitUrl(Guid.NewGuid(), tenant.Admin.Id), superAdmin.AccessToken, new { userLimit = 3 });

        await AssertNotFoundAsync(unknownUser);
        await AssertNotFoundAsync(unknownOrganization);
    }

    [Fact]
    public async Task ASoftDeletedCompanyAdmin_Is409UserDeleted_AndTheLimitStays()
    {
        var tenant = await StartTenantAsync();
        var superAdmin = await SuperAdminAsync();
        using (var delete = await SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{tenant.Admin.Id}", superAdmin.AccessToken))
        {
            delete.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using var response = await SendAsync(HttpMethod.Put, LimitUrl(tenant.OrganizationId, tenant.Admin.Id), superAdmin.AccessToken, new { userLimit = 3 });

        await AssertConflictAsync(response, "user-deleted");
        (await RowAsync(tenant.Admin.Id)).CompanyUserLimit.ShouldBe(TestApp.DefaultCompanyUserLimit);
        (await App.AuditAsync("company-admins.user-limit-changed")).ShouldBeEmpty();
    }

    [Fact]
    public async Task OnlyTheSuperAdmin_MayEditALimit_EveryoneElseIsRefused_AndTheLimitStays()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);
        var admin = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));
        var url = LimitUrl(tenant.OrganizationId, tenant.Admin.Id);
        var body = new { userLimit = 9999 };

        using var asAdmin = await SendAsync(HttpMethod.Put, url, admin.AccessToken, body);
        using var asSelf = await SendAsync(HttpMethod.Put, url, tenant.AdminSession.AccessToken, body);
        using var asMember = await SendAsync(HttpMethod.Put, url, member.Session.AccessToken, body);
        using var asGuest = await SendAsync(HttpMethod.Put, url, null, body);

        asAdmin.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        asSelf.StatusCode.ShouldBe(HttpStatusCode.Forbidden, "a company admin cannot raise their own limit");
        asMember.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        asGuest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await RowAsync(tenant.Admin.Id)).CompanyUserLimit.ShouldBe(TestApp.DefaultCompanyUserLimit);
        (await App.AuditAsync("company-admins.user-limit-changed")).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- reads

    [Fact]
    public async Task EveryOrganizationRead_CarriesTheQuotaOfEachCompanyAdmin()
    {
        await StartSeededAsync();
        var superAdmin = await SuperAdminAsync();
        var tenant = await LimitedTenantAsync(2);
        await CreateOkAsync(tenant.AdminSession.AccessToken);
        var detailUrl = $"{OrganizationsUrl}/{tenant.OrganizationId}";

        var reads = new Dictionary<string, JsonElement>
        {
            ["GET"] = await JsonOkAsync(await GetAsync(detailUrl, superAdmin.AccessToken)),
            ["PUT"] = await JsonOkAsync(await SendAsync(HttpMethod.Put, detailUrl, superAdmin.AccessToken, new { name = "Renamed", registryId = "REN-1", countryCode = (string?)null })),
            ["deactivate"] = await JsonOkAsync(await SendAsync(HttpMethod.Post, $"{detailUrl}/deactivate", superAdmin.AccessToken, new { })),
            ["reactivate"] = await JsonOkAsync(await SendAsync(HttpMethod.Post, $"{detailUrl}/reactivate", superAdmin.AccessToken, new { })),
        };

        foreach (var (name, json) in reads)
        {
            var admin = json.GetProperty("companyAdmins").EnumerateArray().ShouldHaveSingleItem(name);
            admin.GetProperty("userLimit").GetInt32().ShouldBe(2, name);
            admin.GetProperty("usersCreated").GetInt32().ShouldBe(1, name);
        }
    }

    [Fact]
    public async Task ASoftDeletedCompanyAdmin_StillShowsItsQuotaInTheOrganization()
    {
        var tenant = await StartTenantAsync();
        var superAdmin = await SuperAdminAsync();
        var memberId = await CreateOkAsync(tenant.AdminSession.AccessToken);
        (await SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{tenant.Admin.Id}", superAdmin.AccessToken)).Dispose();

        var admin = await OrgAdminAsync(superAdmin.AccessToken, tenant.OrganizationId, tenant.Admin.Id);

        admin.GetProperty("deletedAt").ValueKind.ShouldNotBe(JsonValueKind.Null);
        admin.GetProperty("userLimit").GetInt32().ShouldBe(TestApp.DefaultCompanyUserLimit);
        admin.GetProperty("usersCreated").GetInt32().ShouldBe(1);
        (await RowAsync(memberId)).CreatedBy.ShouldBe(tenant.Admin.Id);
    }

    // ---------------------------------------------------------------- CreatedBy bookkeeping

    [Fact]
    public async Task ACompanyUser_RecordsItsCreator_AndGetsNoLimitOfItsOwn()
    {
        var tenant = await StartTenantAsync();

        var id = await CreateOkAsync(tenant.AdminSession.AccessToken);

        var row = await RowAsync(id);
        row.CreatedBy.ShouldBe(tenant.Admin.Id);
        row.CompanyUserLimit.ShouldBeNull();
        row.OrganizationId.ShouldBe(tenant.OrganizationId);
    }

    [Fact]
    public async Task AnAdminCreatedUser_RecordsTheAdmin_AndHasNoLimit()
    {
        await StartSeededAsync();
        var admin = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));

        using var response = await App.PostAsync(
            "/api/v1/admin/users",
            new { email = NewEmail("created"), role = "user", password = MemberPassword },
            admin.AccessToken);

        var id = (await JsonOkAsync(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var row = await RowAsync(id);
        row.CreatedBy.ShouldBe(admin.UserId);
        row.CompanyUserLimit.ShouldBeNull();
        row.OrganizationId.ShouldBeNull();
    }

    [Fact]
    public async Task ErasingACreator_ClearsCreatedBy_OnTheAccountsTheyMade_ButKeepsThoseAccounts()
    {
        var tenant = await StartTenantAsync();
        var superAdmin = await SuperAdminAsync();
        var memberId = await CreateOkAsync(tenant.AdminSession.AccessToken);
        (await RowAsync(memberId)).CreatedBy.ShouldBe(tenant.Admin.Id);
        using (var delete = await SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{tenant.Admin.Id}", superAdmin.AccessToken))
        {
            delete.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using var erase = await SendAsync(HttpMethod.Delete, $"/api/v1/admin/users/{tenant.Admin.Id}/permanent", superAdmin.AccessToken);

        erase.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var member = await RowAsync(memberId);
        member.CreatedBy.ShouldBeNull();
        member.DeletedAt.ShouldBeNull();
        await using var db = Database.CreateDbContext();
        (await db.Users.AnyAsync(u => u.Id == tenant.Admin.Id, Token)).ShouldBeFalse();
    }

    // ---------------------------------------------------------------- schema

    [Theory]
    [InlineData(0, true)]
    [InlineData(10_000, true)]
    [InlineData(-1, false)]
    [InlineData(10_001, false)]
    public async Task TheDatabase_RejectsALimitOutsideZeroToTenThousand_EvenWrittenDirectly(int limit, bool accepted)
    {
        var tenant = await StartTenantAsync();
        await using var db = Database.CreateDbContext();

        var write = async () => await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE [AspNetUsers] SET [CompanyUserLimit] = {limit} WHERE [Id] = {tenant.Admin.Id}", Token);

        if (accepted)
        {
            await write();
            (await RowAsync(tenant.Admin.Id)).CompanyUserLimit.ShouldBe(limit);
        }
        else
        {
            var ex = await Should.ThrowAsync<Exception>(write);
            ex.ToString().ShouldContain("CK_AspNetUsers_CompanyUserLimit");
            (await RowAsync(tenant.Admin.Id)).CompanyUserLimit.ShouldBe(TestApp.DefaultCompanyUserLimit);
        }
    }
}

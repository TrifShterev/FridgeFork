using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// Naming, replacing and revoking an Owner (<c>PUT / DELETE /admin/organizations/{id}/company-admins/{userId}</c>): the
/// accounts, their users, sessions and audit rows, the refusals, and the last Owner while a Business subscription runs.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class OwnerTests(SqlServerFixture database) : OwnerRoundTestBase(database)
{
    private static int Seats(JsonElement organization, Guid owner) =>
        organization.GetProperty("companyAdmins").EnumerateArray().Single(a => a.GetProperty("userId").GetGuid() == owner).GetProperty("usersCreated").GetInt32();

    private async Task<Guid> SuperAdminIdAsync(Guid organizationId) =>
        (await App.AuditAsync("company-admins.assign")).Last(a => a.DetailsJson!.Contains(organizationId.ToString(), StringComparison.OrdinalIgnoreCase)).ActorId!.Value;

    [Fact]
    public async Task Replace_MovesTheRoleTheUsersAndTheSessions()
    {
        var (tenant, superAdmin) = await StartAsync();
        var successor = await MemberAsync(tenant.OrganizationId);
        var employee = await MemberAsync(tenant.OrganizationId);
        await SetCreatedByAsync(employee.User.Id, tenant.Admin.Id);

        var organization = await AssignOkAsync(superAdmin, tenant.OrganizationId, successor.User.Id, userLimit: 7, replace: tenant.Admin.Id);

        (await IsOwnerAsync(successor.User.Id)).ShouldBeTrue();
        (await IsOwnerAsync(tenant.Admin.Id)).ShouldBeFalse();
        (await HasRoleAsync(successor.User.Id, Roles.Premium)).ShouldBeTrue("an Owner gets Premium");
        (await HasRoleAsync(tenant.Admin.Id, Roles.Premium)).ShouldBeTrue("losing the Owner role leaves the plan alone");
        var named = await UserAsync(successor.User.Id);
        named.CompanyUserLimit.ShouldBe(7);
        named.CreatedBy.ShouldBe(await SuperAdminIdAsync(tenant.OrganizationId), "an Owner is nobody's user");
        named.ProExpiresAt.ShouldBeNull();
        var former = await UserAsync(tenant.Admin.Id);
        former.CompanyUserLimit.ShouldBeNull();
        former.CreatedBy.ShouldBe(successor.User.Id);
        (await UserAsync(employee.User.Id)).CreatedBy.ShouldBe(successor.User.Id);
        Seats(organization, successor.User.Id).ShouldBe(2, "the employee and the former Owner");
        using (var me = await GetAsync("/api/v1/me", successor.Session.AccessToken))
        {
            me.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        foreach (var session in new[] { tenant.AdminSession, successor.Session })
        {
            using var refresh = await App.RefreshAsync(session.RefreshToken);
            refresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        using (var old = await GetAsync("/api/v1/me", tenant.AdminSession.AccessToken))
        {
            old.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        var rows = (await App.AuditAsync()).Where(a => a.Action is "company-admins.assign" or "company-admins.revoke").ToList();
        rows.Select(r => (r.Action, r.TargetId)).ShouldBe(
            [("company-admins.assign", successor.User.Id.ToString()), ("company-admins.revoke", tenant.Admin.Id.ToString())], ignoreOrder: true);
        rows.ShouldAllBe(r => !r.DetailsJson!.Contains('@'));
    }

    [Fact]
    public async Task WithoutReplace_ASecondOwnerIsAdded_AndARepeatOnlySetsTheLimit()
    {
        var (tenant, superAdmin) = await StartAsync();
        var second = await MemberAsync(tenant.OrganizationId);

        await AssignOkAsync(superAdmin, tenant.OrganizationId, second.User.Id, userLimit: 4);
        await AssignOkAsync(superAdmin, tenant.OrganizationId, second.User.Id, userLimit: 4);
        (await App.AuditAsync("company-admins.assign")).Count.ShouldBe(1, "the repeat changed nothing");
        (await App.AuditAsync("company-admins.user-limit-changed")).ShouldBeEmpty();

        await AssignOkAsync(superAdmin, tenant.OrganizationId, second.User.Id, userLimit: 9);

        (await IsOwnerAsync(second.User.Id)).ShouldBeTrue();
        (await IsOwnerAsync(tenant.Admin.Id)).ShouldBeTrue();
        (await UserAsync(second.User.Id)).CompanyUserLimit.ShouldBe(9);
        var changed = (await AuditDetailsAsync("company-admins.user-limit-changed")).ShouldHaveSingleItem();
        changed.Details.GetProperty("from").GetInt32().ShouldBe(4);
        changed.Details.GetProperty("to").GetInt32().ShouldBe(9);
        (await App.AuditAsync("company-admins.revoke")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Revoke_WhileAnotherOwnerRemains_GivesThemTheUsers()
    {
        var (tenant, superAdmin) = await StartAsync();
        var second = await MemberAsync(tenant.OrganizationId);
        var employee = await MemberAsync(tenant.OrganizationId);
        await SetCreatedByAsync(employee.User.Id, tenant.Admin.Id);
        await AssignOkAsync(superAdmin, tenant.OrganizationId, second.User.Id);

        using var revoke = await RevokeAsync(superAdmin, tenant.OrganizationId, tenant.Admin.Id);

        revoke.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await UserAsync(employee.User.Id)).CreatedBy.ShouldBe(second.User.Id);
        var former = await UserAsync(tenant.Admin.Id);
        former.CreatedBy.ShouldBe(second.User.Id);
        former.CompanyUserLimit.ShouldBeNull();
    }

    [Fact]
    public async Task ACompanyThatLostEveryOwner_GetsANewOne_WhoTakesTheFormerOwnersUsers_NotTheStaffCreatedOnes()
    {
        var (tenant, superAdmin) = await StartAsync();
        var ofFormer = await MemberAsync(tenant.OrganizationId);
        var byStaff = await MemberAsync(tenant.OrganizationId);
        var staff = Guid.NewGuid();
        await SetCreatedByAsync(ofFormer.User.Id, tenant.Admin.Id);
        await SetCreatedByAsync(byStaff.User.Id, staff);
        using (var revoke = await RevokeAsync(superAdmin, tenant.OrganizationId, tenant.Admin.Id))
        {
            revoke.StatusCode.ShouldBe(HttpStatusCode.NoContent, "no subscription runs");
        }

        var next = await MemberAsync(tenant.OrganizationId);
        await AssignOkAsync(superAdmin, tenant.OrganizationId, next.User.Id);

        (await UserAsync(ofFormer.User.Id)).CreatedBy.ShouldBe(next.User.Id);
        (await UserAsync(byStaff.User.Id)).CreatedBy.ShouldBe(staff);

        // A former Owner can come back.
        await AssignOkAsync(superAdmin, tenant.OrganizationId, tenant.Admin.Id, userLimit: 3);
        (await IsOwnerAsync(tenant.Admin.Id)).ShouldBeTrue();
        (await UserAsync(tenant.Admin.Id)).CompanyUserLimit.ShouldBe(3);
        (await UserAsync(tenant.Admin.Id)).CreatedBy.ShouldNotBe(next.User.Id);
    }

    [Theory]
    [InlineData("user")]
    [InlineData("pro")]
    [InlineData("premium")]
    public async Task AFormerOwner_WhoHeldTheSubscription_CanBeGivenAConsumerPlan(string role)
    {
        var (tenant, superAdmin) = await StartAsync();
        await SubscribeAsync(tenant.OrganizationId, superAdmin);
        var successor = await MemberAsync(tenant.OrganizationId);
        await AssignOkAsync(superAdmin, tenant.OrganizationId, successor.User.Id, replace: tenant.Admin.Id);

        using var response = await SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{tenant.Admin.Id}/role", superAdmin, new { role });

        (await JsonOkAsync(response)).GetProperty("roleLevel").GetString().ShouldNotBeNull().ShouldBe(role, StringCompareShould.IgnoreCase);
    }

    [Fact]
    public async Task AFormerOwner_StaysAMember_AndCannotBeMadeAdmin()
    {
        var (tenant, superAdmin) = await StartAsync();
        var successor = await MemberAsync(tenant.OrganizationId);
        await AssignOkAsync(superAdmin, tenant.OrganizationId, successor.User.Id, replace: tenant.Admin.Id);

        using var response = await SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{tenant.Admin.Id}/role", superAdmin, new { role = "admin" });

        var text = await response.Content.ReadAsStringAsync(Token);
        response.IsSuccessStatusCode.ShouldBeFalse(text);
        text.ShouldContain("company-member-not-promotable");
    }

    // ---------------------------------------------------------------- the last Owner and a running subscription

    private async Task MakeStateAsync(Tenant tenant, string superAdmin, string state)
    {
        var sessionId = await SubscribeAsync(tenant.OrganizationId, superAdmin);
        if (state == "cancelled-but-running")
        {
            using var cancel = await SendAsync(HttpMethod.Post, Business(tenant.OrganizationId, "-cancel"), superAdmin, new { });
            await JsonOkAsync(cancel);
        }
        else if (state == "ended")
        {
            await CompleteAsync(sessionId, "end");
        }

        (await RowAsync(tenant.OrganizationId)).Status.ShouldBe(state switch
        {
            "trial" => SubscriptionStatus.Trialing,
            "cancelled-but-running" => SubscriptionStatus.CancelAtPeriodEnd,
            _ => SubscriptionStatus.Ended,
        });
    }

    /// <summary>Revoke and soft-delete act on the live last Owner; erase on one that is already soft-deleted.</summary>
    private async Task<HttpResponseMessage> RemoveOwnerAsync(string operation, Tenant tenant, string superAdmin, string language = "en")
    {
        if (operation == "erase")
        {
            await DbAsync(db => db.Users.Where(u => u.Id == tenant.Admin.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.DeletedAt, DateTime.UtcNow), Token));
        }

        var path = operation switch
        {
            "revoke" => OwnerUrl(tenant.OrganizationId, tenant.Admin.Id),
            "delete" => $"/api/v1/admin/users/{tenant.Admin.Id}",
            _ => $"/api/v1/admin/users/{tenant.Admin.Id}/permanent",
        };
        return await App.SendAsync(HttpMethod.Delete, path, bearer: superAdmin, headers: new Dictionary<string, string> { ["Accept-Language"] = language });
    }

    [Theory]
    [InlineData("trial", "revoke")]
    [InlineData("trial", "delete")]
    [InlineData("trial", "erase")]
    [InlineData("cancelled-but-running", "revoke")]
    [InlineData("cancelled-but-running", "delete")]
    [InlineData("cancelled-but-running", "erase")]
    public async Task TheLastOwner_CannotGo_WhileTheSubscriptionRuns(string state, string operation)
    {
        var (tenant, superAdmin) = await StartAsync();
        await MakeStateAsync(tenant, superAdmin, state);

        await AssertConflictAsync(await RemoveOwnerAsync(operation, tenant, superAdmin), "last-owner-with-subscription");

        (await IsOwnerAsync(tenant.Admin.Id)).ShouldBeTrue();
    }

    [Theory]
    [InlineData("revoke")]
    [InlineData("delete")]
    [InlineData("erase")]
    public async Task TheLastOwner_CanGo_OnceTheSubscriptionHasEnded(string operation)
    {
        var (tenant, superAdmin) = await StartAsync();
        await MakeStateAsync(tenant, superAdmin, "ended");

        using var response = await RemoveOwnerAsync(operation, tenant, superAdmin);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Token));
    }

    [Theory]
    [InlineData("en", "last Owner", "Make another user of the company the Owner first")]
    [InlineData("bg", "последният собственик", "Първо направете собственик друг потребител")]
    [InlineData("fi", "viimeinen omistaja", "Tee ensin toisesta yrityksen käyttäjästä omistaja")]
    public async Task TheLastOwnerRefusal_IsInTheRequestLanguage(string language, string title, string detail)
    {
        var (tenant, superAdmin) = await StartAsync();
        await MakeStateAsync(tenant, superAdmin, "trial");

        using var response = await RemoveOwnerAsync("revoke", tenant, superAdmin, language);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict");
        problem.GetProperty("title").GetString()!.ShouldContain(title);
        problem.GetProperty("detail").GetString()!.ShouldContain(detail);
    }

    // ---------------------------------------------------------------- refusals

    [Theory]
    [InlineData("limit-below")]
    [InlineData("limit-above")]
    [InlineData("limit-missing")]
    [InlineData("replaces-self")]
    public async Task ABadBody_Is400(string what)
    {
        var (tenant, superAdmin) = await StartAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        object body = what switch
        {
            "limit-below" => new { userLimit = -1 },
            "limit-above" => new { userLimit = 10_001 },
            "limit-missing" => new { replaceUserId = tenant.Admin.Id },
            _ => new { userLimit = 1, replaceUserId = member.User.Id },
        };

        using var response = await SendAsync(HttpMethod.Put, OwnerUrl(tenant.OrganizationId, member.User.Id), superAdmin, body);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Token));
        (await IsOwnerAsync(member.User.Id)).ShouldBeFalse();
    }

    [Fact]
    public async Task OnlyASuperAdmin_NamesAnOwner()
    {
        var (tenant, _) = await StartAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        var admin = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));
        var url = OwnerUrl(tenant.OrganizationId, member.User.Id);

        using var guest = await SendAsync(HttpMethod.Put, url, null, new { userLimit = 1 });
        guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        await AssertForbiddenAsync(await SendAsync(HttpMethod.Put, url, admin.AccessToken, new { userLimit = 1 }));
        await AssertForbiddenAsync(await SendAsync(HttpMethod.Put, url, tenant.AdminSession.AccessToken, new { userLimit = 1 }));
        (await IsOwnerAsync(member.User.Id)).ShouldBeFalse();
    }

    [Fact]
    public async Task UnknownIds_AndOtherCompaniesAccounts_Are404_AndASoftDeletedMemberIs409()
    {
        var (tenant, superAdmin) = await StartAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        var other = await NewTenantAsync("Other Co");
        var outsider = await OutsiderAsync();

        await AssertNotFoundAsync(await AssignAsync(superAdmin, Guid.NewGuid(), member.User.Id));
        await AssertNotFoundAsync(await AssignAsync(superAdmin, tenant.OrganizationId, Guid.NewGuid()));
        await AssertNotFoundAsync(await AssignAsync(superAdmin, tenant.OrganizationId, other.Admin.Id));
        await AssertNotFoundAsync(await AssignAsync(superAdmin, tenant.OrganizationId, outsider.User.Id));
        await AssertNotFoundAsync(await AssignAsync(superAdmin, tenant.OrganizationId, member.User.Id, replace: other.Admin.Id));
        (await IsOwnerAsync(member.User.Id)).ShouldBeFalse("a refused replacement names nobody");
        (await IsOwnerAsync(other.Admin.Id)).ShouldBeTrue();

        await DbAsync(db => db.Users.Where(u => u.Id == member.User.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.DeletedAt, DateTime.UtcNow), Token));
        await AssertConflictAsync(await AssignAsync(superAdmin, tenant.OrganizationId, member.User.Id), "user-deleted");
    }

    [Fact]
    public async Task AProfileSaveThatReadTheAccountBeforeALimitChange_IsRefused()
    {
        var (tenant, _) = await StartAsync();
        await using var stale = App.Factory.Services.CreateAsyncScope();
        var users = stale.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var earlier = (await users.FindByIdAsync(tenant.Admin.Id.ToString())).ShouldNotBeNull();
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<ICompanyAdminRoles>().SetCompanyUserLimitAsync(tenant.Admin.Id, 5, Token))
                .ShouldBe(TestApp.DefaultCompanyUserLimit);
        }

        earlier.DisplayName = "Changed";
        var result = await users.UpdateAsync(earlier);

        result.Succeeded.ShouldBeFalse();
        (await UserAsync(tenant.Admin.Id)).CompanyUserLimit.ShouldBe(5);
    }
}

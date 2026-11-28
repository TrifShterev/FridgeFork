using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// The GDPR export (<c>GET /me/export</c>) names the company an account belongs to and whether it is the company admin, so
/// the person can see that the company can reach their account. An ordinary account has neither.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class CompanyDataExportTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    private async Task<JsonElement> ProfileOfAsync(string bearer)
    {
        using var response = await GetAsync("/api/v1/me/export?lang=en", bearer);
        var export = await JsonOkAsync(response);
        return export.GetProperty("data").GetProperty("profile");
    }

    [Fact]
    public async Task AMembersExport_NamesTheCompany_AndIsNotACompanyAdmin()
    {
        var tenant = await StartTenantAsync(organizationName: "Export Co");
        var member = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);

        var profile = await ProfileOfAsync(member.Session.AccessToken);

        profile.GetProperty("organizationName").GetString().ShouldBe("Export Co");
        profile.GetProperty("isCompanyAdmin").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task ACompanyAdminsExport_NamesTheCompany_AndMarksTheRole()
    {
        var tenant = await StartTenantAsync(organizationName: "Export Co");

        var profile = await ProfileOfAsync(tenant.AdminSession.AccessToken);

        profile.GetProperty("organizationName").GetString().ShouldBe("Export Co");
        profile.GetProperty("isCompanyAdmin").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task AnOrdinaryAccountsExport_HasNoCompany()
    {
        await StartSeededAsync();
        var loner = await OutsiderAsync(RoleLevel.User);

        var profile = await ProfileOfAsync(loner.Session.AccessToken);

        profile.GetProperty("organizationName").ValueKind.ShouldBe(JsonValueKind.Null);
        profile.GetProperty("isCompanyAdmin").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task TheExport_NeverListsAnotherMemberOfTheCompany()
    {
        var tenant = await StartTenantAsync();
        var member = await MemberAsync(tenant.OrganizationId);
        var colleague = await MemberAsync(tenant.OrganizationId);

        using var response = await GetAsync("/api/v1/me/export", member.Session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var text = await response.Content.ReadAsStringAsync(Token);
        text.ShouldNotContain(colleague.User.Email, Case.Insensitive);
        text.ShouldNotContain(colleague.User.Id.ToString(), Case.Insensitive);
    }
}

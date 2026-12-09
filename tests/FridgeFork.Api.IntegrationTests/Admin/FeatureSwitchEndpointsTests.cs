using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingBasket;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Admin;

/// <summary>
/// Admin → Feature switches (<c>/admin/features/smart-basket</c>): who may call it, validation, the saved state, the audit
/// rows, and the resolution end to end (global switch, company override, plan rule) seen on <c>GET /me</c> and
/// <c>/me/shopping-basket</c>. Every test starts on a freshly reset database, so saved switches never leak into another test.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class FeatureSwitchEndpointsTests(SqlServerFixture database) : BasketTestBase(database)
{
    private const string FeatureUrl = "/api/v1/admin/features/smart-basket";

    private static readonly IReadOnlyDictionary<string, string?> Off = new Dictionary<string, string?> { ["ShoppingBasket:Enabled"] = "false" };

    private static string OrgUrl(Guid id) => $"{FeatureUrl}/organizations/{id}";

    private Task<HttpResponseMessage> PutGlobalAsync(string? token, bool enabled) =>
        App.SendAsync(HttpMethod.Put, FeatureUrl, new { enabled }, token);

    private Task<HttpResponseMessage> PutOrgAsync(string? token, Guid organizationId, string mode) =>
        App.SendAsync(HttpMethod.Put, OrgUrl(organizationId), new { mode }, token);

    private async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        using (response)
        {
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
            return await TestApp.JsonAsync(response);
        }
    }

    private async Task<JsonElement> CapabilitiesAsync(string token)
    {
        using var me = await App.GetAsync("/api/v1/me", token);
        return (await TestApp.JsonAsync(me)).GetProperty("capabilities");
    }

    private async Task<string?> BasketCodeAsync(string token)
    {
        using var response = await BasketAsync(token, "shop-a");
        if (response.StatusCode == HttpStatusCode.OK)
        {
            return "ok";
        }

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        return (await TestApp.JsonAsync(response)).GetProperty("code").GetString();
    }

    private Task<List<(string Action, string? Details, string? Target, Guid? Actor)>> AuditAsync(string action) =>
        WithDbAsync(async db => (await db.AuditLogs.AsNoTracking().Where(a => a.Action == action).OrderBy(a => a.Id).ToListAsync(Token))
            .Select(a => (a.Action, a.DetailsJson, a.TargetId, (Guid?)a.ActorId)).ToList());

    // ---------------------------------------------------------------- who may call it

    [Fact]
    public async Task AGuest_Gets401_OnAllThreeRoutes()
    {
        await StartBasketAsync();

        using var get = await App.GetAsync(FeatureUrl, null);
        using var put = await PutGlobalAsync(null, true);
        using var org = await PutOrgAsync(null, Guid.NewGuid(), "on");

        await get.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        await put.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
        await org.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task AProUser_Gets403_OnAllThreeRoutes()
    {
        await StartBasketAsync();
        var (_, pro) = await AccountAsync(Roles.Pro);

        using var get = await App.GetAsync(FeatureUrl, pro.AccessToken);
        using var put = await PutGlobalAsync(pro.AccessToken, true);
        using var org = await PutOrgAsync(pro.AccessToken, Guid.NewGuid(), "on");

        get.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        put.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        org.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ACompanyAdmin_Gets403_AndChangesNothing()
    {
        await StartBasketAsync(Off);
        var organization = await OrganizationAsync();
        var companyAdmin = await App.CreateCompanyAdminAsync(organization);
        var session = await App.LoginAsync(companyAdmin);

        using var get = await App.GetAsync(FeatureUrl, session.AccessToken);
        using var put = await PutGlobalAsync(session.AccessToken, true);
        using var org = await PutOrgAsync(session.AccessToken, organization, "on");

        get.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        put.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        org.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await WithDbAsync(db => db.FeatureSwitches.CountAsync(Token))).ShouldBe(0);
        (await WithDbAsync(db => db.OrganizationFeatureOverrides.CountAsync(Token))).ShouldBe(0);
    }

    [Fact]
    public async Task AnAdmin_Gets200_AndNoStore()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        using var response = await App.GetAsync(FeatureUrl, admin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store", Case.Insensitive);
    }

    // ---------------------------------------------------------------- validation

    [Fact]
    public async Task AnUnknownKey_Is400_OnEveryRoute()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        using var get = await App.GetAsync("/api/v1/admin/features/no-such-feature", admin.AccessToken);
        using var put = await App.SendAsync(HttpMethod.Put, "/api/v1/admin/features/no-such-feature", new { enabled = true }, admin.AccessToken);
        using var org = await App.SendAsync(
            HttpMethod.Put, $"/api/v1/admin/features/no-such-feature/organizations/{Guid.NewGuid()}", new { mode = "on" }, admin.AccessToken);

        await get.ShouldBeValidationProblemAsync();
        await put.ShouldBeValidationProblemAsync();
        await org.ShouldBeValidationProblemAsync();
        (await AuditAsync("features.updated")).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("maybe")]
    [InlineData("")]
    public async Task AnInvalidMode_Is400_AndNothingIsSaved(string mode)
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var organization = await OrganizationAsync();

        using var response = await PutOrgAsync(admin.AccessToken, organization, mode);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await WithDbAsync(db => db.OrganizationFeatureOverrides.CountAsync(Token))).ShouldBe(0);
        (await AuditAsync("features.organization-updated")).ShouldBeEmpty();
    }

    [Fact]
    public async Task AnUnknownOrganization_Is404_AndNotAudited()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        using var response = await PutOrgAsync(admin.AccessToken, Guid.NewGuid(), "on");

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        (await AuditAsync("features.organization-updated")).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- the saved state

    [Fact]
    public async Task BeforeAnySave_TheSourceIsConfiguration_AndNoCompaniesAreListed()
    {
        await StartBasketAsync(Off);
        var (_, admin) = await AdminAsync();

        var feature = await OkAsync(await App.GetAsync(FeatureUrl, admin.AccessToken));

        feature.GetProperty("key").GetString().ShouldBe("smart-basket");
        feature.GetProperty("enabled").GetBoolean().ShouldBeFalse();
        feature.GetProperty("source").GetString().ShouldBe("configuration");
        feature.GetProperty("configurationEnabled").GetBoolean().ShouldBeFalse();
        feature.GetProperty("updatedAt").ValueKind.ShouldBe(JsonValueKind.Null);
        feature.GetProperty("organizations").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task AfterASave_TheSourceIsAdmin_WithUpdatedAt_AndTheConfigurationFallbackIsKept()
    {
        await StartBasketAsync(Off);
        var (_, admin) = await AdminAsync();

        var saved = await OkAsync(await PutGlobalAsync(admin.AccessToken, true));
        var read = await OkAsync(await App.GetAsync(FeatureUrl, admin.AccessToken));

        foreach (var feature in new[] { saved, read })
        {
            feature.GetProperty("enabled").GetBoolean().ShouldBeTrue();
            feature.GetProperty("source").GetString().ShouldBe("admin");
            feature.GetProperty("configurationEnabled").GetBoolean().ShouldBeFalse();
            feature.GetProperty("updatedAt").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-5));
        }
    }

    [Fact]
    public async Task ASecondSave_UpdatesTheSameRow()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();

        await OkAsync(await PutGlobalAsync(admin.AccessToken, false));
        var feature = await OkAsync(await PutGlobalAsync(admin.AccessToken, true));

        feature.GetProperty("enabled").GetBoolean().ShouldBeTrue();
        (await WithDbAsync(db => db.FeatureSwitches.CountAsync(Token))).ShouldBe(1);
    }

    [Fact]
    public async Task TheCompanyList_ShowsOnlyOverrides_ByName_WithDeactivatedFlag_AndInheritRemovesTheRow()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var beta = await OrganizationAsync(name: "Beta Ltd");
        var alpha = await OrganizationAsync(name: "Alpha Oy", active: false);
        await OrganizationAsync(name: "Gamma");

        await OkAsync(await PutOrgAsync(admin.AccessToken, beta, "off"));
        var feature = await OkAsync(await PutOrgAsync(admin.AccessToken, alpha, "on"));

        var rows = feature.GetProperty("organizations").EnumerateArray().ToList();
        rows.Select(r => r.GetProperty("organizationName").GetString()).ShouldBe(["Alpha Oy", "Beta Ltd"]);
        rows[0].GetProperty("enabled").GetBoolean().ShouldBeTrue();
        rows[0].GetProperty("isDeactivated").GetBoolean().ShouldBeTrue();
        rows[1].GetProperty("enabled").GetBoolean().ShouldBeFalse();
        rows[1].GetProperty("isDeactivated").GetBoolean().ShouldBeFalse();

        var after = await OkAsync(await PutOrgAsync(admin.AccessToken, beta, "inherit"));

        after.GetProperty("organizations").GetArrayLength().ShouldBe(1);
        (await WithDbAsync(db => db.OrganizationFeatureOverrides.CountAsync(Token))).ShouldBe(1);
    }

    [Fact]
    public async Task ChangingAnExistingOverride_DoesNotAddAnotherRow()
    {
        await StartBasketAsync();
        var (_, admin) = await AdminAsync();
        var organization = await OrganizationAsync();

        await OkAsync(await PutOrgAsync(admin.AccessToken, organization, "on"));
        var feature = await OkAsync(await PutOrgAsync(admin.AccessToken, organization, "off"));

        feature.GetProperty("organizations").EnumerateArray().Single().GetProperty("enabled").GetBoolean().ShouldBeFalse();
        (await WithDbAsync(db => db.OrganizationFeatureOverrides.CountAsync(Token))).ShouldBe(1);
    }

    // ---------------------------------------------------------------- audit

    [Fact]
    public async Task TheGlobalSave_IsAudited_WithTheValueAndSourceBefore()
    {
        await StartBasketAsync(Off);
        var (adminUser, admin) = await AdminAsync();

        await OkAsync(await PutGlobalAsync(admin.AccessToken, true));
        await OkAsync(await PutGlobalAsync(admin.AccessToken, false));

        var rows = await AuditAsync("features.updated");
        rows.Count.ShouldBe(2);
        rows.ShouldAllBe(r => r.Actor == adminUser.Id && r.Target == "smart-basket");
        var first = JsonDocument.Parse(rows[0].Details!).RootElement;
        first.GetProperty("key").GetString().ShouldBe("smart-basket");
        first.GetProperty("enabled").GetBoolean().ShouldBeTrue();
        first.GetProperty("enabledBefore").GetBoolean().ShouldBeFalse();
        first.GetProperty("sourceBefore").GetString().ShouldBe("configuration");
        var second = JsonDocument.Parse(rows[1].Details!).RootElement;
        second.GetProperty("enabled").GetBoolean().ShouldBeFalse();
        second.GetProperty("enabledBefore").GetBoolean().ShouldBeTrue();
        second.GetProperty("sourceBefore").GetString().ShouldBe("admin");
    }

    [Fact]
    public async Task TheCompanySave_IsAudited_WithTheModeBeforeAndAfter_AndReadsAreNot()
    {
        await StartBasketAsync();
        var (adminUser, admin) = await AdminAsync();
        var organization = await OrganizationAsync();

        await OkAsync(await PutOrgAsync(admin.AccessToken, organization, "on"));
        await OkAsync(await PutOrgAsync(admin.AccessToken, organization, "inherit"));
        await OkAsync(await App.GetAsync(FeatureUrl, admin.AccessToken));

        var rows = await AuditAsync("features.organization-updated");
        rows.Count.ShouldBe(2);
        rows.ShouldAllBe(r => r.Actor == adminUser.Id && r.Target == organization.ToString());
        var first = JsonDocument.Parse(rows[0].Details!).RootElement;
        first.GetProperty("key").GetString().ShouldBe("smart-basket");
        first.GetProperty("modeBefore").GetString().ShouldBe("inherit");
        first.GetProperty("mode").GetString().ShouldBe("on");
        var second = JsonDocument.Parse(rows[1].Details!).RootElement;
        second.GetProperty("modeBefore").GetString().ShouldBe("on");
        second.GetProperty("mode").GetString().ShouldBe("inherit");
        (await AuditAsync("features.updated")).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- resolution end to end

    [Fact]
    public async Task GlobalOff_ProGetsSmartBasketEnabledFalse_And403FeatureDisabled()
    {
        await StartBasketAsync();
        await AddRetailerAsync("shop-a");
        var (_, admin) = await AdminAsync();
        var (_, pro) = await AccountAsync(Roles.Pro);
        (await BasketCodeAsync(pro.AccessToken)).ShouldBe("ok");

        await OkAsync(await PutGlobalAsync(admin.AccessToken, false));

        var capabilities = await CapabilitiesAsync(pro.AccessToken);
        capabilities.GetProperty("smartBasketEnabled").GetBoolean().ShouldBeFalse();
        capabilities.GetProperty("canUseSmartBasket").GetBoolean().ShouldBeFalse();
        (await BasketCodeAsync(pro.AccessToken)).ShouldBe("feature-disabled");
    }

    [Fact]
    public async Task GlobalOn_OverridesTheConfigurationOff()
    {
        await StartBasketAsync(Off);
        await AddRetailerAsync("shop-a");
        var (_, admin) = await AdminAsync();
        var (_, pro) = await AccountAsync(Roles.Pro);
        (await BasketCodeAsync(pro.AccessToken)).ShouldBe("feature-disabled");

        await OkAsync(await PutGlobalAsync(admin.AccessToken, true));

        (await CapabilitiesAsync(pro.AccessToken)).GetProperty("canUseSmartBasket").GetBoolean().ShouldBeTrue();
        (await BasketCodeAsync(pro.AccessToken)).ShouldBe("ok");
    }

    [Fact]
    public async Task CompanyOn_WhileGlobalOff_OpensItForItsMembersOnly()
    {
        await StartBasketAsync();
        await AddRetailerAsync("shop-a");
        var (_, admin) = await AdminAsync();
        var organization = await OrganizationAsync();
        var (_, member) = await MemberAsync(organization);
        var (_, outsider) = await AccountAsync(Roles.Pro);
        await OkAsync(await PutGlobalAsync(admin.AccessToken, false));
        await OkAsync(await PutOrgAsync(admin.AccessToken, organization, "on"));

        var memberCapabilities = await CapabilitiesAsync(member.AccessToken);
        var outsiderCapabilities = await CapabilitiesAsync(outsider.AccessToken);

        memberCapabilities.GetProperty("smartBasketEnabled").GetBoolean().ShouldBeTrue();
        memberCapabilities.GetProperty("canUseSmartBasket").GetBoolean().ShouldBeTrue();
        outsiderCapabilities.GetProperty("smartBasketEnabled").GetBoolean().ShouldBeFalse();
        (await BasketCodeAsync(member.AccessToken)).ShouldBe("ok");
        (await BasketCodeAsync(outsider.AccessToken)).ShouldBe("feature-disabled");
    }

    [Fact]
    public async Task CompanyOff_WhileGlobalOn_BlocksItsMembersOnly()
    {
        await StartBasketAsync();
        await AddRetailerAsync("shop-a");
        var (_, admin) = await AdminAsync();
        var organization = await OrganizationAsync();
        var (_, member) = await MemberAsync(organization);
        var (_, outsider) = await AccountAsync(Roles.Pro);
        await OkAsync(await PutGlobalAsync(admin.AccessToken, true));
        await OkAsync(await PutOrgAsync(admin.AccessToken, organization, "off"));

        (await CapabilitiesAsync(member.AccessToken)).GetProperty("smartBasketEnabled").GetBoolean().ShouldBeFalse();
        (await BasketCodeAsync(member.AccessToken)).ShouldBe("feature-disabled");
        (await BasketCodeAsync(outsider.AccessToken)).ShouldBe("ok");
    }

    [Fact]
    public async Task ADeactivatedCompanysOverride_IsIgnored_AndItsMembersFollowGlobal()
    {
        await StartBasketAsync();
        await AddRetailerAsync("shop-a");
        var (_, admin) = await AdminAsync();
        var organization = await OrganizationAsync();
        var (_, member) = await MemberAsync(organization);
        await OkAsync(await PutGlobalAsync(admin.AccessToken, false));
        await OkAsync(await PutOrgAsync(admin.AccessToken, organization, "on"));
        (await BasketCodeAsync(member.AccessToken)).ShouldBe("ok");

        await WithDbAsync(async db =>
        {
            (await db.Organizations.SingleAsync(o => o.Id == organization, Token)).DeactivatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(Token);
        });

        (await CapabilitiesAsync(member.AccessToken)).GetProperty("smartBasketEnabled").GetBoolean().ShouldBeFalse();
        (await BasketCodeAsync(member.AccessToken)).ShouldBe("feature-disabled");
    }

    [Fact]
    public async Task BelowProMemberOfAnOnCompany_SeesTheFeature_ButGets403RequiresPro()
    {
        await StartBasketAsync();
        await AddRetailerAsync("shop-a");
        var (_, admin) = await AdminAsync();
        var organization = await OrganizationAsync();
        var (_, member) = await MemberAsync(organization, RoleLevel.User);
        await OkAsync(await PutGlobalAsync(admin.AccessToken, false));
        await OkAsync(await PutOrgAsync(admin.AccessToken, organization, "on"));

        var capabilities = await CapabilitiesAsync(member.AccessToken);

        capabilities.GetProperty("smartBasketEnabled").GetBoolean().ShouldBeTrue();
        capabilities.GetProperty("canUseSmartBasket").GetBoolean().ShouldBeFalse();
        (await BasketCodeAsync(member.AccessToken)).ShouldBe("feature-requires-pro");
    }

    [Fact]
    public async Task Inherit_RemovesTheOverride_SoTheMemberFollowsGlobalAgain()
    {
        await StartBasketAsync();
        await AddRetailerAsync("shop-a");
        var (_, admin) = await AdminAsync();
        var organization = await OrganizationAsync();
        var (_, member) = await MemberAsync(organization);
        await OkAsync(await PutGlobalAsync(admin.AccessToken, false));
        await OkAsync(await PutOrgAsync(admin.AccessToken, organization, "on"));
        (await BasketCodeAsync(member.AccessToken)).ShouldBe("ok");

        await OkAsync(await PutOrgAsync(admin.AccessToken, organization, "inherit"));

        (await WithDbAsync(db => db.OrganizationFeatureOverrides.CountAsync(Token))).ShouldBe(0);
        (await BasketCodeAsync(member.AccessToken)).ShouldBe("feature-disabled");
    }
}

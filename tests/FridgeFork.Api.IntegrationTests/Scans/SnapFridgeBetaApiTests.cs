using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;

namespace FridgeFork.Api.IntegrationTests.Scans;

/// <summary>
/// The SnapMyFridge beta over the wire, with <c>SnapFridge:MinLevel=Admin</c> (the host override): a Pro or Premium account
/// is refused with 403 <c>feature-in-beta</c> before the body is read (in en, bg and fi), the quota, list and delete routes
/// answer the same, a free User still gets <c>feature-requires-pro</c>, an Admin scans. <c>GET /me</c> and <c>GET /plans</c>
/// report the beta, and the default configuration reports the feature open from Pro.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class SnapFridgeBetaApiTests(SqlServerFixture database) : ScanTestBase(database)
{
    private const string BetaCode = "feature-in-beta";
    private const string RequiresProCode = "feature-requires-pro";

    private static readonly IReadOnlyDictionary<string, string?> BetaSettings = Settings(("SnapFridge:MinLevel", "Admin"));

    /// <summary>The Problem Details title of <c>feature-in-beta</c> in each language (<c>ProblemMessages.*.resx</c>).</summary>
    public static TheoryData<string, string> BetaTitles => new()
    {
        { "en", "This feature is in beta." },
        { "bg", "Тази функция е в бета версия." },
        { "fi", "Tämä ominaisuus on beetavaiheessa." },
    };

    public static TheoryData<RoleLevel, string> HeldBackLevelsAndBodies => new()
    {
        { RoleLevel.Pro, "json" },
        { RoleLevel.Pro, "multipart" },
        { RoleLevel.Premium, "json" },
        { RoleLevel.Premium, "multipart" },
    };

    [Theory]
    [MemberData(nameof(HeldBackLevelsAndBodies))]
    public async Task ProAndPremium_PostingAScan_Get403FeatureInBeta_BeforeTheBodyIsRead(RoleLevel level, string body)
    {
        await StartScansAsync(BetaSettings);
        var account = await SignInAtAsync(level);
        var calls = AiCalls;

        using var response = body == "json"
            ? await PostJsonAsync(account.Token)
            : await ScanAsync(account.Token, Photo(1));

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe(BetaCode, $"{level} with a {body} body");
        AiCalls.ShouldBe(calls, "no AI call");
        (await ScanRowsAsync(account.UserId)).ShouldBe(0, "no scan row, so no quota reserved");
    }

    [Theory]
    [MemberData(nameof(BetaTitles))]
    public async Task ProIsRefusedWithTheBetaTitle_InEachLanguage(string lang, string title)
    {
        await StartScansAsync(BetaSettings);
        var pro = await SignInAtAsync(RoleLevel.Pro);

        using var response = await ScanAsync(pro.Token, Photo(2), lang: lang);

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe(BetaCode);
        problem.GetProperty("title").GetString().ShouldBe(title, $"lang {lang}");
    }

    [Fact]
    public async Task ProOnTheQuotaListAndDeleteRoutes_AlsoGetFeatureInBeta()
    {
        await StartScansAsync(BetaSettings);
        var pro = await SignInAtAsync(RoleLevel.Pro);

        using (var quota = await GetAsync(QuotaUrl, pro.Token))
        {
            (await quota.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString().ShouldBe(BetaCode);
        }

        using (var list = await GetAsync(ScansUrl, pro.Token))
        {
            (await list.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString().ShouldBe(BetaCode);
        }

        using (var delete = await App.SendAsync(HttpMethod.Delete, $"{ScansUrl}/{Guid.NewGuid()}", bearer: pro.Token))
        {
            (await delete.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden")).GetProperty("code").GetString().ShouldBe(BetaCode);
        }
    }

    [Fact]
    public async Task AFreeUser_IsRefusedWithFeatureRequiresPro_NotTheBeta()
    {
        await StartScansAsync(BetaSettings);
        var user = await SignInAtAsync(RoleLevel.User);

        using var response = await ScanAsync(user.Token, Photo(3));

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe(RequiresProCode);
    }

    [Fact]
    public async Task AnAdmin_CanScanDuringTheBeta()
    {
        await StartScansAsync(BetaSettings);
        var admin = await SignInAtAsync(RoleLevel.Admin);
        var calls = AiCalls;

        var scan = await ScanOkAsync(admin.Token, Photo(4));

        scan.GetProperty("id").GetGuid().ShouldNotBe(Guid.Empty);
        AiCalls.ShouldBe(calls + 1, "the fake answered the one scan");
        (await ScanRowsAsync(admin.UserId)).ShouldBe(1);
    }

    [Fact]
    public async Task GetMe_ForAProInTheBeta_ReportsNoScanAndALimitOfZero_WithTheBetaFlag()
    {
        await StartScansAsync(BetaSettings);
        var pro = await SignInAtAsync(RoleLevel.Pro);

        var caps = await CapabilitiesAsync(pro.Token);

        caps.GetProperty("canSnapFridge").GetBoolean().ShouldBeFalse();
        caps.GetProperty("snapFridgeInBeta").GetBoolean().ShouldBeTrue();
        caps.GetProperty("snapFridgeDailyLimit").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task GetMe_ForAPremiumInTheBeta_ReportsTheBetaFlag()
    {
        await StartScansAsync(BetaSettings);
        var premium = await SignInAtAsync(RoleLevel.Premium);

        var caps = await CapabilitiesAsync(premium.Token);

        caps.GetProperty("canSnapFridge").GetBoolean().ShouldBeFalse();
        caps.GetProperty("snapFridgeInBeta").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task GetMe_ForAnAdminInTheBeta_CanScanAndIsNotInTheBeta()
    {
        await StartScansAsync(BetaSettings);
        var admin = await SignInAtAsync(RoleLevel.Admin);

        var caps = await CapabilitiesAsync(admin.Token);

        caps.GetProperty("canSnapFridge").GetBoolean().ShouldBeTrue();
        caps.GetProperty("snapFridgeInBeta").GetBoolean().ShouldBeFalse();
        caps.GetProperty("snapFridgeDailyLimit").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task GetPlans_UnderTheBeta_ReportsSnapFridgeNotAvailable()
    {
        await StartScansAsync(BetaSettings);

        var plans = await TestApp.JsonAsync(await App.GetAsync("/api/v1/plans"));

        plans.GetProperty("snapFridgeAvailable").GetBoolean().ShouldBeFalse();
        plans.GetProperty("proMonthly").GetProperty("price").GetDecimal().ShouldBe(4.99m, "the prices are unchanged");
    }

    [Fact]
    public async Task GetPlans_WithTheDefaultConfiguration_ReportsSnapFridgeAvailable()
    {
        await StartScansAsync();

        var plans = await TestApp.JsonAsync(await App.GetAsync("/api/v1/plans"));

        plans.GetProperty("snapFridgeAvailable").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task GetMe_WithTheDefaultConfiguration_ProCanScanAndIsNotInTheBeta()
    {
        await StartScansAsync();
        var pro = await SignInAtAsync(RoleLevel.Pro);

        var caps = await CapabilitiesAsync(pro.Token);

        caps.GetProperty("canSnapFridge").GetBoolean().ShouldBeTrue();
        caps.GetProperty("snapFridgeInBeta").GetBoolean().ShouldBeFalse();
        caps.GetProperty("snapFridgeDailyLimit").GetInt32().ShouldBe(3);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<JsonElement> CapabilitiesAsync(string token)
    {
        using var response = await App.GetAsync("/api/v1/me", token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var me = await TestApp.JsonAsync(response);
        return me.GetProperty("capabilities");
    }

    /// <summary>A JSON body (not multipart) to the scan route: the access check must answer before any body parsing.</summary>
    private async Task<HttpResponseMessage> PostJsonAsync(string bearer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{ScansUrl}?lang=en")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await App.Client.SendAsync(request, Token);
    }
}

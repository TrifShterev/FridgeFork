using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Api.IntegrationTests.Spins;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// <c>GET /me/export</c> (headers, own data only, no credentials, hidden fridges included, audited, 5 an hour, 401 for a
/// guest) and <c>GET /admin/audit</c> (access ladder, filters, ordering, bounds, paging, reading writes no row).
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class ExportAndAuditEndpointTests(SqlServerFixture database) : PlanApiTestBase(database)
{
    private const string ExportUrl = "/api/v1/me/export";
    private const string AuditUrl = "/api/v1/admin/audit";

    // ---------------------------------------------------------------- export

    [Fact]
    public async Task Export_AsAGuest_Is401()
    {
        await StartSeededAsync();

        using var response = await App.GetAsync(ExportUrl);

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task Export_ReturnsADatedJsonAttachment_WithoutCredentials_AndWithOnlyTheCallersFridges()
    {
        await StartSeededAsync();
        var (user, session) = await SignedInAsync(RoleLevel.Pro);
        var (_, other) = await SignedInAsync(RoleLevel.Pro);
        using (await App.PostAsync("/api/v1/me/fridges", new { name = "Cottage" }, session.AccessToken)) { }
        using (await App.PostAsync("/api/v1/me/fridges", new { name = "OtherSecretName" }, other.AccessToken)) { }

        using var response = await App.GetAsync($"{ExportUrl}?lang=en", session.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var disposition = response.Content.Headers.ContentDisposition.ShouldNotBeNull();
        disposition.DispositionType.ShouldBe("attachment");
        (disposition.FileNameStar ?? disposition.FileName).ShouldNotBeNull().Trim('"').ShouldMatch(@"^fridgefork-data-\d{4}-\d{2}-\d{2}\.json$");
        var text = await response.Content.ReadAsStringAsync(Token);
        text.ShouldContain("Cottage");
        text.ShouldNotContain("OtherSecretName");
        text.ShouldNotContain(other.UserId.ToString(), Case.Insensitive);
        foreach (var secret in new[] { "passwordHash", "securityStamp", "authenticatorKey", "recoveryCode", "refreshToken", user.Password })
        {
            text.ShouldNotContain(secret, Case.Insensitive);
        }

        using var document = JsonDocument.Parse(text);
        document.RootElement.GetProperty("schemaVersion").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Export_IsAudited_AndTheSixthCallInAnHourIs429()
    {
        await StartSeededAsync(new Dictionary<string, string?> { ["RateLimits:DataExport:PermitLimit"] = "5" });
        var (user, session) = await SignedInAsync(RoleLevel.User);

        for (var i = 0; i < 5; i++)
        {
            using var ok = await App.GetAsync(ExportUrl, session.AccessToken);
            ok.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using var sixth = await App.GetAsync(ExportUrl, session.AccessToken);

        sixth.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        sixth.Headers.RetryAfter.ShouldNotBeNull();
        (await App.AuditAsync("account.data-exported")).Count(a => a.ActorId == user.Id).ShouldBe(5);
    }

    // ---------------------------------------------------------------- audit access

    [Fact]
    public async Task Audit_Access_AdminWithTotp200_Pro403_Guest401()
    {
        await StartSeededAsync();
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);
        var (_, pro) = await SignedInAsync(RoleLevel.Pro);

        using (var ok = await App.GetAsync(AuditUrl, admin.AccessToken)) { ok.StatusCode.ShouldBe(HttpStatusCode.OK); }
        using (var forbidden = await App.GetAsync(AuditUrl, pro.AccessToken)) { forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden); }
        using (var guest = await App.GetAsync(AuditUrl)) { await guest.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "unauthorized"); }
    }

    // ---------------------------------------------------------------- audit queries

    private async Task SeedAuditAsync(params (string Action, DateTime At, Guid? Actor, string? TargetType)[] rows)
    {
        await using var db = Database.CreateDbContext();
        foreach (var row in rows)
        {
            db.AuditLogs.Add(new AuditLog { Action = row.Action, At = row.At, ActorId = row.Actor, TargetType = row.TargetType });
        }

        await db.SaveChangesAsync(Token);
    }

    private async Task<JsonElement> AuditOkAsync(string bearer, string query)
    {
        using var response = await App.GetAsync($"{AuditUrl}?{query}", bearer);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private static string[] ActionsOf(JsonElement body) =>
        [.. body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("action").GetString()!)];

    [Fact]
    public async Task Audit_FiltersByExactCodeAndFamily_OrdersNewestFirst_AndBoundsFromInclusiveToExclusive()
    {
        await StartSeededAsync();
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);
        var t0 = new DateTime(2020, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        await SeedAuditAsync(
            ("zz.login", t0, null, "User"),
            ("zz.login-failed", t0.AddHours(1), null, "User"),
            ("zz.other", t0.AddHours(2), null, "Recipe"),
            ("zzz.family", t0.AddHours(3), null, "Recipe"));

        var family = await AuditOkAsync(admin.AccessToken, "action=zz&from=2020-01-01T00:00:00Z&to=2020-01-02T00:00:00Z");
        ActionsOf(family).ShouldBe(["zz.other", "zz.login-failed", "zz.login"], "newest first; family zz does not match zzz");

        var exact = await AuditOkAsync(admin.AccessToken, "action=zz.login&from=2020-01-01T00:00:00Z&to=2020-01-02T00:00:00Z");
        ActionsOf(exact).ShouldBe(["zz.login"], "an exact code does not match zz.login-failed");

        var bounds = await AuditOkAsync(admin.AccessToken, "action=zz&from=2020-01-01T10:00:00Z&to=2020-01-01T12:00:00Z");
        ActionsOf(bounds).ShouldBe(["zz.login-failed", "zz.login"], "from is inclusive and to is exclusive");

        var type = await AuditOkAsync(admin.AccessToken, "targetType=Recipe&from=2020-01-01T00:00:00Z&to=2020-01-02T00:00:00Z");
        type.GetProperty("totalCount").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task Audit_Paging_ReportsTheTotal_AndAPagePastTheEndIsEmpty()
    {
        await StartSeededAsync();
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);
        var t0 = new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await SeedAuditAsync(Enumerable.Range(0, 5).Select(i => ("pg.row", t0.AddMinutes(i), (Guid?)null, (string?)null)).ToArray());

        var page2 = await AuditOkAsync(admin.AccessToken, "action=pg&pageSize=2&page=2");
        page2.GetProperty("totalCount").GetInt32().ShouldBe(5);
        page2.GetProperty("items").GetArrayLength().ShouldBe(2);

        var past = await AuditOkAsync(admin.AccessToken, "action=pg&pageSize=2&page=9");
        past.GetProperty("totalCount").GetInt32().ShouldBe(5);
        past.GetProperty("items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Audit_WildcardsInTheFilters_AreLiteral_AndViewingWritesNoAuditRow()
    {
        await StartSeededAsync();
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);
        await SeedAuditAsync(("wc.row", new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc), null, "User"));
        var before = (await App.AuditAsync()).Count;

        var body = await AuditOkAsync(admin.AccessToken, "actorEmail=%25&targetType=%25");

        body.GetProperty("totalCount").GetInt32().ShouldBe(0, "a percent sign is not a wildcard");
        (await App.AuditAsync()).Count.ShouldBe(before);
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=101")]
    [InlineData("action=Bad%20Code")]
    [InlineData("from=2022-01-02T00:00:00Z&to=2022-01-01T00:00:00Z")]
    public async Task Audit_InvalidQuery_Is400(string query)
    {
        await StartSeededAsync();
        var (_, admin) = await SignedInAsync(RoleLevel.Admin);

        using var response = await App.GetAsync($"{AuditUrl}?{query}", admin.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Token));
    }
}

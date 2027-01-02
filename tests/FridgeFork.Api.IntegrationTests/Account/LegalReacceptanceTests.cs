using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// The legal re-acceptance gate, end to end over SQL Server: <c>pendingLegal</c> on <c>GET /me</c> and on every session,
/// the 403 <c>legal-acceptance-required</c> on <c>/me</c> and <c>/admin</c> writes while documents wait, the way out
/// (<c>POST /me/legal-acceptance</c>) and its 400 answers, and the paths the gate leaves alone (reads, <c>/auth</c>, guests).
/// An account with no consent rows (<c>consented: false</c>) has every document pending.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class LegalReacceptanceTests(SqlServerFixture database) : AccountTestBase(database)
{
    private const string AcceptPath = "/api/v1/me/legal-acceptance";
    private const string PreferencesPath = "/api/v1/me/preferences";
    private const string AdminUsersPath = "/api/v1/admin/users";
    private const string AuditAction = "account.legal-accepted";
    private const string LegalRequired = "legal-acceptance-required";

    private static readonly string[] AllDocuments = ["terms", "conduct", "contentLicence", "privacy"];

    // ---------------------------------------------------------------- helpers

    /// <summary>An account with no consent rows at all: every document is pending.</summary>
    private Task<TestUser> UnconsentedAsync(string role = Roles.User) => App.CreateUserAsync(role, consented: false);

    /// <summary>The documents of a <c>pendingLegal</c> object, in the order the API lists them.</summary>
    private static string[] DocumentsOf(JsonElement pending) =>
        [.. pending.GetProperty("documents").EnumerateArray().Select(e => e.GetString()!)];

    /// <summary>The 403 the gate answers: a <c>forbidden</c> problem with <c>code</c> = <c>legal-acceptance-required</c>.</summary>
    private static async Task ShouldBeGatedAsync(HttpResponseMessage response)
    {
        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe(LegalRequired);
    }

    private Task<HttpResponseMessage> AcceptAsync(string? bearer, params string[] documents) =>
        App.SendAsync(HttpMethod.Post, AcceptPath, new { version = CurrentLegalVersion, documents }, bearer);

    private Task<HttpResponseMessage> AcceptVersionAsync(string? bearer, string version, params string[] documents) =>
        App.SendAsync(HttpMethod.Post, AcceptPath, new { version, documents }, bearer);

    private Task<HttpResponseMessage> PreferencesWriteAsync(string bearer) =>
        App.SendAsync(HttpMethod.Put, PreferencesPath, new { commentEmails = false }, bearer);

    /// <summary>Every consent row of the account, as stored.</summary>
    private Task<List<UserConsent>> ConsentRowsAsync(Guid userId) => App.ConsentRowsAsync(userId);

    private async Task AddRoleAsync(Guid userId, string role)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(userId.ToString())).ShouldNotBeNull();
        (await users.AddToRoleAsync(user, role)).Succeeded.ShouldBeTrue();
    }

    /// <summary>A pending or an up-to-date account signed in with its password (no 2FA): the access token.</summary>
    private async Task<string> SignedInAsync(TestUser user) => (await App.LoginAsync(user)).AccessToken;

    private static object ManagedUserBody(string email) =>
        new { email, displayName = "Managed User", role = "user", password = StrongPassword };

    // ---------------------------------------------------------------- pendingLegal on /me and the sessions

    [Fact]
    public async Task Me_ForAnAccountWithNoConsents_ListsEveryDocumentAsPending()
    {
        await StartAccountAsync();
        var token = await SignedInAsync(await UnconsentedAsync());

        var me = await MeAsync(token);

        var pending = me.GetProperty("pendingLegal");
        pending.GetProperty("version").GetString().ShouldBe(CurrentLegalVersion);
        DocumentsOf(pending).ShouldBe(AllDocuments);
    }

    [Theory]
    [InlineData(Roles.User)]
    [InlineData(Roles.Pro)]
    [InlineData(Roles.Premium)]
    [InlineData(Roles.Admin)]
    public async Task Me_ForEveryRole_ListsEveryDocumentAsPending(string role)
    {
        await StartAccountAsync();
        var user = await UnconsentedAsync(role);
        var token = role == Roles.Admin ? (await App.LoginAdminAsync(user)).AccessToken : await SignedInAsync(user);

        var me = await MeAsync(token);

        DocumentsOf(me.GetProperty("pendingLegal")).ShouldBe(AllDocuments);
    }

    [Fact]
    public async Task Me_ForAPendingSuperAdmin_ListsEveryDocumentAsPending()
    {
        await StartAccountAsync();
        var superAdmin = await UnconsentedAsync(Roles.Admin);
        await EnsureRolesAsync(Roles.SuperAdmin);
        await AddRoleAsync(superAdmin.Id, Roles.SuperAdmin);
        var session = await App.LoginAdminAsync(superAdmin);

        var me = await MeAsync(session.AccessToken);

        DocumentsOf(me.GetProperty("pendingLegal")).ShouldBe(AllDocuments);
    }

    [Fact]
    public async Task Login_ReturnsPendingLegal_InTheSessionUser()
    {
        await StartAccountAsync();
        var user = await UnconsentedAsync();

        using var login = await App.LoginRawAsync(user.Email, user.Password);

        login.StatusCode.ShouldBe(HttpStatusCode.OK, await login.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(login);
        json.GetProperty("status").GetString().ShouldBe("signedIn");
        DocumentsOf(json.GetProperty("session").GetProperty("user").GetProperty("pendingLegal")).ShouldBe(AllDocuments);
    }

    [Fact]
    public async Task AdminSecondFactorLogin_ReturnsPendingLegal_InTheSessionUser()
    {
        await StartAccountAsync();
        var admin = await UnconsentedAsync(Roles.Admin);
        var challenge = await App.StartAdminLoginAsync(admin);

        using var response = await App.PostAsync("/api/v1/auth/login/2fa", new { challengeToken = challenge, code = Totp.Code(admin.TotpKey!, 0) });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(response);
        DocumentsOf(json.GetProperty("user").GetProperty("pendingLegal")).ShouldBe(AllDocuments);
    }

    [Fact]
    public async Task Refresh_ReturnsPendingLegal_InTheSessionUser()
    {
        await StartAccountAsync();
        var user = await UnconsentedAsync();
        var session = await App.LoginAsync(user);

        using var refresh = await App.RefreshAsync(session.RefreshToken);

        refresh.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await TestApp.JsonAsync(refresh);
        DocumentsOf(json.GetProperty("user").GetProperty("pendingLegal")).ShouldBe(AllDocuments);
    }

    [Fact]
    public async Task AFreshlyRegisteredAccount_IsUpToDate_OnSignUpLoginAndMe()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();

        registered.User.GetProperty("pendingLegal").ValueKind.ShouldBe(JsonValueKind.Null);
        var me = await MeAsync(registered.AccessToken);
        me.GetProperty("pendingLegal").ValueKind.ShouldBe(JsonValueKind.Null);

        using var login = await App.LoginRawAsync(registered.Email, registered.Password);
        var json = await TestApp.JsonAsync(login);
        json.GetProperty("session").GetProperty("user").GetProperty("pendingLegal").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task AnAccountWithTheDefaultConsents_IsUpToDate_AndItsWritesWork()
    {
        await StartAccountAsync();
        var user = await App.CreateUserAsync(); // four consents at the current version, as sign-up records them
        var token = await SignedInAsync(user);

        (await MeAsync(token)).GetProperty("pendingLegal").ValueKind.ShouldBe(JsonValueKind.Null);
        using var write = await PreferencesWriteAsync(token);
        write.StatusCode.ShouldBe(HttpStatusCode.OK, await write.Content.ReadAsStringAsync(Token));
    }

    // ---------------------------------------------------------------- the gate

    [Fact]
    public async Task APendingAccount_IsGatedOnAMeWrite_ButItsReadsWork()
    {
        await StartAccountAsync();
        var token = await SignedInAsync(await UnconsentedAsync());

        using (var write = await PreferencesWriteAsync(token))
        {
            await ShouldBeGatedAsync(write);
        }

        using var me = await App.GetAsync("/api/v1/me", token);
        me.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var profile = await App.GetAsync("/api/v1/me/profile", token);
        profile.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task APendingAdmin_IsGatedOnAnAdminWrite_ButItsReadsWork()
    {
        await StartAccountAsync();
        var admin = await UnconsentedAsync(Roles.Admin);
        var session = await App.LoginAdminAsync(admin);

        using (var create = await App.PostAsync(AdminUsersPath, ManagedUserBody(NewEmail("managed")), session.AccessToken))
        {
            await ShouldBeGatedAsync(create);
        }

        using var list = await App.GetAsync(AdminUsersPath, session.AccessToken);
        list.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task APendingSuperAdmin_IsGatedOnAnAdminWrite()
    {
        await StartAccountAsync();
        var superAdmin = await UnconsentedAsync(Roles.Admin);
        await EnsureRolesAsync(Roles.SuperAdmin);
        await AddRoleAsync(superAdmin.Id, Roles.SuperAdmin);
        var session = await App.LoginAdminAsync(superAdmin);

        using var create = await App.PostAsync(AdminUsersPath, ManagedUserBody(NewEmail("managed")), session.AccessToken);

        await ShouldBeGatedAsync(create);
    }

    [Fact]
    public async Task AnAccountCreatedByAnAdmin_HasEveryDocumentPending_UntilItAccepts()
    {
        await StartAccountAsync();
        // The role rows the admin create assigns (the importer seeds them in every real database).
        await EnsureRolesAsync(Roles.User);
        var admin = await App.CreateUserAsync(Roles.Admin);
        var adminSession = await App.LoginAdminAsync(admin);
        var email = NewEmail("managed");

        using var created = await App.PostAsync(AdminUsersPath, ManagedUserBody(email), adminSession.AccessToken);

        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Token));
        var userId = (await TestApp.JsonAsync(created)).GetProperty("id").GetGuid();
        (await ConsentRowsAsync(userId)).ShouldBeEmpty("the admin path records no consent");

        using var login = await App.LoginRawAsync(email, StrongPassword);
        var token = (await TestApp.JsonAsync(login)).GetProperty("session").GetProperty("accessToken").GetString()!;
        DocumentsOf((await MeAsync(token)).GetProperty("pendingLegal")).ShouldBe(AllDocuments);
        using var write = await PreferencesWriteAsync(token);
        await ShouldBeGatedAsync(write);
    }

    [Fact]
    public async Task SignIn_Refresh_AndSignOut_WorkWhileDocumentsArePending()
    {
        await StartAccountAsync();
        var user = await UnconsentedAsync();
        var session = await App.LoginAsync(user);

        using var refresh = await App.RefreshAsync(session.RefreshToken);
        refresh.StatusCode.ShouldBe(HttpStatusCode.OK, await refresh.Content.ReadAsStringAsync(Token));
        var rotated = (await TestApp.JsonAsync(refresh)).GetProperty("accessToken").GetString()!;

        using var logout = await App.SendAsync(HttpMethod.Post, "/api/v1/auth/logout", bearer: rotated);
        logout.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using var again = await App.LoginRawAsync(user.Email, user.Password);
        again.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AnOpsKeyRequest_WithNoUser_IsNotGatedByLegalDocuments()
    {
        await StartAccountAsync();
        var headers = new Dictionary<string, string> { ["X-Ops-Key"] = DbApiFactory.OpsKey };

        using var status = await App.GetAsync("/api/v1/admin/go-live-status", headers: headers);

        status.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await status.Content.ReadAsStringAsync(Token)).ShouldNotContain(LegalRequired);
    }

    [Fact]
    public async Task AnOpsKeyOnlyWrite_IsNotAnsweredWithTheLegalCode()
    {
        // The catalogue reload is admin-only (no ops key). With the ops key alone there is no user for the gate to hold.
        await StartAccountAsync();
        var headers = new Dictionary<string, string> { ["X-Ops-Key"] = DbApiFactory.OpsKey };

        using var reload = await App.SendAsync(HttpMethod.Post, "/api/v1/admin/catalogue/reload", headers: headers);

        reload.StatusCode.ShouldNotBe(HttpStatusCode.OK);
        (await reload.Content.ReadAsStringAsync(Token)).ShouldNotContain(LegalRequired);
    }

    // ---------------------------------------------------------------- accepting

    [Fact]
    public async Task AcceptingThePendingSet_ClearsPendingLegal_AndTheGatedWriteThenSucceeds()
    {
        await StartAccountAsync();
        var user = await UnconsentedAsync();
        var token = await SignedInAsync(user);
        using (var blocked = await PreferencesWriteAsync(token))
        {
            await ShouldBeGatedAsync(blocked);
        }

        using var accept = await AcceptAsync(token, AllDocuments);

        accept.StatusCode.ShouldBe(HttpStatusCode.NoContent, await accept.Content.ReadAsStringAsync(Token));
        (await MeAsync(token)).GetProperty("pendingLegal").ValueKind.ShouldBe(JsonValueKind.Null);
        using var retry = await PreferencesWriteAsync(token);
        retry.StatusCode.ShouldBe(HttpStatusCode.OK, await retry.Content.ReadAsStringAsync(Token));

        var rows = await ConsentRowsAsync(user.Id);
        rows.Count.ShouldBe(4);
        rows.ShouldAllBe(r => r.DocumentVersion == CurrentLegalVersion);
        rows.Select(r => r.Kind).ShouldBe(LegalDocuments.AllConsents, ignoreOrder: true);
    }

    [Fact]
    public async Task AnOlderAccount_AcceptsOnlyTheDocumentsThatChanged_AndOnlyThoseRows()
    {
        await StartAccountAsync();
        var user = await UnconsentedAsync();
        await App.RecordConsentsAsync(user.Id, version: "2026-11-06");
        var token = await SignedInAsync(user);
        DocumentsOf((await MeAsync(token)).GetProperty("pendingLegal")).ShouldBe(["terms", "privacy"]);

        using var accept = await AcceptAsync(token, "privacy", "terms");

        accept.StatusCode.ShouldBe(HttpStatusCode.NoContent, await accept.Content.ReadAsStringAsync(Token));
        var rows = await ConsentRowsAsync(user.Id);
        rows.Count(r => r.Kind == ConsentKind.Terms).ShouldBe(2, "the old row stays; one new row");
        rows.Count(r => r.Kind == ConsentKind.Privacy).ShouldBe(2);
        rows.Count(r => r.Kind == ConsentKind.Conduct).ShouldBe(1, "an unchanged document gets no new row");
        rows.Count(r => r.Kind == ConsentKind.ContentLicence).ShouldBe(1);
        rows.Where(r => r.DocumentVersion == CurrentLegalVersion).Select(r => r.Kind)
            .ShouldBe([ConsentKind.Terms, ConsentKind.Privacy], ignoreOrder: true);
        (await MeAsync(token)).GetProperty("pendingLegal").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task TheAcceptedRows_CarryTheClockTime_AndTheAuditRowHasNoPersonalData()
    {
        await StartAccountAsync();
        var user = await UnconsentedAsync();
        var token = await SignedInAsync(user);
        App.Clock.Advance(TimeSpan.FromDays(2));
        var acceptedAt = App.Clock.GetUtcNow();

        using var accept = await AcceptAsync(token, AllDocuments);

        accept.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var rows = await ConsentRowsAsync(user.Id);
        rows.Count.ShouldBe(4);
        rows.ShouldAllBe(r => Math.Abs((r.AcceptedAt - acceptedAt.UtcDateTime).TotalMinutes) < 1, "the rows carry the clock's time");

        var audit = (await App.AuditAsync(AuditAction)).ShouldHaveSingleItem();
        audit.ActorId.ShouldBe(user.Id);
        audit.TargetType.ShouldBe("User");
        audit.TargetId.ShouldBe(user.Id.ToString());
        audit.DetailsJson.ShouldNotBeNull();
        audit.DetailsJson.ShouldNotContain("@");
        audit.DetailsJson.ShouldNotContain(user.Email);
        using var details = JsonDocument.Parse(audit.DetailsJson);
        details.RootElement.GetProperty("version").GetString().ShouldBe(CurrentLegalVersion);
        details.RootElement.GetProperty("documents").EnumerateArray().Select(e => e.GetString()).ShouldBe(AllDocuments);
    }

    [Fact]
    public async Task AcceptingWhenNothingIsPending_IsANoOp_WithNoRowsAndNoAudit()
    {
        await StartAccountAsync();
        var registered = await RegisterAsync();

        // Nothing waits, so even a partial list is not a mismatch: the handler does nothing.
        using var accept = await AcceptAsync(registered.AccessToken, "terms");

        accept.StatusCode.ShouldBe(HttpStatusCode.NoContent, await accept.Content.ReadAsStringAsync(Token));
        (await ConsentRowsAsync(registered.UserId)).Count.ShouldBe(4);
        (await App.AuditAsync(AuditAction)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ASubsetOfThePendingSet_IsRefused_WithTheDocumentsMismatchCode()
    {
        await StartAccountAsync();
        var user = await UnconsentedAsync();
        var token = await SignedInAsync(user);

        using var accept = await AcceptAsync(token, "terms");

        var problem = await accept.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");
        problem.GetProperty("code").GetString().ShouldBe("legal-documents-mismatch");
        problem.GetProperty("errors").TryGetProperty("documents", out _).ShouldBeTrue();
        (await ConsentRowsAsync(user.Id)).ShouldBeEmpty("a refused acceptance records nothing");
        (await App.AuditAsync(AuditAction)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ASupersetOfThePendingSet_IsRefused_WithTheDocumentsMismatchCode()
    {
        await StartAccountAsync();
        var user = await UnconsentedAsync();
        await App.RecordConsentsAsync(user.Id, version: "2026-11-06");
        var token = await SignedInAsync(user);

        using var accept = await AcceptAsync(token, AllDocuments);

        var problem = await accept.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");
        problem.GetProperty("code").GetString().ShouldBe("legal-documents-mismatch");
        (await ConsentRowsAsync(user.Id)).Count.ShouldBe(4, "only the old rows");
    }

    [Fact]
    public async Task AnAccountAt20261129_HasTermsAndPrivacyPending_AcceptingThemUnblocksWrites()
    {
        await StartAccountAsync();
        var user = await UnconsentedAsync();
        await App.RecordConsentsAsync(user.Id, version: "2026-11-29");
        var token = await SignedInAsync(user);
        DocumentsOf((await MeAsync(token)).GetProperty("pendingLegal")).ShouldBe(["terms", "privacy"]);
        using (var blocked = await PreferencesWriteAsync(token))
        {
            await ShouldBeGatedAsync(blocked);
        }

        using var accept = await AcceptAsync(token, "terms", "privacy");

        accept.StatusCode.ShouldBe(HttpStatusCode.NoContent, await accept.Content.ReadAsStringAsync(Token));
        (await MeAsync(token)).GetProperty("pendingLegal").ValueKind.ShouldBe(JsonValueKind.Null);
        using var retry = await PreferencesWriteAsync(token);
        retry.StatusCode.ShouldBe(HttpStatusCode.OK, await retry.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task AnAccountAt20261129_AcceptingOnlyPrivacy_IsAMismatch()
    {
        await StartAccountAsync();
        var user = await UnconsentedAsync();
        await App.RecordConsentsAsync(user.Id, version: "2026-11-29");
        var token = await SignedInAsync(user);

        using var accept = await AcceptAsync(token, "privacy");

        var problem = await accept.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");
        problem.GetProperty("code").GetString().ShouldBe("legal-documents-mismatch");
    }

    [Fact]
    public async Task AnAccountAt20261129_SeesTheCurrentVersion_WithTermsAndPrivacyPending()
    {
        await StartAccountAsync();
        var user = await UnconsentedAsync();
        await App.RecordConsentsAsync(user.Id, version: "2026-11-29");
        var token = await SignedInAsync(user);

        var me = await MeAsync(token);

        me.GetProperty("legalVersion").GetString().ShouldBe(CurrentLegalVersion);
        DocumentsOf(me.GetProperty("pendingLegal")).ShouldBe(["terms", "privacy"]);
    }

    [Fact]
    public async Task AnAccountAt20261213_IsBlockedOnAWrite_UntilItAcceptsPrivacyAlone()
    {
        await StartAccountAsync();
        var user = await UnconsentedAsync();
        await App.RecordConsentsAsync(user.Id, version: "2026-12-13");
        var token = await SignedInAsync(user);
        DocumentsOf((await MeAsync(token)).GetProperty("pendingLegal")).ShouldBe(["privacy"]);
        using (var blocked = await PreferencesWriteAsync(token))
        {
            await ShouldBeGatedAsync(blocked);
        }

        using var accept = await AcceptAsync(token, "privacy");

        accept.StatusCode.ShouldBe(HttpStatusCode.NoContent, await accept.Content.ReadAsStringAsync(Token));
        var rows = await ConsentRowsAsync(user.Id);
        rows.Count.ShouldBe(5, "four old rows and one new");
        rows.Where(r => r.DocumentVersion == CurrentLegalVersion).ShouldHaveSingleItem().Kind.ShouldBe(ConsentKind.Privacy);
        (await MeAsync(token)).GetProperty("pendingLegal").ValueKind.ShouldBe(JsonValueKind.Null);
        using var retry = await PreferencesWriteAsync(token);
        retry.StatusCode.ShouldBe(HttpStatusCode.OK, await retry.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task AnAccountAtThePlansVersion_HasTermsAndPrivacyPending()
    {
        await StartAccountAsync();
        var user = await UnconsentedAsync();
        await App.RecordConsentsAsync(user.Id, version: "2026-11-13.2");
        var token = await SignedInAsync(user);

        DocumentsOf((await MeAsync(token)).GetProperty("pendingLegal")).ShouldBe(["terms", "privacy"]);
    }

    [Fact]
    public async Task ADifferentSetOfTheSameSize_IsRefused_WithTheDocumentsMismatchCode()
    {
        await StartAccountAsync();
        var user = await UnconsentedAsync();
        await App.RecordConsentsAsync(user.Id, version: "2026-11-06");
        var token = await SignedInAsync(user);

        using var accept = await AcceptAsync(token, "conduct", "privacy");

        var problem = await accept.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");
        problem.GetProperty("code").GetString().ShouldBe("legal-documents-mismatch");
    }

    [Fact]
    public async Task AnOutdatedVersion_IsRefused_WithTheVersionCode()
    {
        await StartAccountAsync();
        var user = await UnconsentedAsync();
        var token = await SignedInAsync(user);

        using var accept = await AcceptVersionAsync(token, "2026-11-06", AllDocuments);

        var problem = await accept.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");
        problem.GetProperty("code").GetString().ShouldBe("legal-version-mismatch");
        (await ConsentRowsAsync(user.Id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task DuplicatedOrMissingDocuments_ArePlainValidation()
    {
        await StartAccountAsync();
        var token = await SignedInAsync(await UnconsentedAsync());

        using var duplicated = await AcceptAsync(token, "terms", "terms");
        var duplicate = await duplicated.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");
        duplicate.TryGetProperty("code", out _).ShouldBeFalse();
        duplicate.GetProperty("errors").TryGetProperty("documents", out _).ShouldBeTrue();

        using var missing = await App.SendAsync(HttpMethod.Post, AcceptPath, new { version = CurrentLegalVersion, documents = (string[]?)null }, token);
        var nullList = await missing.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation");
        nullList.TryGetProperty("code", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task AGuest_IsUnauthorized_OnTheAcceptance()
    {
        await StartAccountAsync();

        using var response = await AcceptAsync(null, AllDocuments);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}

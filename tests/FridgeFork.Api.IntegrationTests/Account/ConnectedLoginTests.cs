using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>Connected sign-in methods (<c>/me/logins</c>): connect and disconnect, through the fake provider.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class ConnectedLoginTests(SqlServerFixture database) : ExternalProviderTestBase(database)
{
    private static FakeAnswer Answer(string? sub = null) => new(sub ?? NewSub(), "provider-side@example.test");

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response, HttpStatusCode status, string slug) =>
        (await response.ShouldBeProblemAsync(status, slug)).GetProperty("code").GetString();

    private async Task WithUserAsync(Guid id, Func<UserManager<ApplicationUser>, ApplicationUser, Task> work)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        await work(users, (await users.FindByIdAsync(id.ToString())).ShouldNotBeNull());
    }

    private Task SetColumnsAsync(Guid userId, Action<ApplicationUser> change) =>
        WithDbAsync(async db =>
        {
            change(await db.Users.SingleAsync(u => u.Id == userId, Token));
            return await db.SaveChangesAsync(Token);
        });

    // ---------------------------------------------------------------- connecting

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Connect_LinksTheProvider_WithoutASessionOrARefreshCookie_AndItThenSignsIn(string provider)
    {
        await StartFakeAsync();
        var user = await RegisterConfirmedAsync();
        var before = await LoginsAsync(user.AccessToken);
        Method(before, provider).ShouldBe((false, true, false));
        var loginsBefore = (await App.AuditAsync("auth.login")).Count;
        var sessionsBefore = await WithDbAsync(db => db.RefreshTokens.CountAsync(t => t.UserId == user.UserId, Token));
        var sub = NewSub();
        var browser = NewBrowser();

        var location = await LinkAsync(browser, provider, user.AccessToken, Answer(sub));

        location.AbsoluteUri.ShouldBe(AccountPage("linked=" + provider));
        browser.SawRefreshCookie.ShouldBeFalse();
        browser.Has(ProviderBrowser.LinkCookie).ShouldBeFalse();
        (await App.AuditAsync("auth.login")).Count.ShouldBe(loginsBefore);
        (await WithDbAsync(db => db.RefreshTokens.CountAsync(t => t.UserId == user.UserId, Token))).ShouldBe(sessionsBefore);
        var after = await LoginsAsync(user.AccessToken);
        Method(after, provider).ShouldBe((true, false, true));
        var audit = (await App.AuditAsync("auth.external-linked")).ShouldHaveSingleItem();
        audit.ActorId.ShouldBe(user.UserId);
        audit.DetailsJson.ShouldNotBeNull().ShouldContain(provider);
        audit.DetailsJson.ShouldNotContain("@");
        audit.DetailsJson.ShouldNotContain(sub);

        var signIn = await SignInAsync(provider, Answer(sub));
        signIn.Location.GetLeftPart(UriPartial.Path).ShouldBe($"{PublicWebBase}/en/auth/external/done");
        using var refreshed = await App.RefreshAsync(signIn.RefreshToken);
        (await TestApp.JsonAsync(refreshed)).GetProperty("user").GetProperty("id").GetGuid().ShouldBe(user.UserId);
    }

    [Fact]
    public async Task TheStartAddress_AndTheLinkCookie_AreSafe()
    {
        await StartFakeAsync();
        var user = await RegisterConfirmedAsync();
        using var response = await App.PostAsync($"{Logins}/google/link", new { password = StrongPassword, lang = "fi" }, user.AccessToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        (await TestApp.JsonAsync(response)).GetProperty("startUrl").GetString().ShouldBe($"{Start}/google/start?lang=fi&link=true");
        var cookie = response.Headers.GetValues("Set-Cookie").Select(SetCookie.Parse).Single(c => c.Name == ProviderBrowser.LinkCookie);
        cookie.HttpOnly.ShouldBeTrue();
        cookie.Secure.ShouldBeTrue();
        cookie.SameSite.ShouldBe("lax", StringCompareShould.IgnoreCase);
        cookie.Path.ShouldBe(Start);
        cookie.Value.ShouldNotContain(user.UserId.ToString("N"));
    }

    [Fact]
    public async Task TheLinkCookie_WorksOnce()
    {
        await StartFakeAsync();
        var user = await RegisterConfirmedAsync();
        var browser = NewBrowser();
        var startUrl = await AskToLinkAsync(browser, "google", user.AccessToken);

        var first = await browser.FollowAsync(startUrl);
        var second = await browser.FollowAsync(startUrl);

        first.OriginalString.ShouldStartWith($"{Start}/google/callback");
        second.AbsoluteUri.ShouldBe(AccountPage("linkError=external-failed"));
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(6, false)]
    public async Task TheLinkCookie_ExpiresAfterFiveMinutes(int minutes, bool works)
    {
        await StartFakeAsync();
        var user = await RegisterConfirmedAsync();
        var browser = NewBrowser();
        var startUrl = await AskToLinkAsync(browser, "google", user.AccessToken);
        App.Clock.Advance(TimeSpan.FromMinutes(minutes));

        var location = await browser.FollowAsync(startUrl);

        if (works)
        {
            location.OriginalString.ShouldStartWith($"{Start}/google/callback");
        }
        else
        {
            location.AbsoluteUri.ShouldBe(AccountPage("linkError=external-failed"));
        }
    }

    [Fact]
    public async Task TheLinkCookie_OfAnotherProvider_OrNoCookie_Fails()
    {
        await StartFakeAsync();
        var user = await RegisterConfirmedAsync();
        var browser = NewBrowser();
        await AskToLinkAsync(browser, "google", user.AccessToken);

        var otherProvider = await browser.FollowAsync($"{Start}/facebook/start?lang=en&link=true");
        var noCookie = await NewBrowser().FollowAsync($"{Start}/google/start?lang=en&link=true");
        var forged = NewBrowser();
        forged.Set(ProviderBrowser.LinkCookie, "not-a-ticket", Start);
        var garbage = await forged.FollowAsync($"{Start}/google/start?lang=bg&link=true");

        otherProvider.AbsoluteUri.ShouldBe(AccountPage("linkError=external-failed"));
        noCookie.AbsoluteUri.ShouldBe(AccountPage("linkError=external-failed"));
        garbage.AbsoluteUri.ShouldBe(AccountPage("linkError=external-failed", "bg"));
        (await StoredLoginsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task ANormalStart_IgnoresTheLinkCookie()
    {
        await StartFakeAsync();
        var user = await RegisterConfirmedAsync();
        var browser = NewBrowser();
        await AskToLinkAsync(browser, "google", user.AccessToken);

        var trip = await SignInAsync("google", new FakeAnswer(NewSub(), NewEmail("normal")), browser: browser);

        trip.Location.GetLeftPart(UriPartial.Path).ShouldBe($"{PublicWebBase}/en/signup");
        browser.Has(ProviderBrowser.LinkCookie).ShouldBeTrue("only a link start takes it");
        (await StoredLoginsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task ALogin_OfAnotherAccount_IsTaken()
    {
        await StartFakeAsync();
        var owner = await SignUpAsync("google");
        var user = await RegisterConfirmedAsync();

        var location = await LinkAsync(NewBrowser(), "google", user.AccessToken, Answer(owner.Sub));

        location.AbsoluteUri.ShouldBe(AccountPage("linkError=external-login-taken"));
        (await StoredLoginsAsync()).ShouldHaveSingleItem().UserId.ShouldBe(owner.Id);
        var audit = (await App.AuditAsync("auth.external-refused")).ShouldHaveSingleItem();
        audit.ActorId.ShouldBe(user.UserId);
        audit.DetailsJson.ShouldNotBeNull().ShouldContain("link-login-taken");
        audit.DetailsJson.ShouldNotContain(owner.Sub);
        audit.DetailsJson.ShouldNotContain(owner.Id.ToString());
        audit.DetailsJson.ShouldNotContain("@");
    }

    [Fact]
    public async Task ASecondLoginOfTheSameProvider_IsRefused_AtTheStartAndAtTheEnd()
    {
        await StartFakeAsync();
        var user = await RegisterConfirmedAsync();
        var late = NewBrowser();
        var lateComplete = await LinkUpToCompleteAsync(late, "google", user.AccessToken, Answer());
        var sub = NewSub();
        await LinkAsync(NewBrowser(), "google", user.AccessToken, Answer(sub));

        var location = await late.FollowAsync(lateComplete);
        using var ask = await PostLinkAsync(NewBrowser(), "google", user.AccessToken);

        location.AbsoluteUri.ShouldBe(AccountPage("linkError=external-provider-linked"));
        (await CodeOfAsync(ask, HttpStatusCode.Conflict, "conflict")).ShouldBe("external-provider-linked");
        (await StoredLoginsAsync()).ShouldHaveSingleItem().ProviderKey.ShouldBe(sub);
    }

    [Theory]
    [InlineData("logout", "external-failed")]
    [InlineData("admin", "external-refused")]
    [InlineData("disabled", "external-refused")]
    [InlineData("deleted", "external-refused")]
    [InlineData("unconfirmed", "external-refused")]
    public async Task WhatChangesDuringTheRoundTrip_IsCheckedAgain(string change, string error)
    {
        await StartFakeAsync();
        var user = await RegisterConfirmedAsync();
        var browser = NewBrowser();
        var complete = await LinkUpToCompleteAsync(browser, "google", user.AccessToken, Answer());
        switch (change)
        {
            case "logout":
                using (var response = await App.PostAsync("/api/v1/auth/logout", bearer: user.AccessToken))
                {
                    response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
                }

                break;
            case "admin":
                await EnsureRolesAsync(Roles.Admin);
                await WithUserAsync(user.UserId, async (users, entity) => (await users.AddToRoleAsync(entity, Roles.Admin)).Succeeded.ShouldBeTrue());
                break;
            case "disabled":
                await SetColumnsAsync(user.UserId, u => u.LockoutEnd = DateTimeOffset.UtcNow.AddYears(100));
                break;
            case "deleted":
                await SetColumnsAsync(user.UserId, u => u.DeletedAt = DateTime.UtcNow);
                break;
            default:
                await SetColumnsAsync(user.UserId, u => u.EmailConfirmed = false);
                break;
        }

        var location = await browser.FollowAsync(complete);

        location.AbsoluteUri.ShouldBe(AccountPage("linkError=" + error));
        browser.SawRefreshCookie.ShouldBeFalse();
        (await StoredLoginsAsync()).ShouldBeEmpty();
        (await App.AuditAsync("auth.external-linked")).ShouldBeEmpty();
        foreach (var row in await App.AuditAsync("auth.external-refused"))
        {
            row.DetailsJson.ShouldNotBeNull().ShouldNotContain("@");
        }
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task ACancelledOrFailedConnect_LandsOnTheAccountPage(string provider)
    {
        await StartFakeAsync();
        var user = await RegisterConfirmedAsync();
        var cancelled = NewBrowser();
        var callback = await cancelled.FollowAsync(await AskToLinkAsync(cancelled, provider, user.AccessToken));
        var cancel = await AnswerAsync(cancelled, callback, Answer() with { Outcome = "cancel" });
        var failed = NewBrowser();
        callback = await failed.FollowAsync(await AskToLinkAsync(failed, provider, user.AccessToken));
        var failure = await AnswerAsync(failed, callback, Answer() with { Outcome = "nonsense" });

        cancel.AbsoluteUri.ShouldBe(AccountPage("linkError=external-failed"));
        failure.AbsoluteUri.ShouldBe(AccountPage("linkError=external-failed"));
        (await StoredLoginsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task APasswordAccount_MustSendTheRightPassword()
    {
        await StartFakeAsync();
        var user = await RegisterConfirmedAsync();
        var browser = NewBrowser();

        using var missing = await PostLinkAsync(browser, "google", user.AccessToken, password: null);
        using var wrong = await PostLinkAsync(browser, "google", user.AccessToken, password: "Wrong-Password-9!");
        using var unknown = await App.PostAsync($"{Logins}/twitter/link", new { password = StrongPassword, lang = "en" }, user.AccessToken);
        using var noLang = await App.PostAsync($"{Logins}/google/link", new { password = StrongPassword }, user.AccessToken);
        using var guest = await App.PostAsync($"{Logins}/google/link", new { password = StrongPassword, lang = "en" });
        using var guestList = await App.GetAsync(Logins);
        using var guestDelete = await App.SendAsync(HttpMethod.Delete, $"{Logins}/google", new { });

        (await missing.ShouldBeValidationProblemAsync()).ShouldBe(["password"]);
        await wrong.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "wrong-password");
        (await unknown.ShouldBeValidationProblemAsync()).ShouldBe(["provider"]);
        (await noLang.ShouldBeValidationProblemAsync()).ShouldBe(["lang"]);
        guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        guestList.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        guestDelete.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        browser.Has(ProviderBrowser.LinkCookie).ShouldBeFalse();
    }

    [Fact]
    public async Task AnAccountWithoutAPassword_ConnectsOnlyWithinTenMinutesOfSigningIn()
    {
        await StartFakeAsync();
        var account = await SignUpAsync("google");
        var browser = NewBrowser();

        App.Clock.Advance(TimeSpan.FromMinutes(9));
        using var fresh = await PostLinkAsync(browser, "facebook", account.AccessToken, password: null);
        App.Clock.Advance(TimeSpan.FromMinutes(2));
        using var stale = await PostLinkAsync(browser, "apple", account.AccessToken, password: null);
        using var staleUnlink = await UnlinkAsync("google", account.AccessToken);

        fresh.StatusCode.ShouldBe(HttpStatusCode.OK, await fresh.Content.ReadAsStringAsync(Token));
        (await CodeOfAsync(stale, HttpStatusCode.Forbidden, "forbidden")).ShouldBe("reauthentication-required");
        // The only method: refused before the age of the session is looked at.
        (await CodeOfAsync(staleUnlink, HttpStatusCode.Conflict, "conflict")).ShouldBe("last-sign-in-method");
    }

    [Theory]
    [InlineData(Roles.Admin)]
    [InlineData(Roles.SuperAdmin)]
    public async Task AdminAccounts_CannotConnect(string role)
    {
        await StartFakeAsync();
        var admin = role == Roles.SuperAdmin ? await CreateSuperAdminAsync() : await App.CreateUserAsync(Roles.Admin);
        var session = await App.LoginAdminAsync(admin);

        using var response = await PostLinkAsync(NewBrowser(), "google", session.AccessToken, admin.Password);
        var logins = await LoginsAsync(session.AccessToken);

        (await CodeOfAsync(response, HttpStatusCode.Forbidden, "forbidden")).ShouldBe("external-login-not-allowed-for-role");
        response.Headers.Contains("Set-Cookie").ShouldBeFalse();
        logins.GetProperty("methods").EnumerateArray().ShouldAllBe(m => !m.GetProperty("canLink").GetBoolean());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Wrong-Password-9!")]
    [InlineData(StrongPassword)]
    public async Task AnUnconfirmedEmail_CannotConnect_WhateverThePassword(string? password)
    {
        await StartFakeAsync();
        var user = await RegisterAsync();
        var browser = NewBrowser();

        using var response = await PostLinkAsync(browser, "google", user.AccessToken, password);
        var logins = await LoginsAsync(user.AccessToken);

        (await CodeOfAsync(response, HttpStatusCode.Forbidden, "forbidden")).ShouldBe("email-not-confirmed");
        response.Headers.Contains("Set-Cookie").ShouldBeFalse();
        logins.GetProperty("methods").EnumerateArray().ShouldAllBe(m => !m.GetProperty("canLink").GetBoolean());
    }

    [Fact]
    public async Task AnUnconfirmedAccount_CanStillDisconnect()
    {
        await StartFakeAsync();
        var user = await RegisterAsync();
        await AddLoginAsync(user.UserId, "google", NewSub());

        using var response = await UnlinkAsync("google", user.AccessToken, StrongPassword);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Token));
        (await StoredLoginsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task TwoAccountsConnectingTheSameLoginAtOnce_OneWins()
    {
        await StartFakeAsync();
        var sub = NewSub();
        var first = await RegisterConfirmedAsync();
        var second = await RegisterConfirmedAsync();
        var firstBrowser = NewBrowser();
        var secondBrowser = NewBrowser();
        var firstComplete = await LinkUpToCompleteAsync(firstBrowser, "google", first.AccessToken, Answer(sub));
        var secondComplete = await LinkUpToCompleteAsync(secondBrowser, "google", second.AccessToken, Answer(sub));

        var landed = await Task.WhenAll(firstBrowser.FollowAsync(firstComplete), secondBrowser.FollowAsync(secondComplete));

        landed.Select(u => u.AbsoluteUri).Order().ShouldBe(
            new[] { AccountPage("linkError=external-login-taken"), AccountPage("linked=google") }.Order());
        (await StoredLoginsAsync()).ShouldHaveSingleItem();
    }

    // ---------------------------------------------------------------- disconnecting

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task TheLastSignInMethod_CannotBeDisconnected(string provider)
    {
        await StartFakeAsync();
        var account = await SignUpAsync(provider);

        using var response = await UnlinkAsync(provider, account.AccessToken);
        var logins = await LoginsAsync(account.AccessToken);

        (await CodeOfAsync(response, HttpStatusCode.Conflict, "conflict")).ShouldBe("last-sign-in-method");
        logins.GetProperty("hasPassword").GetBoolean().ShouldBeFalse();
        Method(logins, provider).ShouldBe((true, false, false));
        (await StoredLoginsAsync()).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ASwitchedOffProvider_DoesNotCountAsAWayIn_ButCanBeDisconnected()
    {
        // Google only, configured the real way: Facebook is off.
        await StartAccountAsync(new Dictionary<string, string?> { ["Auth:External:Google:ClientId"] = "id", ["Auth:External:Google:ClientSecret"] = "secret" });
        var user = await RegisterConfirmedAsync();
        await AddLoginAsync(user.UserId, "google", NewSub());
        await AddLoginAsync(user.UserId, "facebook", NewSub());
        await WithUserAsync(user.UserId, async (users, entity) => (await users.RemovePasswordAsync(entity)).Succeeded.ShouldBeTrue());

        var logins = await LoginsAsync(user.AccessToken);
        using var google = await UnlinkAsync("google", user.AccessToken);
        using var facebook = await UnlinkAsync("facebook", user.AccessToken);
        using var apple = await PostLinkAsync(NewBrowser(), "apple", user.AccessToken, password: null);

        logins.GetProperty("methods").EnumerateArray().Select(m => m.GetProperty("provider").GetString()).ShouldBe(["google", "facebook"]);
        Method(logins, "google").ShouldBe((true, false, false));
        Method(logins, "facebook").ShouldBe((true, false, true));
        (await CodeOfAsync(google, HttpStatusCode.Conflict, "conflict")).ShouldBe("last-sign-in-method");
        facebook.StatusCode.ShouldBe(HttpStatusCode.NoContent, await facebook.Content.ReadAsStringAsync(Token));
        await apple.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task TwoParallelDisconnects_KeepOneMethod()
    {
        await StartFakeAsync();
        var account = await SignUpAsync("google");
        await AddLoginAsync(account.Id, "facebook", NewSub());

        var responses = await Task.WhenAll(UnlinkAsync("google", account.AccessToken), UnlinkAsync("facebook", account.AccessToken));

        using var google = responses[0];
        using var facebook = responses[1];
        responses.Select(r => r.StatusCode).Order().ShouldBe([HttpStatusCode.NoContent, HttpStatusCode.Conflict]);
        (await StoredLoginsAsync()).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Disconnect_EndsTheOtherSessions_KeepsThisOne_AndIsAudited()
    {
        await StartFakeAsync();
        var user = await RegisterConfirmedAsync();
        var sub = NewSub();
        await AddLoginAsync(user.UserId, "google", sub);
        var other = await LoginAgainAsync(user);

        using var response = await UnlinkAsync("google", user.AccessToken, StrongPassword);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Token));
        using var mine = await App.GetAsync("/api/v1/me", user.AccessToken);
        using var mineRefresh = await App.RefreshAsync(user.RefreshToken);
        using var theirs = await App.GetAsync("/api/v1/me", other.AccessToken);
        using var theirsRefresh = await App.RefreshAsync(other.RefreshToken);
        mine.StatusCode.ShouldBe(HttpStatusCode.OK);
        mineRefresh.StatusCode.ShouldBe(HttpStatusCode.OK);
        theirs.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        theirsRefresh.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var audit = (await App.AuditAsync("auth.external-unlinked")).ShouldHaveSingleItem();
        audit.ActorId.ShouldBe(user.UserId);
        audit.DetailsJson.ShouldNotBeNull().ShouldContain("google");
        audit.DetailsJson.ShouldNotContain(sub);
        audit.DetailsJson.ShouldNotContain("@");
    }

    [Fact]
    public async Task OneUser_CannotSeeOrDisconnectAnothersLogins()
    {
        await StartFakeAsync();
        var victim = await SignUpAsync("google");
        await AddLoginAsync(victim.Id, "facebook", NewSub());
        var attacker = await RegisterConfirmedAsync();

        var logins = await LoginsAsync(attacker.AccessToken);
        using var response = await UnlinkAsync("google", attacker.AccessToken, StrongPassword);
        using var byQuery = await App.SendAsync(HttpMethod.Delete, $"{Logins}/google?userId={victim.Id}", new { password = StrongPassword, userId = victim.Id }, attacker.AccessToken);

        logins.GetProperty("methods").EnumerateArray().ShouldAllBe(m => !m.GetProperty("linked").GetBoolean());
        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await byQuery.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        (await StoredLoginsAsync(victim.Id)).Count.ShouldBe(2);
    }
}

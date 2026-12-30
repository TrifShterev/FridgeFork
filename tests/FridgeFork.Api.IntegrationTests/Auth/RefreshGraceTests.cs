using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Auth;

/// <summary>
/// The grace window of POST /auth/refresh (<c>Auth:RefreshReuseGrace</c>, 30 s): a browser whose page load interrupted a
/// refresh still holds the replaced cookie, and gets one more token for it while no newer one was used. The API clock is
/// frozen (<see cref="MutableTimeProvider.Freeze"/>), so only the tests move time.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class RefreshGraceTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string Ip = "203.0.113.50";
    private const string Reuse = "auth.refresh-reuse";
    private const string Grace = "auth.refresh-grace";
    private const string NewPassword = "New-Correct-Password-9!";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ---------------------------------------------------------------- the interrupted refresh

    [Theory]
    [InlineData(true)] // the browser stored the first answer (B) after all
    [InlineData(false)] // the browser got the grace answer (C)
    public async Task AnInterruptedRefresh_KeepsTheSession_WhicheverCookieTheBrowserKept(bool keepsTheFirstSuccessor)
    {
        await StartFrozenAsync();
        var user = await App.CreateUserAsync();
        var session = await App.LoginAsync(user);
        var a = session.RefreshToken;
        var b = await RefreshedAsync(a);
        App.Clock.Advance(TimeSpan.FromSeconds(10));

        using var again = await App.RefreshAsync(a);

        again.StatusCode.ShouldBe(HttpStatusCode.OK, await again.Content.ReadAsStringAsync(Token));
        var cookie = TestApp.RefreshCookieOf(again).ShouldNotBeNull();
        cookie.HttpOnly.ShouldBeTrue();
        cookie.Secure.ShouldBeTrue();
        cookie.Path.ShouldBe("/api/v1/auth/refresh");
        var c = cookie.Value;
        c.ShouldNotBe(a);
        c.ShouldNotBe(b.Cookie);
        var json = await TestApp.JsonAsync(again);
        json.GetProperty("user").GetProperty("id").GetGuid().ShouldBe(user.Id);
        await ShouldWorkAsync(json.GetProperty("accessToken").GetString()!);

        var row = (await App.AuditAsync(Grace)).ShouldHaveSingleItem();
        row.ActorId.ShouldBe(user.Id);
        row.Ip.ShouldBe(Ip);
        Detail(row.DetailsJson, "secondsSinceReplacement").GetInt32().ShouldBe(10);
        (await App.AuditAsync(Reuse)).ShouldBeEmpty();

        // The chain goes on from whichever cookie the browser has.
        var next = await RefreshedAsync(keepsTheFirstSuccessor ? b.Cookie : c);
        var later = await RefreshedAsync(next.Cookie);
        var last = await RefreshedAsync(later.Cookie);
        await ShouldWorkAsync(last.AccessToken);
        (await App.AuditAsync(Reuse)).ShouldBeEmpty();
        await ShouldNotBeAuditedAsync(a, b.Cookie, c, next.Cookie, last.Cookie);
    }

    // ---------------------------------------------------------------- the window

    [Theory]
    [InlineData(null, 30, null)] // the default: exactly 30 s is still inside
    [InlineData(null, 31, "window-expired")]
    [InlineData("00:00:00", 0, "grace-off")] // off: an immediate second use ends the session, as before
    [InlineData("-00:00:05", 0, "grace-off")]
    [InlineData("00:02:00", 120, null)]
    [InlineData("00:02:00", 121, "window-expired")]
    [InlineData("00:00:05", 6, "window-expired")]
    public async Task TheWindow_FollowsTheSetting(string? setting, int secondsLater, string? refusedBecause)
    {
        await StartFrozenAsync(setting);
        var session = await App.LoginAsync(await App.CreateUserAsync());
        var b = await RefreshedAsync(session.RefreshToken);
        App.Clock.Advance(TimeSpan.FromSeconds(secondsLater));

        using var again = await App.RefreshAsync(session.RefreshToken);

        if (refusedBecause is null)
        {
            again.StatusCode.ShouldBe(HttpStatusCode.OK, await again.Content.ReadAsStringAsync(Token));
            var row = (await App.AuditAsync(Grace)).ShouldHaveSingleItem();
            Detail(row.DetailsJson, "secondsSinceReplacement").GetInt32().ShouldBe(secondsLater);
            (await App.AuditAsync(Reuse)).ShouldBeEmpty();
        }
        else
        {
            await ShouldEndTheSessionAsync(again, refusedBecause, b);
        }
    }

    [Fact]
    public async Task AGraceUse_DoesNotExtendTheWindow()
    {
        await StartFrozenAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync());
        await RefreshedAsync(session.RefreshToken);
        App.Clock.Advance(TimeSpan.FromSeconds(20));
        var c = await RefreshedAsync(session.RefreshToken);
        App.Clock.Advance(TimeSpan.FromSeconds(15)); // 35 s after the replacement, 15 after the grace use

        using var again = await App.RefreshAsync(session.RefreshToken);

        await ShouldEndTheSessionAsync(again, "window-expired", c);
    }

    // ---------------------------------------------------------------- a successor was used

    [Fact]
    public async Task OnceTheSuccessorWasUsed_TheOldCookie_IsReuse_EvenInsideTheWindow()
    {
        await StartFrozenAsync();
        var user = await App.CreateUserAsync();
        var session = await App.LoginAsync(user);
        var b = await RefreshedAsync(session.RefreshToken);
        var newest = await RefreshedAsync(b.Cookie);

        using var again = await App.RefreshAsync(session.RefreshToken);

        await ShouldEndTheSessionAsync(again, "successor-used", newest);
        (await App.AuditAsync(Grace)).ShouldBeEmpty();
        await ShouldNotBeAuditedAsync(session.RefreshToken, b.Cookie, newest.Cookie);
    }

    [Theory]
    [InlineData("first", "second", "superseded")] // B was used, then the losing C shows up
    [InlineData("second", "first", "superseded")] // C was used, then the losing B shows up
    [InlineData("second", "original", "successor-used")] // C was used: A must not get another token either
    public async Task AfterOneSiblingWasUsed_TheOthers_AreReuse(string used, string presented, string reason)
    {
        await StartFrozenAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync());
        var cookies = new Dictionary<string, string> { ["original"] = session.RefreshToken };
        cookies["first"] = (await RefreshedAsync(session.RefreshToken)).Cookie;
        cookies["second"] = (await RefreshedAsync(session.RefreshToken)).Cookie;
        var newest = await RefreshedAsync(cookies[used]);

        using var loser = await App.RefreshAsync(cookies[presented]);

        await ShouldEndTheSessionAsync(loser, reason, newest);
    }

    // ---------------------------------------------------------------- never grace

    [Theory]
    [InlineData("logout", "revoked")]
    [InlineData("password-reset", "revoked")]
    [InlineData("disabled", "account-disabled")]
    public async Task AfterTheSessionOrAccountWasEnded_TheOldCookie_GetsNoGrace(string how, string reason)
    {
        await StartFrozenAsync();
        var user = await App.CreateUserAsync();
        var session = await App.LoginAsync(user);
        var b = await RefreshedAsync(session.RefreshToken);

        switch (how)
        {
            case "logout":
                using (var logout = await App.PostAsync("/api/v1/auth/logout", bearer: b.AccessToken))
                {
                    logout.StatusCode.ShouldBe(HttpStatusCode.NoContent);
                }

                break;
            case "password-reset":
                using (var reset = await ResetPasswordAsync(user.Id, await ResetTokenAsync(user.Id)))
                {
                    reset.StatusCode.ShouldBe(HttpStatusCode.NoContent);
                }

                break;
            default:
                await LockOutUntilAsync(user.Id, DateTimeOffset.UtcNow.AddYears(100));
                break;
        }

        using var again = await App.RefreshAsync(session.RefreshToken);

        await ShouldEndTheSessionAsync(again, reason, b);
        (await App.AuditAsync(Grace)).ShouldBeEmpty();
    }

    [Fact]
    public async Task AFailedLoginLockout_StillAllowsTheGraceUse()
    {
        await StartFrozenAsync();
        var user = await App.CreateUserAsync();
        var session = await App.LoginAsync(user);
        await RefreshedAsync(session.RefreshToken);
        await LockOutUntilAsync(user.Id, DateTimeOffset.UtcNow.AddMinutes(10));

        var c = await RefreshedAsync(session.RefreshToken);

        await ShouldWorkAsync(c.AccessToken);
        (await App.AuditAsync(Grace)).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Admins_AndSuperAdmins_NeverGetGrace(bool superAdmin)
    {
        await StartFrozenAsync();
        var admin = await App.CreateUserAsync(Roles.Admin);
        if (superAdmin)
        {
            await AddRoleAsync(admin.Id, Roles.SuperAdmin);
        }

        var session = await App.LoginAdminAsync(admin);
        var b = await RefreshedAsync(session.RefreshToken);

        using var again = await App.RefreshAsync(session.RefreshToken);

        await ShouldEndTheSessionAsync(again, "admin", b);
        (await App.AuditAsync(Grace)).ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- parallel requests

    [Fact]
    public async Task FourParallelRefreshes_AllSucceed_AndTheFirstCookieUsedWins()
    {
        await StartFrozenAsync();
        var session = await App.LoginAsync(await App.CreateUserAsync());

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => App.RefreshAsync(session.RefreshToken)));
        List<string> cookies;
        try
        {
            responses.Select(r => r.StatusCode).ShouldAllBe(status => status == HttpStatusCode.OK);
            cookies = [.. responses.Select(r => TestApp.RefreshCookieOf(r).ShouldNotBeNull().Value)];
        }
        finally
        {
            Dispose(responses);
        }

        cookies.Distinct().Count().ShouldBe(4);
        cookies.ShouldNotContain(session.RefreshToken);
        (await App.AuditAsync(Grace)).Count.ShouldBe(3);
        (await App.AuditAsync(Reuse)).ShouldBeEmpty();

        var winner = await RefreshedAsync(cookies[2]);
        using var loser = await App.RefreshAsync(cookies[0]);

        await ShouldEndTheSessionAsync(loser, "superseded", winner);
        await ShouldNotBeAuditedAsync([session.RefreshToken, winner.Cookie, .. cookies]);
    }

    [Fact]
    public async Task TwoParallelRefreshes_OfAnAdmin_OnlyOneSucceeds()
    {
        await StartFrozenAsync();
        var session = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));

        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => App.RefreshAsync(session.RefreshToken)));
        try
        {
            responses.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
            responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized).ShouldBe(1);
        }
        finally
        {
            Dispose(responses);
        }

        Detail((await App.AuditAsync(Reuse)).ShouldHaveSingleItem().DetailsJson, "reason").GetString().ShouldBe("admin");
        (await LiveTokensAsync()).ShouldBe(0);
    }

    // ---------------------------------------------------------------- races with revocation

    [Theory]
    [InlineData(false)] // a rotation against the logout
    [InlineData(true)] // a grace use and a rotation against the logout
    public async Task Refresh_RacingALogout_LeavesNoLiveToken(bool withGraceUse)
    {
        await StartFrozenAsync();
        var user = await App.CreateUserAsync();

        for (var round = 0; round < 6; round++)
        {
            var session = await App.LoginAsync(user);
            var successor = withGraceUse ? await RefreshedAsync(session.RefreshToken) : default;
            var access = successor.AccessToken ?? session.AccessToken;

            var refreshes = new List<Task<HttpResponseMessage>> { App.RefreshAsync(session.RefreshToken) };
            var logout = App.PostAsync("/api/v1/auth/logout", bearer: access);
            if (successor.Cookie is not null)
            {
                refreshes.Add(App.RefreshAsync(successor.Cookie));
            }

            await ShouldAllBeAnsweredAndRevokedAsync(logout, refreshes, round);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Refresh_RacingAPasswordReset_LeavesNoLiveToken(bool withGraceUse)
    {
        await StartFrozenAsync();

        for (var round = 0; round < 5; round++)
        {
            var user = await App.CreateUserAsync();
            var session = await App.LoginAsync(user);
            var successor = withGraceUse ? await RefreshedAsync(session.RefreshToken) : default;
            var resetToken = await ResetTokenAsync(user.Id);

            var refreshes = new List<Task<HttpResponseMessage>> { App.RefreshAsync(session.RefreshToken) };
            var reset = ResetPasswordAsync(user.Id, resetToken);
            refreshes.Add(App.RefreshAsync(successor.Cookie ?? session.RefreshToken));

            await ShouldAllBeAnsweredAndRevokedAsync(reset, refreshes, round);
        }
    }

    // ---------------------------------------------------------------- helpers

    private async Task StartFrozenAsync(string? grace = null)
    {
        var settings = grace is null ? null : new Dictionary<string, string?> { ["Auth:RefreshReuseGrace"] = grace };
        await StartAsync(settings: settings, configureServices: services => services.AddSingleton<IStartupFilter, PeerFilter>());
        App.Clock.Freeze();
    }

    private async Task<(string Cookie, string AccessToken)> RefreshedAsync(string cookie)
    {
        using var response = await App.RefreshAsync(cookie);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(response);
        return (TestApp.RefreshCookieOf(response).ShouldNotBeNull().Value, json.GetProperty("accessToken").GetString()!);
    }

    private async Task ShouldWorkAsync(string accessToken)
    {
        using var me = await App.GetAsync("/api/v1/me", accessToken);
        me.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>401 with the cookie cleared, one reuse row with <paramref name="reason"/>, and the newest token dead too.</summary>
    private async Task ShouldEndTheSessionAsync(HttpResponseMessage response, string reason, (string Cookie, string AccessToken) newest)
    {
        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "session-expired");
        TestApp.RefreshCookieOf(response).ShouldNotBeNull().Value.ShouldBeEmpty();
        var row = (await App.AuditAsync(Reuse)).ShouldHaveSingleItem();
        Detail(row.DetailsJson, "reason").GetString().ShouldBe(reason);
        (await LiveTokensAsync()).ShouldBe(0);

        using var refresh = await App.RefreshAsync(newest.Cookie);
        await refresh.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "session-expired");
        using var me = await App.GetAsync("/api/v1/me", newest.AccessToken);
        me.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private async Task ShouldAllBeAnsweredAndRevokedAsync(
        Task<HttpResponseMessage> revocation, List<Task<HttpResponseMessage>> refreshes, int round)
    {
        var responses = await Task.WhenAll([revocation, .. refreshes]);
        try
        {
            responses[0].StatusCode.ShouldBe(HttpStatusCode.NoContent, $"round {round}: the revoking request");
            foreach (var refresh in responses.Skip(1))
            {
                refresh.StatusCode.ShouldBeOneOf([HttpStatusCode.OK, HttpStatusCode.Unauthorized], $"round {round}");
            }

            (await LiveTokensAsync()).ShouldBe(0, $"round {round}");

            // Whatever a winning refresh handed out is dead as well.
            foreach (var refresh in responses.Skip(1).Where(r => r.StatusCode == HttpStatusCode.OK))
            {
                using var next = await App.RefreshAsync(TestApp.RefreshCookieOf(refresh).ShouldNotBeNull().Value);
                next.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"round {round}");
            }
        }
        finally
        {
            Dispose(responses);
        }
    }

    /// <summary>Tokens that could still be used: neither replaced nor revoked.</summary>
    private async Task<int> LiveTokensAsync()
    {
        await using var db = Database.CreateDbContext();
        return await db.RefreshTokens.CountAsync(t => t.ReplacedById == null && t.RevokedAt == null, Token);
    }

    private async Task ShouldNotBeAuditedAsync(params string[] tokens)
    {
        foreach (var row in await App.AuditAsync())
        {
            var text = string.Join(' ', row.DetailsJson, row.TargetId);
            foreach (var token in tokens)
            {
                text.ShouldNotContain(token);
            }
        }
    }

    private async Task<string> ResetTokenAsync(Guid userId)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var resets = scope.ServiceProvider.GetRequiredService<IPasswordResets>();
        return (await resets.CreateTokenAsync(userId, Token)).ShouldNotBeNull();
    }

    private Task<HttpResponseMessage> ResetPasswordAsync(Guid userId, string token) =>
        App.PostAsync("/api/v1/auth/password/reset", new { userId, token, newPassword = NewPassword });

    private async Task LockOutUntilAsync(Guid userId, DateTimeOffset until)
    {
        await using var db = Database.CreateDbContext();
        var user = await db.Users.SingleAsync(u => u.Id == userId, Token);
        user.LockoutEnd = until;
        await db.SaveChangesAsync(Token);
    }

    private async Task AddRoleAsync(Guid userId, string role)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        if (!await roles.RoleExistsAsync(role))
        {
            (await roles.CreateAsync(new IdentityRole<Guid>(role))).Succeeded.ShouldBeTrue();
        }

        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(userId.ToString())).ShouldNotBeNull();
        (await users.AddToRoleAsync(user, role)).Succeeded.ShouldBeTrue();
    }

    private static JsonElement Detail(string? detailsJson, string name)
    {
        using var document = JsonDocument.Parse(detailsJson.ShouldNotBeNull());
        return document.RootElement.GetProperty(name).Clone();
    }

    private static void Dispose(IEnumerable<HttpResponseMessage> responses)
    {
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    /// <summary>TestServer has no TCP peer: gives every request one, so the audit rows' IP can be asserted.</summary>
    private sealed class PeerFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(Ip);
                return following(context);
            });
            next(app);
        };
    }
}

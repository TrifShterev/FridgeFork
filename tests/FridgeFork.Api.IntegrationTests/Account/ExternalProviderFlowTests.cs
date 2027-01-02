using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Auth.External;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>
/// Sign-in with each provider by HTTP through the fake, Apple's refresh token from sign-up to revocation, and the password
/// an account without one gets from "Forgot password". The routing of outcomes after a successful round-trip (existing
/// e-mail, Admin, 2FA, ...) is in <see cref="ExternalSignInTests"/>.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class ExternalProviderFlowTests(SqlServerFixture database) : ExternalProviderTestBase(database)
{
    // ---------------------------------------------------------------- the flows

    [Fact]
    public async Task TheFake_SwitchesAllThreeOn_InTheFixedOrder()
    {
        await StartFakeAsync();

        using var providers = await App.GetAsync("/api/v1/auth/providers");

        (await TestApp.JsonAsync(providers)).GetProperty("providers").EnumerateArray().Select(p => p.GetString())
            .ShouldBe(["google", "facebook", "apple"]);
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task SignUp_ThenALaterSignIn_OpensTheSameAccount(string provider)
    {
        await StartFakeAsync();
        var account = await SignUpAsync(provider);

        var again = await SignInAsync(provider, new FakeAnswer(account.Sub, account.Email), lang: "fi");

        again.Location.GetLeftPart(UriPartial.Path).ShouldBe($"{PublicWebBase}/fi/auth/external/done");
        again.SetRefreshCookie.ShouldBeTrue();
        using var refreshed = await App.RefreshAsync(again.RefreshToken);
        refreshed.StatusCode.ShouldBe(HttpStatusCode.OK, await refreshed.Content.ReadAsStringAsync(Token));
        var user = (await TestApp.JsonAsync(refreshed)).GetProperty("user");
        user.GetProperty("id").GetGuid().ShouldBe(account.Id);
        user.GetProperty("externalLogins").EnumerateArray().Select(p => p.GetString()).ShouldBe([provider]);
        user.GetProperty("hasPassword").GetBoolean().ShouldBeFalse();
        (await StoredLoginsAsync()).ShouldHaveSingleItem().LoginProvider.ShouldBe(Scheme(provider));
    }

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task Cancel_GoesToLoginWithExternalFailed_AndSignsNobodyIn(string provider)
    {
        await StartFakeAsync();

        var trip = await SignInAsync(provider, new FakeAnswer(NewSub(), "x@example.test", Outcome: "cancel"), lang: "fi");

        trip.Location.AbsoluteUri.ShouldBe($"{PublicWebBase}/fi/login?error=external-failed");
        trip.SetRefreshCookie.ShouldBeFalse();
    }

    [Theory]
    [InlineData("google", false)]
    [InlineData("google", null)]
    [InlineData("apple", false)]
    [InlineData("apple", null)]
    public async Task AnUnverifiedEmail_FromGoogleOrApple_IsExternalEmailMissing(string provider, bool? verified)
    {
        await StartFakeAsync();

        var trip = await SignInAsync(provider, new FakeAnswer(NewSub(), "unverified@example.test", EmailVerified: verified));

        trip.Location.AbsoluteUri.ShouldBe($"{PublicWebBase}/en/login?error=external-email-missing");
        trip.SetRefreshCookie.ShouldBeFalse();
    }

    [Fact]
    public async Task ACallback_WithoutTheCorrelationCookieOfThisBrowser_Fails()
    {
        await StartFakeAsync();
        var started = NewBrowser();
        var callback = await started.FollowAsync($"{Start}/apple/start?lang=en");
        var other = NewBrowser();

        var location = await AnswerAsync(other, callback, new FakeAnswer(NewSub(), "x@example.test"));

        location.AbsoluteUri.ShouldBe($"{PublicWebBase}/en/login?error=external-failed");
        other.SawRefreshCookie.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- Apple's refresh token

    [Fact]
    public async Task ApplesRefreshToken_IsEncrypted_ReplacedAtTheNextSignIn_AndNeverShown()
    {
        await StartFakeAsync();
        var account = await SignUpAsync("apple");
        var first = await ReadTokenAsync(account.Id);
        var firstStored = (await StoredTokenValueAsync(account.Id)).ShouldNotBeNull();

        await SignInAsync("apple", new FakeAnswer(account.Sub, account.Email));
        var second = await ReadTokenAsync(account.Id);
        var secondStored = (await StoredTokenValueAsync(account.Id)).ShouldNotBeNull();

        first.ShouldStartWith("fake-apple-refresh-");
        second.ShouldStartWith("fake-apple-refresh-");
        second.ShouldNotBe(first);
        firstStored.ShouldNotContain("fake-apple");
        secondStored.ShouldNotContain("fake-apple");
        using var me = await App.GetAsync("/api/v1/me", account.AccessToken);
        using var export = await App.GetAsync("/api/v1/me/export", account.AccessToken);
        using var logins = await App.GetAsync(Logins, account.AccessToken);
        export.StatusCode.ShouldBe(HttpStatusCode.OK);
        foreach (var response in new[] { me, export, logins })
        {
            var text = await response.Content.ReadAsStringAsync(Token);
            text.ShouldNotContain("fake-apple");
            text.ShouldNotContain(secondStored);
        }

        foreach (var row in await App.AuditAsync())
        {
            (row.DetailsJson ?? string.Empty).ShouldNotContain("fake-apple");
        }
    }

    [Theory]
    [InlineData("google")]
    [InlineData("facebook")]
    public async Task OnlyApple_LeavesATokenBehind(string provider)
    {
        await StartFakeAsync();
        var account = await SignUpAsync(provider);

        (await WithDbAsync(db => db.UserTokens.CountAsync(t => t.UserId == account.Id && t.Name == "refresh_token", Token))).ShouldBe(0);
    }

    [Fact]
    public async Task SelfDelete_RevokesAtApple_AndDeletesTheStoredToken()
    {
        await StartFakeAsync();
        var account = await SignUpAsync("apple");
        var token = await ReadTokenAsync(account.Id);

        using var deleted = await App.SendAsync(HttpMethod.Delete, "/api/v1/me", new { }, account.AccessToken);

        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync(Token));
        Revocation.Revoked.ShouldBe([(Application.Abstractions.Auth.ExternalProvider.Apple, token)]);
        (await StoredTokenValueAsync(account.Id)).ShouldBeNull();
    }

    [Fact]
    public async Task WhenAppleCannotBeReached_SelfDeleteStillWorks_AndTheEraseTriesAgain()
    {
        await StartFakeAsync();
        var account = await SignUpAsync("apple");
        var token = await ReadTokenAsync(account.Id);
        Revocation.Fails = true;

        using var deleted = await App.SendAsync(HttpMethod.Delete, "/api/v1/me", new { }, account.AccessToken);

        deleted.StatusCode.ShouldBe(HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync(Token));
        Revocation.Revoked.ShouldBeEmpty();
        (await StoredTokenValueAsync(account.Id)).ShouldNotBeNull("kept for the erase");

        Revocation.Fails = false;
        var superAdmin = await App.LoginAdminAsync(await CreateSuperAdminAsync());
        using var erased = await DeleteAsync($"/api/v1/admin/users/{account.Id}/permanent", superAdmin.AccessToken);

        erased.StatusCode.ShouldBe(HttpStatusCode.NoContent, await erased.Content.ReadAsStringAsync(Token));
        Revocation.Revoked.ShouldBe([(Application.Abstractions.Auth.ExternalProvider.Apple, token)]);
        (await StoredTokenValueAsync(account.Id)).ShouldBeNull();
    }

    [Fact]
    public async Task AnAccountSoftDeletedByAnAdmin_IsRevokedWhenErased()
    {
        await StartFakeAsync();
        var account = await SignUpAsync("apple");
        var token = await ReadTokenAsync(account.Id);
        var superAdmin = await App.LoginAdminAsync(await CreateSuperAdminAsync());
        using var soft = await DeleteAsync($"/api/v1/admin/users/{account.Id}", superAdmin.AccessToken);
        soft.StatusCode.ShouldBe(HttpStatusCode.NoContent, await soft.Content.ReadAsStringAsync(Token));
        Revocation.Revoked.ShouldBeEmpty("a soft delete can be restored");

        using var erased = await DeleteAsync($"/api/v1/admin/users/{account.Id}/permanent", superAdmin.AccessToken);

        erased.StatusCode.ShouldBe(HttpStatusCode.NoContent, await erased.Content.ReadAsStringAsync(Token));
        Revocation.Revoked.ShouldBe([(Application.Abstractions.Auth.ExternalProvider.Apple, token)]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisconnectingApple_RevokesIt_OrKeepsTheTokenWhenAppleFails(bool appleFails)
    {
        await StartFakeAsync();
        var user = await RegisterConfirmedAsync();
        (await LinkAsync(NewBrowser(), "apple", user.AccessToken, new FakeAnswer(NewSub(), null))).AbsoluteUri
            .ShouldBe(AccountPage("linked=apple"));
        var token = await ReadTokenAsync(user.UserId);
        Revocation.Fails = appleFails;

        using var unlinked = await UnlinkAsync("apple", user.AccessToken, StrongPassword);

        unlinked.StatusCode.ShouldBe(HttpStatusCode.NoContent, await unlinked.Content.ReadAsStringAsync(Token));
        (await StoredLoginsAsync(user.UserId)).ShouldBeEmpty();
        if (appleFails)
        {
            (await StoredTokenValueAsync(user.UserId)).ShouldNotBeNull();
            Revocation.Revoked.ShouldBeEmpty();
        }
        else
        {
            (await StoredTokenValueAsync(user.UserId)).ShouldBeNull();
            Revocation.Revoked.ShouldBe([(Application.Abstractions.Auth.ExternalProvider.Apple, token)]);
        }
    }

    // ---------------------------------------------------------------- a password for an account without one

    [Theory]
    [MemberData(nameof(AllProviders))]
    public async Task ForgotPassword_GivesAnAccountWithoutAPasswordOne(string provider)
    {
        await StartFakeAsync();
        var account = await SignUpAsync(provider);
        const string chosen = "Brand-New-Password-9!";

        using var forgot = await App.PostAsync("/api/v1/auth/password/forgot", new { email = account.Email });
        forgot.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var mail = await ResetMailAsync(account.Email);
        var uid = System.Text.RegularExpressions.Regex.Match(mail, @"uid=(?<v>[0-9a-fA-F-]{36})").Groups["v"].Value;
        var token = Uri.UnescapeDataString(System.Text.RegularExpressions.Regex.Match(mail, @"[?&]token=(?<v>[^\s&]+)").Groups["v"].Value);
        using var reset = await App.PostAsync("/api/v1/auth/password/reset", new { userId = Guid.Parse(uid), token, newPassword = chosen });

        reset.StatusCode.ShouldBe(HttpStatusCode.NoContent, await reset.Content.ReadAsStringAsync(Token));
        using var login = await App.LoginRawAsync(account.Email, chosen);
        login.StatusCode.ShouldBe(HttpStatusCode.OK, await login.Content.ReadAsStringAsync(Token));
        var access = (await TestApp.JsonAsync(login)).GetProperty("session").GetProperty("accessToken").GetString()!;
        var logins = await LoginsAsync(access);
        logins.GetProperty("hasPassword").GetBoolean().ShouldBeTrue();
        Method(logins, provider).ShouldBe((true, false, true));
    }

    /// <summary>The reset mail may be sent after the response: wait for it.</summary>
    private async Task<string> ResetMailAsync(string email)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var mail = App.Emails.Sent.LastOrDefault(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase)
                && m.TextBody.Contains("reset-password", StringComparison.Ordinal));
            if (mail is not null)
            {
                return mail.TextBody;
            }

            (DateTime.UtcNow < deadline).ShouldBeTrue("no password reset e-mail");
            await Task.Delay(100, Token);
        }
    }
}

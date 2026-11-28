using System.Net;
using System.Security.Claims;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>What the fake <c>ff_external</c> scheme hands to <c>GET /auth/external/complete</c>: the provider's answer after a successful round-trip.</summary>
public sealed class FakeExternalSignIn
{
    private readonly Lock _gate = new();
    private ClaimsPrincipal? _principal;
    private readonly Dictionary<string, string?> _items = new(StringComparer.Ordinal);

    /// <summary>How many times the complete endpoint deleted the external cookie (it must, every time).</summary>
    public int SignOuts { get; set; }

    public void Succeed(string provider, string key, string? email, string? name, string lang = "en", string? next = null)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, key) };
        if (email is not null)
        {
            claims.Add(new Claim(ClaimTypes.Email, email));
        }

        if (name is not null)
        {
            claims.Add(new Claim(ClaimTypes.Name, name));
        }

        lock (_gate)
        {
            _principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "fake-" + provider));
            _items.Clear();
            _items["ff.provider"] = provider;
            _items["ff.lang"] = lang;
            if (next is not null)
            {
                _items["ff.next"] = next;
            }
        }
    }

    public void Fail()
    {
        lock (_gate)
        {
            _principal = null;
            _items.Clear();
        }
    }

    public AuthenticateResult Authenticate(string scheme)
    {
        lock (_gate)
        {
            if (_principal is null)
            {
                return AuthenticateResult.NoResult();
            }

            var properties = new AuthenticationProperties(new Dictionary<string, string?>(_items));
            return AuthenticateResult.Success(new AuthenticationTicket(_principal, properties, scheme));
        }
    }
}

/// <summary>Stands in for the short-lived <c>ff_external</c> cookie handler: the round-trip with Google or Facebook already happened.</summary>
public sealed class FakeExternalHandler(FakeExternalSignIn state) : IAuthenticationHandler, IAuthenticationSignOutHandler
{
    private AuthenticationScheme? _scheme;

    public Task InitializeAsync(AuthenticationScheme scheme, HttpContext context)
    {
        _scheme = scheme;
        return Task.CompletedTask;
    }

    public Task<AuthenticateResult> AuthenticateAsync() => Task.FromResult(state.Authenticate(_scheme!.Name));

    public Task ChallengeAsync(AuthenticationProperties? properties) => Task.CompletedTask;

    public Task ForbidAsync(AuthenticationProperties? properties) => Task.CompletedTask;

    public Task SignOutAsync(AuthenticationProperties? properties)
    {
        state.SignOuts++;
        return Task.CompletedTask;
    }
}

/// <summary>
/// Google and Facebook sign-in without the providers: the configured providers switch the routes on, the <c>ff_external</c>
/// scheme handler is replaced by a fake that returns the identity a provider would, and the complete endpoint's redirects are
/// checked for a new user, an existing local e-mail, a linked login (with and without 2FA), Admin accounts and the failures.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class ExternalSignInTests(SqlServerFixture database) : AccountTestBase(database)
{
    private const string CompletePath = "/api/v1/auth/external/complete";

    private readonly FakeExternalSignIn _fake = new();

    private static readonly Dictionary<string, string?> BothProviders = new()
    {
        ["Auth:External:Google:ClientId"] = "test-google-id",
        ["Auth:External:Google:ClientSecret"] = "test-google-secret",
        ["Auth:External:Facebook:ClientId"] = "test-facebook-id",
        ["Auth:External:Facebook:ClientSecret"] = "test-facebook-secret",
    };

    private Task StartExternalAsync(IReadOnlyDictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>(BothProviders);
        foreach (var (key, value) in extra ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        return StartAccountAsync(
            settings,
            services =>
            {
                services.AddSingleton(_fake);
                services.Configure<AuthenticationOptions>(options => options.SchemeMap["ff_external"].HandlerType = typeof(FakeExternalHandler));
            });
    }

    private async Task<HttpResponseMessage> CompleteAsync() => await App.GetAsync(CompletePath);

    private static Uri LocationOf(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        return response.Headers.Location.ShouldNotBeNull();
    }

    private static string QueryValue(Uri uri, string name) =>
        uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).Where(p => p[0] == name).Select(p => Uri.UnescapeDataString(p[1])).Single();

    private async Task<Uri> CompleteAsRedirectAsync()
    {
        using var response = await CompleteAsync();
        return LocationOf(response);
    }

    /// <summary>An account without a password, linked to a provider login (and optionally with 2FA); returns its authenticator key or null.</summary>
    private async Task<(Guid Id, string Email, string? TotpKey)> CreateLinkedUserAsync(string provider, string key, string role = Roles.User, bool twoFactor = false)
    {
        await EnsureRolesAsync(role);
        var email = NewEmail("linked");
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            DisplayName = "Linked User",
            CreatedAt = DateTime.UtcNow,
        };
        (await users.CreateAsync(user)).Succeeded.ShouldBeTrue();
        (await users.AddToRoleAsync(user, role)).Succeeded.ShouldBeTrue();
        (await users.AddLoginAsync(user, new UserLoginInfo(provider, key, provider))).Succeeded.ShouldBeTrue();
        // Sign-up records the four current consents; a linked account created here has accepted them too (up to date).
        await App.RecordConsentsAsync(user.Id);
        string? totp = null;
        if (twoFactor)
        {
            (await users.ResetAuthenticatorKeyAsync(user)).Succeeded.ShouldBeTrue();
            totp = await users.GetAuthenticatorKeyAsync(user);
            (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded.ShouldBeTrue();
        }

        return (user.Id, email, totp);
    }

    private async Task<Dictionary<string, object?>> ExternalBodyAsync(string ticket)
    {
        var body = RegisterBody("ignored@example.test");
        body.Remove("email");
        body.Remove("password");
        body["ticket"] = ticket;
        await Task.CompletedTask;
        return body;
    }

    // ---------------------------------------------------------------- providers and start

    [Fact]
    public async Task Providers_ListsOnlyTheConfiguredOnes()
    {
        await StartExternalAsync();
        using var both = await App.GetAsync("/api/v1/auth/providers");
        var bothList = (await TestApp.JsonAsync(both)).GetProperty("providers").EnumerateArray().Select(p => p.GetString()).ToArray();
        bothList.ShouldBe(["google", "facebook"]);
    }

    [Fact]
    public async Task WithNothingConfigured_NoProviderIsListed_AndStartIs404()
    {
        await StartAccountAsync();

        using var providers = await App.GetAsync("/api/v1/auth/providers");
        using var google = await App.GetAsync("/api/v1/auth/external/google/start?lang=en");
        using var facebook = await App.GetAsync("/api/v1/auth/external/facebook/start");

        (await TestApp.JsonAsync(providers)).GetProperty("providers").GetArrayLength().ShouldBe(0);
        await google.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await facebook.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task OnlyGoogleConfigured_ListsGoogle_AndFacebookStartIs404()
    {
        await StartAccountAsync(
            new Dictionary<string, string?> { ["Auth:External:Google:ClientId"] = "id", ["Auth:External:Google:ClientSecret"] = "secret", ["Auth:External:Facebook:ClientId"] = "id-only" });

        using var providers = await App.GetAsync("/api/v1/auth/providers");
        using var facebook = await App.GetAsync("/api/v1/auth/external/facebook/start");

        (await TestApp.JsonAsync(providers)).GetProperty("providers").EnumerateArray().Select(p => p.GetString()).ShouldBe(["google"]);
        facebook.StatusCode.ShouldBe(HttpStatusCode.NotFound, "a provider with only a ClientId is not switched on");
    }

    [Fact]
    public async Task Start_RedirectsTheBrowserToTheProvider_AndAnUnknownProviderIs400()
    {
        await StartExternalAsync();

        using var google = await App.GetAsync("/api/v1/auth/external/google/start?lang=fi&next=%2Ffi%2Ffridge");
        using var facebook = await App.GetAsync("/api/v1/auth/external/facebook/start");
        using var twitter = await App.GetAsync("/api/v1/auth/external/twitter/start");
        using var badLang = await App.GetAsync("/api/v1/auth/external/google/start?lang=de");

        var googleUrl = LocationOf(google);
        googleUrl.Host.ShouldBe("accounts.google.com");
        QueryValue(googleUrl, "client_id").ShouldBe("test-google-id");
        QueryValue(googleUrl, "redirect_uri").ShouldBe("http://localhost/api/v1/auth/external/google/callback");
        googleUrl.Query.ShouldNotContain("test-google-secret");
        LocationOf(facebook).Host.ShouldEndWith("facebook.com");
        await twitter.ShouldBeValidationProblemAsync();
        await badLang.ShouldBeValidationProblemAsync();
    }

    // ---------------------------------------------------------------- a new user

    [Fact]
    public async Task ANewUser_IsSentToSignUp_WithATicket_AndFinishesWithAnConfirmedLinkedAccount()
    {
        await StartExternalAsync();
        _fake.Succeed("google", "g-1001", "newcomer@example.test", "New Comer", lang: "fi", next: "/fi/fridge");

        var redirect = await CompleteAsRedirectAsync();

        redirect.GetLeftPart(UriPartial.Path).ShouldBe($"{PublicWebBase}/fi/signup");
        var ticket = QueryValue(redirect, "ext");
        redirect.AbsoluteUri.ShouldNotContain("newcomer", Case.Insensitive, "the e-mail is inside the encrypted ticket, not in the URL");
        redirect.AbsoluteUri.ShouldNotContain("g-1001");
        _fake.SignOuts.ShouldBe(1, "the external cookie is deleted after it is read");

        using var read = await App.PostAsync("/api/v1/auth/external/ticket", new { ticket });
        read.StatusCode.ShouldBe(HttpStatusCode.OK);
        var prefill = await TestApp.JsonAsync(read);
        prefill.GetProperty("provider").GetString().ShouldBe("google");
        prefill.GetProperty("email").GetString().ShouldBe("newcomer@example.test");
        prefill.GetProperty("displayName").GetString().ShouldBe("New Comer");

        using var registered = await App.PostAsync("/api/v1/auth/register/external", await ExternalBodyAsync(ticket));

        registered.StatusCode.ShouldBe(HttpStatusCode.OK, await registered.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(registered);
        var user = json.GetProperty("user");
        user.GetProperty("email").GetString().ShouldBe("newcomer@example.test");
        user.GetProperty("emailConfirmed").GetBoolean().ShouldBeTrue("the provider verified the e-mail");
        user.GetProperty("externalLogins").EnumerateArray().Select(p => p.GetString()).ShouldBe(["google"]);
        user.GetProperty("hasPassword").GetBoolean().ShouldBeFalse();
        user.GetProperty("roleLevel").GetString().ShouldBe("user");
        user.GetProperty("requestedPlan").GetString().ShouldBe("proYearly");
        user.GetProperty("capabilities").GetProperty("canSubmitRecipes").GetBoolean().ShouldBeTrue("a confirmed e-mail unlocks recipes at once");
        TestApp.RefreshCookieOf(registered).ShouldNotBeNull();
        App.Emails.Sent.ShouldBeEmpty("no confirmation link for a confirmed e-mail");
        var id = user.GetProperty("id").GetGuid();
        (await ConsentsOfAsync(id)).Count.ShouldBe(4);
        var audit = (await App.AuditAsync("user.registered")).ShouldHaveSingleItem();
        JsonDocument.Parse(audit.DetailsJson!).RootElement.GetProperty("provider").GetString().ShouldBe("google");
        audit.DetailsJson!.ShouldNotContain("newcomer");
        var logins = await WithDbAsync(db => db.Set<IdentityUserLogin<Guid>>().Where(l => l.UserId == id).ToListAsync(Token));
        var login = logins.ShouldHaveSingleItem();
        (login.LoginProvider, login.ProviderKey).ShouldBe(("Google", "g-1001"));
    }

    [Fact]
    public async Task AfterSigningUp_TheSameGoogleAccount_SignsStraightIn_ThroughTheRefreshCookie()
    {
        await StartExternalAsync();
        _fake.Succeed("google", "g-2002", "again@example.test", "Again", lang: "en");
        var ticket = QueryValue(await CompleteAsRedirectAsync(), "ext");
        using var registered = await App.PostAsync("/api/v1/auth/register/external", await ExternalBodyAsync(ticket));
        registered.StatusCode.ShouldBe(HttpStatusCode.OK);

        _fake.Succeed("google", "g-2002", "again@example.test", "Again", lang: "en", next: "/en/fridge");
        using var complete = await CompleteAsync();

        var location = LocationOf(complete);
        location.GetLeftPart(UriPartial.Path).ShouldBe($"{PublicWebBase}/en/auth/external/done");
        QueryValue(location, "next").ShouldBe("/en/fridge");
        location.AbsoluteUri.ShouldNotContain("eyJ", Case.Sensitive, "no token in any URL");
        var cookie = TestApp.RefreshCookieOf(complete).ShouldNotBeNull();
        cookie.HttpOnly.ShouldBeTrue();
        using var refreshed = await App.RefreshAsync(cookie.Value);
        refreshed.StatusCode.ShouldBe(HttpStatusCode.OK, await refreshed.Content.ReadAsStringAsync(Token));
        var user = (await TestApp.JsonAsync(refreshed)).GetProperty("user");
        user.GetProperty("email").GetString().ShouldBe("again@example.test");
        (await App.AuditAsync("auth.login")).Last().DetailsJson!.ShouldContain("google");
    }

    [Fact]
    public async Task AFacebookUser_FollowsTheSameFlow()
    {
        await StartExternalAsync();
        _fake.Succeed("facebook", "fb-77", "fb@example.test", "Face Book", lang: "bg");

        var redirect = await CompleteAsRedirectAsync();
        redirect.GetLeftPart(UriPartial.Path).ShouldBe($"{PublicWebBase}/bg/signup");
        using var registered = await App.PostAsync("/api/v1/auth/register/external", await ExternalBodyAsync(QueryValue(redirect, "ext")));

        registered.StatusCode.ShouldBe(HttpStatusCode.OK, await registered.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(registered)).GetProperty("user").GetProperty("externalLogins").EnumerateArray()
            .Select(p => p.GetString()).ShouldBe(["facebook"]);
    }

    [Fact]
    public async Task TheTicket_CannotBeForgedTamperedOrUsedAfterFifteenMinutes()
    {
        await StartExternalAsync();
        _fake.Succeed("google", "g-3003", "ticket@example.test", "Ticket");
        var ticket = QueryValue(await CompleteAsRedirectAsync(), "ext");

        using var forged = await App.PostAsync("/api/v1/auth/external/ticket", new { ticket = "not-a-ticket" });
        using var tampered = await App.PostAsync("/api/v1/auth/external/ticket", new { ticket = ticket[..^3] + (ticket.EndsWith("AAA", StringComparison.Ordinal) ? "BBB" : "AAA") });
        using var registerForged = await App.PostAsync("/api/v1/auth/register/external", await ExternalBodyAsync("not-a-ticket"));
        App.Clock.Advance(TimeSpan.FromMinutes(16));
        using var expired = await App.PostAsync("/api/v1/auth/external/ticket", new { ticket });
        using var registerExpired = await App.PostAsync("/api/v1/auth/register/external", await ExternalBodyAsync(ticket));

        await forged.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
        await tampered.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
        await registerForged.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
        await expired.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
        await registerExpired.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "invalid-token");
        (await WithDbAsync(db => Task.FromResult(db.Users.Count()))).ShouldBe(0);
    }

    [Fact]
    public async Task ATicket_CreatesOneAccount_TheSecondUseIs409EmailTaken()
    {
        await StartExternalAsync();
        _fake.Succeed("google", "g-4004", "once@example.test", "Once");
        var ticket = QueryValue(await CompleteAsRedirectAsync(), "ext");
        using var first = await App.PostAsync("/api/v1/auth/register/external", await ExternalBodyAsync(ticket));

        using var second = await App.PostAsync("/api/v1/auth/register/external", await ExternalBodyAsync(ticket));

        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        // Both the e-mail and the provider login are taken now; either 409 code is right.
        (await second.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString()
            .ShouldBeOneOf("email-taken", "external-login-taken");
        (await WithDbAsync(db => Task.FromResult(db.Users.Count()))).ShouldBe(1);
    }

    [Fact]
    public async Task TheExternalSignUp_NeedsTheConsentsToo_AndTakesNoEmailFromTheBody()
    {
        await StartExternalAsync();
        _fake.Succeed("google", "g-5005", "consent@example.test", "Consent");
        var ticket = QueryValue(await CompleteAsRedirectAsync(), "ext");
        var body = await ExternalBodyAsync(ticket);
        body["consents"] = Consents(privacy: false);

        using var refused = await App.PostAsync("/api/v1/auth/register/external", body);
        var accepted = await ExternalBodyAsync(ticket);
        accepted["email"] = "attacker@example.test";
        using var ok = await App.PostAsync("/api/v1/auth/register/external", accepted);

        (await refused.ShouldBeValidationProblemAsync()).ShouldBe(["consents.privacy"]);
        ok.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await TestApp.JsonAsync(ok)).GetProperty("user").GetProperty("email").GetString().ShouldBe("consent@example.test");
    }

    // The country is required for the external sign-up too (the same rules as the e-mail sign-up).
    [Theory]
    [InlineData(null, true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("B", false)]
    [InlineData("bg\n", false)]
    public async Task TheExternalSignUp_NeedsAValidCountry_Else400_AndTheTicketStaysUsable(string? country, bool omit)
    {
        await StartExternalAsync();
        _fake.Succeed("google", "g-country", "country@example.test", "Country");
        var ticket = QueryValue(await CompleteAsRedirectAsync(), "ext");
        var body = await ExternalBodyAsync(ticket);
        if (omit)
        {
            body.Remove("countryCode");
        }
        else
        {
            body["countryCode"] = country;
        }

        using var refused = await App.PostAsync("/api/v1/auth/register/external", body);
        using var accepted = await App.PostAsync("/api/v1/auth/register/external", await ExternalBodyAsync(ticket));

        (await refused.ShouldBeValidationProblemAsync()).ShouldBe(["countryCode"]);
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync(Token));
        (await WithDbAsync(db => Task.FromResult(db.Users.Count()))).ShouldBe(1);
    }

    // ---------------------------------------------------------------- refusals

    [Fact]
    public async Task ALocalAccountWithTheSameEmail_IsNeverLinked_LoginShowsExternalEmailExists()
    {
        await StartExternalAsync();
        var local = await RegisterAsync();
        _fake.Succeed("google", "g-6006", local.Email.ToUpperInvariant(), "Takeover", lang: "en");

        using var response = await CompleteAsync();

        var location = LocationOf(response);
        location.AbsoluteUri.ShouldBe($"{PublicWebBase}/en/login?error=external-email-exists");
        TestApp.RefreshCookieOf(response).ShouldBeNull();
        var logins = await WithDbAsync(db => db.Set<IdentityUserLogin<Guid>>().CountAsync(Token));
        logins.ShouldBe(0, "no auto-link: that would be an account takeover");
        var refused = (await App.AuditAsync("auth.external-refused")).ShouldHaveSingleItem();
        refused.ActorId.ShouldBe(local.UserId);
        refused.DetailsJson.ShouldNotBeNull().ShouldContain("email-exists");
        refused.DetailsJson.ShouldNotContain(local.Email);
        _fake.SignOuts.ShouldBe(1);
    }

    [Theory]
    [InlineData(Roles.Admin)]
    [InlineData(Roles.SuperAdmin)]
    public async Task AdminAccounts_NeverSignInWithAProvider_ExternalRefused(string role)
    {
        await StartExternalAsync();
        var (id, _, _) = await CreateLinkedUserAsync("Google", "g-7007", role: Roles.Admin);
        if (role == Roles.SuperAdmin)
        {
            await EnsureRolesAsync(Roles.SuperAdmin);
            await using var scope = App.Factory.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            (await users.AddToRoleAsync((await users.FindByIdAsync(id.ToString()))!, Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        }

        _fake.Succeed("google", "g-7007", "admin-attempt@example.test", "Admin");
        using var response = await CompleteAsync();

        LocationOf(response).AbsoluteUri.ShouldBe($"{PublicWebBase}/en/login?error=external-refused");
        TestApp.RefreshCookieOf(response).ShouldBeNull();
        (await App.AuditAsync("auth.external-refused")).ShouldHaveSingleItem().DetailsJson!.ShouldContain("admin");
        (await App.AuditAsync("auth.login")).ShouldBeEmpty();
    }

    [Fact]
    public async Task ADisabledAccount_IsRefused_AThrottledOneIsLockedOut()
    {
        await StartExternalAsync();
        var disabled = await CreateLinkedUserAsync("Google", "g-8008");
        var throttled = await CreateLinkedUserAsync("Google", "g-8009");
        await WithDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.Id == disabled.Id, Token)).LockoutEnd = DateTimeOffset.UtcNow.AddYears(100);
            (await db.Users.SingleAsync(u => u.Id == throttled.Id, Token)).LockoutEnd = DateTimeOffset.UtcNow.AddMinutes(5);
            await db.SaveChangesAsync(Token);
            return 0;
        });

        _fake.Succeed("google", "g-8008", "d@example.test", "D");
        using var disabledResponse = await CompleteAsync();
        _fake.Succeed("google", "g-8009", "t@example.test", "T");
        using var throttledResponse = await CompleteAsync();

        LocationOf(disabledResponse).AbsoluteUri.ShouldBe($"{PublicWebBase}/en/login?error=external-refused");
        LocationOf(throttledResponse).AbsoluteUri.ShouldBe($"{PublicWebBase}/en/login?error=locked-out");
        TestApp.RefreshCookieOf(disabledResponse).ShouldBeNull();
        TestApp.RefreshCookieOf(throttledResponse).ShouldBeNull();
    }

    [Fact]
    public async Task AProviderWithoutAnEmail_IsExternalEmailMissing_AndAFailedRoundTripIsExternalFailed()
    {
        await StartExternalAsync();
        _fake.Succeed("facebook", "fb-no-email", email: null, name: "No Email", lang: "fi");
        using var noEmail = await CompleteAsync();
        _fake.Fail();
        using var failed = await CompleteAsync();
        _fake.Succeed("google", "", "blank@example.test", "Blank key");
        using var noKey = await CompleteAsync();

        LocationOf(noEmail).AbsoluteUri.ShouldBe($"{PublicWebBase}/fi/login?error=external-email-missing");
        LocationOf(failed).AbsoluteUri.ShouldBe($"{PublicWebBase}/bg/login?error=external-failed");
        LocationOf(noKey).AbsoluteUri.ShouldContain("error=external-failed");
    }

    [Fact]
    public async Task ACompleteCall_WithoutARoundTrip_IsJustLoginExternalFailed_NeverA500()
    {
        await StartAccountAsync(); // the real cookie scheme, no cookie

        using var response = await CompleteAsync();

        LocationOf(response).AbsoluteUri.ShouldBe($"{PublicWebBase}/bg/login?error=external-failed");
    }

    // ---------------------------------------------------------------- 2FA, next and language

    [Fact]
    public async Task ALinkedAccount_WithTwoFactor_IsSentToLoginWithAChallenge_NotSignedIn()
    {
        await StartExternalAsync();
        var (id, _, totpKey) = await CreateLinkedUserAsync("Google", "g-9009", twoFactor: true);
        _fake.Succeed("google", "g-9009", "2fa@example.test", "Two Factor", lang: "en", next: "/en/fridge");

        using var response = await CompleteAsync();

        var location = LocationOf(response);
        location.GetLeftPart(UriPartial.Path).ShouldBe($"{PublicWebBase}/en/login");
        QueryValue(location, "next").ShouldBe("/en/fridge");
        TestApp.RefreshCookieOf(response).ShouldBeNull("no session before the code");
        var challenge = QueryValue(location, "challenge");
        using var codeStep = await App.PostAsync("/api/v1/auth/login/2fa", new { challengeToken = challenge, code = Totp.Code(totpKey!) });
        codeStep.StatusCode.ShouldBe(HttpStatusCode.OK, await codeStep.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(codeStep)).GetProperty("user").GetProperty("id").GetGuid().ShouldBe(id);
        TestApp.RefreshCookieOf(codeStep).ShouldNotBeNull();
    }

    [Theory]
    [InlineData("/en/fridge", "/en/fridge")]
    [InlineData("//evil.example/x", null)]
    [InlineData("https://evil.example", null)]
    [InlineData("/\\evil.example", null)]
    public async Task TheNextPath_IsKeptOnlyWhenItIsLocal(string next, string? kept)
    {
        await StartExternalAsync();
        await CreateLinkedUserAsync("Google", "g-next");
        _fake.Succeed("google", "g-next", "next@example.test", "Next", next: next);

        var location = await CompleteAsRedirectAsync();

        if (kept is null)
        {
            location.Query.ShouldBeEmpty();
        }
        else
        {
            QueryValue(location, "next").ShouldBe(kept);
        }
    }

    [Theory]
    [InlineData("bg")]
    [InlineData("en")]
    [InlineData("fi")]
    public async Task TheLanguage_OfTheRoundTrip_PicksThePrefix(string lang)
    {
        await StartExternalAsync();
        _fake.Succeed("google", "g-lang-" + lang, "lang-" + lang + "@example.test", "Lang", lang: lang);

        var location = await CompleteAsRedirectAsync();

        location.AbsoluteUri.ShouldStartWith($"{PublicWebBase}/{lang}/signup?ext=");
    }

    // ---------------------------------------------------------------- accounts without a password

    [Fact]
    public async Task ASocialAccount_HasNoPassword_SoPasswordLoginIsRefused()
    {
        await StartExternalAsync();
        var linked = await CreateLinkedUserAsync("Google", "g-nopw");

        using var login = await App.LoginRawAsync(linked.Email, StrongPassword);

        await login.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "invalid-credentials");
    }

    [Fact]
    public async Task ASocialOnlyAccount_StartsTwoFactorWithoutAPassword_ButOnlyShortlyAfterSigningIn()
    {
        await StartExternalAsync();
        await CreateLinkedUserAsync("Google", "g-reauth");
        _fake.Succeed("google", "g-reauth", "reauth@example.test", "Reauth");
        using var complete = await CompleteAsync();
        LocationOf(complete).AbsoluteUri.ShouldContain("/auth/external/done");
        using var refreshed = await App.RefreshAsync(TestApp.RefreshCookieOf(complete).ShouldNotBeNull().Value);
        var token = (await TestApp.JsonAsync(refreshed)).GetProperty("accessToken").GetString()!;
        (await MeAsync(token)).GetProperty("hasPassword").GetBoolean().ShouldBeFalse();

        App.Clock.Advance(TimeSpan.FromMinutes(5));
        using var fresh = await App.PostAsync("/api/v1/me/2fa/start", new { }, token);
        App.Clock.Advance(TimeSpan.FromMinutes(6)); // 11 minutes after signing in
        using var stale = await App.PostAsync("/api/v1/me/2fa/start", new { }, token);

        fresh.StatusCode.ShouldBe(HttpStatusCode.OK, await fresh.Content.ReadAsStringAsync(Token));
        Str(await TestApp.JsonAsync(fresh), "sharedKey").ShouldNotBeNullOrWhiteSpace();
        var problem = await stale.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "forbidden");
        problem.GetProperty("code").GetString().ShouldBe("reauthentication-required");
    }

    [Fact]
    public async Task ASocialOnlyAccount_CannotDisableTwoFactorWithAPassword()
    {
        await StartExternalAsync();
        var linked = await CreateLinkedUserAsync("Google", "g-nopw2", twoFactor: true);
        _fake.Succeed("google", "g-nopw2", "x@example.test", "X");
        using var complete = await CompleteAsync();
        var challenge = QueryValue(LocationOf(complete), "challenge");
        using var signedIn = await App.PostAsync("/api/v1/auth/login/2fa", new { challengeToken = challenge, code = Totp.Code(linked.TotpKey!) });
        var token = (await TestApp.JsonAsync(signedIn)).GetProperty("accessToken").GetString()!;

        using var byPassword = await App.PostAsync("/api/v1/me/2fa/disable", new { password = StrongPassword }, token);
        using var byCode = await App.PostAsync("/api/v1/me/2fa/disable", new { code = Totp.Code(linked.TotpKey!, 1) }, token);

        (await byPassword.ShouldBeValidationProblemAsync()).ShouldBe(["code"]);
        byCode.StatusCode.ShouldBe(HttpStatusCode.OK, await byCode.Content.ReadAsStringAsync(Token));
    }

    // ---------------------------------------------------------------- the launch switch

    [Fact]
    public async Task BeforeLaunch_ProviderSignIn_Works_ButFinishingTheSignUpIs403Prelaunch()
    {
        await StartExternalAsync(new Dictionary<string, string?> { ["Launch:Public"] = "false" });
        _fake.Succeed("google", "g-pre", "pre@example.test", "Pre");

        var redirect = await CompleteAsRedirectAsync();
        using var register = await App.PostAsync("/api/v1/auth/register/external", await ExternalBodyAsync(QueryValue(redirect, "ext")));

        redirect.AbsoluteUri.ShouldContain("/signup?ext=");
        await register.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "prelaunch");
        (await WithDbAsync(db => Task.FromResult(db.Users.Count()))).ShouldBe(0);
    }
}

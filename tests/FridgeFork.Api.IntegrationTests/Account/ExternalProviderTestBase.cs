using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Infrastructure.Auth.External;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>What the fake provider answers (the <c>ff-fake-external</c> cookie).</summary>
public sealed record FakeAnswer(string Sub, string? Email, string? Name = "Fake Person", bool? EmailVerified = true, string Outcome = "success")
{
    public string CookieValue() => Uri.EscapeDataString(JsonSerializer.Serialize(
        new { outcome = Outcome, sub = Sub, email = Email, emailVerified = EmailVerified, name = Name }));
}

/// <summary>A session of an account without a password, opened through the fake provider.</summary>
public sealed record ProviderAccount(Guid Id, string Email, string Sub, string AccessToken, string RefreshToken);

/// <summary>The end of a browser round-trip: where it landed and whether any response on the way set a refresh cookie.</summary>
public sealed record RoundTrip(Uri Location, bool SetRefreshCookie, string? RefreshToken);

/// <summary>
/// The navigations of one browser: a cookie jar by hand (the client's own is off) that honours a cookie's path and its
/// deletion. Redirects are followed one at a time.
/// </summary>
public sealed class ProviderBrowser(TestApp app)
{
    public const string LinkCookie = "__Secure-ff-external-link";

    private readonly Dictionary<string, (string Value, string Path)> _cookies = new(StringComparer.Ordinal);

    public bool SawRefreshCookie { get; private set; }

    public string? RefreshToken { get; private set; }

    public bool Has(string name) => _cookies.ContainsKey(name);

    public string? Value(string name) => _cookies.TryGetValue(name, out var c) ? c.Value : null;

    public void Set(string name, string value, string path = "/") => _cookies[name] = (value, path);

    public void Remember(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var headers))
        {
            return;
        }

        foreach (var cookie in headers.Select(SetCookie.Parse))
        {
            if (cookie.Name == TestApp.RefreshCookieName && cookie.Value.Length > 0)
            {
                SawRefreshCookie = true;
                RefreshToken = cookie.Value;
            }

            if (cookie.Value.Length == 0 || cookie.Expires < DateTimeOffset.UtcNow.AddDays(-1))
            {
                _cookies.Remove(cookie.Name);
            }
            else
            {
                _cookies[cookie.Name] = (cookie.Value, cookie.Path ?? "/");
            }
        }
    }

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, HttpContent? content = null, string? origin = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        var path = url.Split('?')[0];
        var cookies = _cookies.Where(c => path.StartsWith(c.Value.Path, StringComparison.Ordinal)).Select(c => $"{c.Key}={c.Value.Value}").ToArray();
        if (cookies.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
        }

        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        var response = await app.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Remember(response);
        return response;
    }

    /// <summary>GETs <paramref name="url"/> and returns where it redirects to (asserts 302).</summary>
    public async Task<Uri> FollowAsync(string url)
    {
        using var response = await SendAsync(HttpMethod.Get, url);
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect, $"{url}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        return response.Headers.Location.ShouldNotBeNull();
    }
}

/// <summary>
/// The API with <c>Auth:External:Fake</c>: the production handlers, state, correlation cookie, callback and complete
/// endpoint, with a provider that answers from a test cookie.
/// </summary>
public abstract class ExternalProviderTestBase(SqlServerFixture database) : AccountTestBase(database)
{
    protected const string Start = "/api/v1/auth/external";
    protected const string Logins = "/api/v1/me/logins";
    protected const string FakeCookie = "ff-fake-external";

    public static readonly TheoryData<string> AllProviders = new("google", "facebook", "apple");

    protected Task StartFakeAsync() =>
        StartAccountAsync(new Dictionary<string, string?> { ["Auth:External:Fake"] = "true" });

    protected FakeExternalTokenRevocation Revocation => App.Factory.Services.GetRequiredService<FakeExternalTokenRevocation>();

    protected ProviderBrowser NewBrowser() => new(App);

    protected static string Scheme(string provider) => provider switch { "google" => "Google", "facebook" => "Facebook", _ => "Apple" };

    protected static string NewSub() => "sub-" + Guid.NewGuid().ToString("N");

    protected static string Query(Uri uri, string name) =>
        uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).Where(p => p[0] == name).Select(p => Uri.UnescapeDataString(p[1])).Single();

    // ---------------------------------------------------------------- the round-trip

    /// <summary>From the provider's "page" (the callback) on: Apple posts a form from its own site, the others redirect.</summary>
    protected static async Task<Uri> AnswerAsync(ProviderBrowser browser, Uri callback, FakeAnswer answer)
    {
        browser.Set(FakeCookie, answer.CookieValue());
        var target = callback.OriginalString;
        if (!target.StartsWith(Start + "/apple/", StringComparison.Ordinal))
        {
            return await browser.FollowAsync(target);
        }

        var parts = target.Split("?state=", 2);
        using var form = new FormUrlEncodedContent([new KeyValuePair<string, string>("state", Uri.UnescapeDataString(parts[1]))]);
        using var response = await browser.SendAsync(HttpMethod.Post, parts[0], form, origin: "https://appleid.apple.com");
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect, await response.Content.ReadAsStringAsync(Token));
        return response.Headers.Location.ShouldNotBeNull();
    }

    /// <summary>A whole sign-in round-trip from the start link to the web app.</summary>
    protected async Task<RoundTrip> SignInAsync(string provider, FakeAnswer answer, string lang = "en", ProviderBrowser? browser = null)
    {
        browser ??= NewBrowser();
        var callback = await browser.FollowAsync($"{Start}/{provider}/start?lang={lang}");
        var next = await AnswerAsync(browser, callback, answer);
        if (next.OriginalString.EndsWith("/auth/external/complete", StringComparison.Ordinal))
        {
            next = await browser.FollowAsync(next.OriginalString);
        }

        return new RoundTrip(next, browser.SawRefreshCookie, browser.RefreshToken);
    }

    /// <summary>Signs a new account up through the fake provider and returns its session.</summary>
    protected async Task<ProviderAccount> SignUpAsync(string provider, string? email = null)
    {
        email ??= NewEmail(provider);
        var sub = NewSub();
        var trip = await SignInAsync(provider, new FakeAnswer(sub, email));
        trip.Location.GetLeftPart(UriPartial.Path).ShouldBe($"{PublicWebBase}/en/signup");
        var body = RegisterBody(email);
        body.Remove("email");
        body.Remove("password");
        body["ticket"] = Query(trip.Location, "ext");

        using var registered = await App.PostAsync("/api/v1/auth/register/external", body);

        registered.StatusCode.ShouldBe(HttpStatusCode.OK, await registered.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(registered);
        return new ProviderAccount(
            json.GetProperty("user").GetProperty("id").GetGuid(),
            email,
            sub,
            json.GetProperty("accessToken").GetString()!,
            TestApp.RefreshCookieOf(registered).ShouldNotBeNull().Value);
    }

    // ---------------------------------------------------------------- connecting

    /// <summary>A password account whose e-mail is confirmed: only such an account may connect a provider.</summary>
    protected async Task<RegisteredUser> RegisterConfirmedAsync()
    {
        var user = await RegisterAsync();
        var (id, token) = ConfirmationLinkOf(user.Email);
        using var confirmed = await ConfirmAsync(id, token);
        confirmed.IsSuccessStatusCode.ShouldBeTrue(await confirmed.Content.ReadAsStringAsync(Token));
        return user;
    }

    /// <summary>POST /me/logins/{provider}/link as the browser does, so the link cookie lands in its jar.</summary>
    protected async Task<HttpResponseMessage> PostLinkAsync(ProviderBrowser browser, string provider, string accessToken, string? password = StrongPassword, string lang = "en")
    {
        var response = await App.PostAsync($"{Logins}/{provider}/link", new { password, lang }, accessToken);
        browser.Remember(response);
        return response;
    }

    /// <summary>Asks to connect (asserts 200) and returns the start address.</summary>
    protected async Task<string> AskToLinkAsync(ProviderBrowser browser, string provider, string accessToken, string? password = StrongPassword)
    {
        using var response = await PostLinkAsync(browser, provider, accessToken, password);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return (await TestApp.JsonAsync(response)).GetProperty("startUrl").GetString()!;
    }

    /// <summary>Asks, goes to the provider and answers; returns the address of <c>/complete</c>, not yet visited.</summary>
    protected async Task<string> LinkUpToCompleteAsync(ProviderBrowser browser, string provider, string accessToken, FakeAnswer answer, string? password = StrongPassword)
    {
        var startUrl = await AskToLinkAsync(browser, provider, accessToken, password);
        var callback = await browser.FollowAsync(startUrl);
        return (await AnswerAsync(browser, callback, answer)).OriginalString;
    }

    protected async Task<Uri> LinkAsync(ProviderBrowser browser, string provider, string accessToken, FakeAnswer answer, string? password = StrongPassword) =>
        await browser.FollowAsync(await LinkUpToCompleteAsync(browser, provider, accessToken, answer, password));

    protected static string AccountPage(string result, string lang = "en") => $"{PublicWebBase}/{lang}/account?tab=security&{result}";

    protected Task<HttpResponseMessage> UnlinkAsync(string provider, string accessToken, string? password = null) =>
        App.SendAsync(HttpMethod.Delete, $"{Logins}/{provider}", new { password }, accessToken);

    protected async Task<JsonElement> LoginsAsync(string accessToken)
    {
        using var response = await App.GetAsync(Logins, accessToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        return await TestApp.JsonAsync(response);
    }

    protected static (bool Linked, bool CanLink, bool CanUnlink) Method(JsonElement logins, string provider)
    {
        var method = logins.GetProperty("methods").EnumerateArray().Single(m => m.GetProperty("provider").GetString() == provider);
        return (method.GetProperty("linked").GetBoolean(), method.GetProperty("canLink").GetBoolean(), method.GetProperty("canUnlink").GetBoolean());
    }

    // ---------------------------------------------------------------- the database

    protected Task<List<IdentityUserLogin<Guid>>> StoredLoginsAsync(Guid? userId = null) =>
        WithDbAsync(db => db.Set<IdentityUserLogin<Guid>>().AsNoTracking().Where(l => userId == null || l.UserId == userId).ToListAsync(Token));

    protected async Task AddLoginAsync(Guid userId, string provider, string sub)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(userId.ToString())).ShouldNotBeNull();
        (await users.AddLoginAsync(user, new UserLoginInfo(Scheme(provider), sub, Scheme(provider)))).Succeeded.ShouldBeTrue();
    }

    /// <summary>The stored (encrypted) Apple refresh token row, or null.</summary>
    protected Task<string?> StoredTokenValueAsync(Guid userId) =>
        WithDbAsync(db => db.UserTokens.AsNoTracking()
            .Where(t => t.UserId == userId && t.LoginProvider == "Apple" && t.Name == "refresh_token")
            .Select(t => t.Value)
            .SingleOrDefaultAsync(Token));

    protected async Task<string> ReadTokenAsync(Guid userId)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var tokens = await scope.ServiceProvider.GetRequiredService<IExternalRefreshTokens>().ListAsync(userId, Token);
        return tokens.ShouldHaveSingleItem().Token;
    }
}

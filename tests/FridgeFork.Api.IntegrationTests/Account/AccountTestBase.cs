using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace FridgeFork.Api.IntegrationTests.Account;

/// <summary>A user created through <c>POST /auth/register</c>: the session it returned and the body's values.</summary>
public sealed record RegisteredUser(string Email, string Password, string AccessToken, string RefreshToken, Guid UserId, JsonElement User);

/// <summary>
/// Shared set-up of the self-service account tests: the API over a reset database with a web base URL (links in e-mail),
/// a private image-store folder per test (deleted afterwards), and helpers for sign-up, sessions, uploads and e-mail links.
/// </summary>
public abstract partial class AccountTestBase(SqlServerFixture database) : DatabaseTest(database)
{
    public const string PublicWebBase = "https://fridgefork.test";
    public const string StrongPassword = "Correct-Horse-9!";
    public const string CurrentLegalVersion = FridgeFork.Application.Users.LegalDocuments.CurrentVersion;

    protected static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly string _storageRoot = Path.Combine(Path.GetTempPath(), "ff-tests-" + Guid.NewGuid().ToString("N"));

    /// <summary>The folder of the file-system image store of this test.</summary>
    protected string StorageRoot => _storageRoot;

    protected async Task StartAccountAsync(
        IReadOnlyDictionary<string, string?>? extra = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["App:PublicWebBaseUrl"] = PublicWebBase,
            ["Storage:RootDirectory"] = _storageRoot,
        };
        foreach (var (key, value) in extra ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        await StartAsync(settings: settings, configureServices: configureServices);
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (Directory.Exists(_storageRoot))
        {
            Directory.Delete(_storageRoot, recursive: true);
        }
    }

    /// <summary>The image files in the store (relative paths), oldest folder first.</summary>
    protected string[] StoredFiles() =>
        Directory.Exists(_storageRoot)
            ? [.. Directory.GetFiles(_storageRoot, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(_storageRoot, f).Replace('\\', '/'))]
            : [];

    // ---------------------------------------------------------------- sign-up

    /// <summary>A valid <c>POST /auth/register</c> body; change entries to make it invalid.</summary>
    protected static Dictionary<string, object?> RegisterBody(string email, string password = StrongPassword, string language = "en") => new()
    {
        ["email"] = email,
        ["password"] = password,
        ["displayName"] = "Sign Up Tester",
        ["phone"] = "+359 (88) 123-4567",
        ["addressLine"] = null,
        ["city"] = "Sofia",
        ["postCode"] = null,
        ["countryCode"] = "bg",
        ["avatarPresetId"] = "tomato",
        ["plan"] = "proYearly",
        ["consents"] = Consents(),
        ["language"] = language,
        ["turnstileToken"] = TestApp.TurnstileToken,
    };

    protected static Dictionary<string, object?> Consents(bool terms = true, bool conduct = true, bool contentLicence = true, bool privacy = true, string version = CurrentLegalVersion) => new()
    {
        ["terms"] = terms,
        ["conduct"] = conduct,
        ["contentLicence"] = contentLicence,
        ["privacy"] = privacy,
        ["version"] = version,
    };

    protected static string NewEmail(string prefix = "signup") => $"{prefix}-{Guid.NewGuid():N}@example.test";

    protected Task<HttpResponseMessage> PostRegisterAsync(Dictionary<string, object?> body) =>
        App.PostAsync("/api/v1/auth/register", body);

    /// <summary>Signs a new account up (asserts 200 and the refresh cookie) and returns its session.</summary>
    protected async Task<RegisteredUser> RegisterAsync(string? email = null, Action<Dictionary<string, object?>>? change = null, string language = "en")
    {
        email ??= NewEmail();
        var body = RegisterBody(email, language: language);
        change?.Invoke(body);
        using var response = await PostRegisterAsync(body);
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        var json = JsonDocument.Parse(text).RootElement.Clone();
        var cookie = TestApp.RefreshCookieOf(response).ShouldNotBeNull();
        var user = json.GetProperty("user");
        return new RegisteredUser(
            email,
            (string)body["password"]!,
            json.GetProperty("accessToken").GetString()!,
            cookie.Value,
            user.GetProperty("id").GetGuid(),
            user);
    }

    protected async Task<JsonElement> MeAsync(string accessToken)
    {
        using var response = await App.GetAsync("/api/v1/me", accessToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    /// <summary>Signs a registered account in again with the password (a second session); asserts a plain sign-in.</summary>
    protected async Task<ApiSession> LoginAgainAsync(RegisteredUser user)
    {
        using var response = await App.LoginRawAsync(user.Email, user.Password);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("status").GetString().ShouldBe("signedIn");
        return new ApiSession(
            json.GetProperty("session").GetProperty("accessToken").GetString()!,
            TestApp.RefreshCookieOf(response).ShouldNotBeNull().Value,
            user.UserId);
    }

    protected Task<HttpResponseMessage> PutAsync(string path, object body, string? bearer) =>
        App.SendAsync(HttpMethod.Put, path, body, bearer);

    protected Task<HttpResponseMessage> DeleteAsync(string path, string? bearer) =>
        App.SendAsync(HttpMethod.Delete, path, bearer: bearer);

    // ---------------------------------------------------------------- the confirmation e-mail

    [GeneratedRegex(@"confirm-email\?uid=(?<uid>[0-9a-fA-F-]{36})&token=(?<token>[^\s]+)")]
    private static partial Regex ConfirmationLink();

    /// <summary>The newest confirmation message sent to <paramref name="email"/>.</summary>
    protected EmailMessage ConfirmationMailTo(string email) =>
        App.Emails.Sent.Last(m => string.Equals(m.To, email, StringComparison.OrdinalIgnoreCase) && m.TextBody.Contains("confirm-email", StringComparison.Ordinal));

    /// <summary>The user id and the (URL-decoded) token in the newest confirmation message to <paramref name="email"/>.</summary>
    protected (Guid UserId, string Token) ConfirmationLinkOf(string email)
    {
        var match = ConfirmationLink().Match(ConfirmationMailTo(email).TextBody);
        match.Success.ShouldBeTrue("the confirmation e-mail holds a confirm-email link");
        return (Guid.Parse(match.Groups["uid"].Value), Uri.UnescapeDataString(match.Groups["token"].Value));
    }

    protected Task<HttpResponseMessage> ConfirmAsync(Guid userId, string token) =>
        App.PostAsync("/api/v1/auth/email/confirm", new { userId, token });

    // ---------------------------------------------------------------- uploads

    protected static byte[] PngBytes(int width = 64, int height = 64)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.OrangeRed);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    protected async Task<HttpResponseMessage> UploadAvatarAsync(string? bearer, byte[] bytes, string fileName = "photo.png", string contentType = "image/png", string field = "file")
    {
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        content.Add(file, field, fileName);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/me/avatar") { Content = content };
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return await App.Client.SendAsync(request, Token);
    }

    // ---------------------------------------------------------------- roles and database

    protected async Task EnsureRolesAsync(params string[] names)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        foreach (var name in names)
        {
            if (!await roles.RoleExistsAsync(name))
            {
                (await roles.CreateAsync(new IdentityRole<Guid>(name) { Id = Guid.NewGuid() })).Succeeded.ShouldBeTrue();
            }
        }
    }

    /// <summary>An Admin who also holds the SuperAdmin role (2FA enrolled).</summary>
    protected async Task<TestUser> CreateSuperAdminAsync()
    {
        var superAdmin = await App.CreateUserAsync(Roles.Admin);
        await EnsureRolesAsync(Roles.SuperAdmin, Roles.User, Roles.Pro);
        await using var scope = App.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        (await users.AddToRoleAsync(
            (await users.FindByIdAsync(superAdmin.Id.ToString())).ShouldNotBeNull(),
            Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        return superAdmin;
    }

    protected async Task<T> WithDbAsync<T>(Func<FridgeForkDbContext, Task<T>> work)
    {
        await using var db = Database.CreateDbContext();
        return await work(db);
    }

    protected Task<List<UserConsent>> ConsentsOfAsync(Guid userId) =>
        WithDbAsync(db => db.UserConsents.AsNoTracking().Where(c => c.UserId == userId).OrderBy(c => c.Kind).ToListAsync(Token));

    protected Task<ApplicationUser> StoredUserAsync(Guid userId) =>
        WithDbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == userId, Token));

    protected static string Str(JsonElement element, string name) => element.GetProperty(name).GetString()!;
}

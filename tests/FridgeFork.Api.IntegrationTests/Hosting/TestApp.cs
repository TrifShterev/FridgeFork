using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Users;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary>An account created for a test.</summary>
/// <param name="Id">User id.</param>
/// <param name="Email">Unique e-mail.</param>
/// <param name="Password">Plain password (a test value).</param>
/// <param name="Role">"User" or "Admin".</param>
/// <param name="TotpKey">The Base32 authenticator key when 2FA is enrolled, else null.</param>
public sealed record TestUser(Guid Id, string Email, string Password, string Role, string? TotpKey);

/// <summary>A signed-in session: the access token, and the raw refresh cookie value the response set.</summary>
public sealed record ApiSession(string AccessToken, string RefreshToken, Guid UserId);

/// <summary>A parsed <c>Set-Cookie</c> header.</summary>
public sealed record SetCookie(string Name, string Value, bool HttpOnly, bool Secure, string? SameSite, string? Path, DateTimeOffset? Expires)
{
    public static SetCookie Parse(string header)
    {
        var parts = header.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var first = parts[0].Split('=', 2);
        string? Attribute(string name) => parts.Skip(1)
            .Select(p => p.Split('=', 2))
            .FirstOrDefault(p => string.Equals(p[0], name, StringComparison.OrdinalIgnoreCase)) is { } pair
            ? (pair.Length > 1 ? pair[1] : string.Empty)
            : null;

        return new SetCookie(
            first[0],
            first.Length > 1 ? first[1] : string.Empty,
            Attribute("httponly") is not null,
            Attribute("secure") is not null,
            Attribute("samesite"),
            Attribute("path"),
            DateTimeOffset.TryParse(Attribute("expires"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var expires) ? expires : null);
    }
}

/// <summary>
/// One running API over a freshly reset database, plus the helpers the auth and admin tests share: JSON requests with
/// a bearer token, refresh cookie and Origin set by hand (the cookie is Secure and path-scoped, so the client's
/// cookie jar is off), user creation through Identity, sign-in flows and audit lookups.
/// </summary>
public sealed class TestApp : IAsyncDisposable
{
    public const string RefreshCookieName = "__Secure-ff-refresh";
    public const string DefaultPassword = "Correct-Horse-9!";
    public const string TurnstileToken = "test-turnstile-token";

    private int _users;

    private TestApp(SqlServerFixture database, DbApiFactory factory)
    {
        Database = database;
        Factory = factory;
        Client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
    }

    public SqlServerFixture Database { get; }

    public DbApiFactory Factory { get; }

    public HttpClient Client { get; }

    public MutableTimeProvider Clock => Factory.Clock;

    /// <summary>The mail the API sent (in memory).</summary>
    public CapturingEmailSender Emails => Factory.Services.GetRequiredService<CapturingEmailSender>();

    /// <summary>Resets the database, runs <paramref name="seed"/> (before the host starts, so the catalogue index loads it), starts the API.</summary>
    public static async Task<TestApp> StartAsync(
        SqlServerFixture database,
        Func<FridgeForkDbContext, Task>? seed = null,
        IReadOnlyDictionary<string, string?>? settings = null,
        Action<Microsoft.Extensions.DependencyInjection.IServiceCollection>? configureServices = null)
    {
        var token = TestContext.Current.CancellationToken;
        await database.ResetAsync(token);
        if (seed is not null)
        {
            await using var db = database.CreateDbContext();
            await seed(db);
        }

        var app = new TestApp(database, new DbApiFactory(database, settings, configureServices));
        HostLeakProbe.Track(app.Factory);
        await app.WaitUntilReadyAsync();
        return app;
    }

    private async Task WaitUntilReadyAsync()
    {
        var token = TestContext.Current.CancellationToken;
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            using var response = await Client.GetAsync("/health/ready", token);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                return;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The catalogue index did not load within 60 seconds.");
            }

            await Task.Delay(100, token);
        }
    }

    // ---------------------------------------------------------------- requests

    public async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        object? body = null,
        string? bearer = null,
        string? refreshCookie = null,
        string? origin = null,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        if (refreshCookie is not null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", $"{RefreshCookieName}={refreshCookie}");
        }

        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        return await Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public Task<HttpResponseMessage> GetAsync(string path, string? bearer = null, IReadOnlyDictionary<string, string>? headers = null) =>
        SendAsync(HttpMethod.Get, path, bearer: bearer, headers: headers);

    public Task<HttpResponseMessage> PostAsync(string path, object? body = null, string? bearer = null) =>
        SendAsync(HttpMethod.Post, path, body ?? new { }, bearer);

    /// <summary>POST /auth/refresh as the browser does: the cookie and the web app's Origin.</summary>
    public Task<HttpResponseMessage> RefreshAsync(string? cookie, string? origin = DbApiFactory.WebOrigin) =>
        SendAsync(HttpMethod.Post, "/api/v1/auth/refresh", refreshCookie: cookie, origin: origin);

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    public static SetCookie? RefreshCookieOf(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var values))
        {
            return null;
        }

        return values.Select(SetCookie.Parse).FirstOrDefault(c => c.Name == RefreshCookieName);
    }

    // ---------------------------------------------------------------- users and sign-in

    /// <summary>
    /// Creates an account through Identity. An admin gets a confirmed authenticator (2FA on) unless <paramref name="enrolled"/> is false.
    /// By default the account has accepted the four current legal documents (sign-up writes the same rows), so it is up to date
    /// (<c>pendingLegal</c> null). With <paramref name="consented"/> false it has no consent rows at all, like an account an admin
    /// or the importer created: every document is pending and every <c>/me</c> or <c>/admin</c> write answers 403.
    /// </summary>
    public async Task<TestUser> CreateUserAsync(string role = Roles.User, bool enrolled = true, string? password = null, bool consented = true)
    {
        password ??= DefaultPassword;
        var email = $"{role.ToLowerInvariant()}{Interlocked.Increment(ref _users)}-{Guid.NewGuid():N}@example.test";

        await using var scope = Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();

        if (!await roles.RoleExistsAsync(role))
        {
            Check(await roles.CreateAsync(new IdentityRole<Guid>(role)));
        }

        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            DisplayName = role + " Tester",
            CreatedAt = DateTime.UtcNow,
        };
        Check(await users.CreateAsync(user, password));
        Check(await users.AddToRoleAsync(user, role));

        string? key = null;
        if (role == Roles.Admin && enrolled)
        {
            Check(await users.ResetAuthenticatorKeyAsync(user));
            key = await users.GetAuthenticatorKeyAsync(user);
            Check(await users.SetTwoFactorEnabledAsync(user, true));
        }

        if (consented)
        {
            var db = scope.ServiceProvider.GetRequiredService<FridgeForkDbContext>();
            AddConsents(db, user.Id, LegalDocuments.CurrentVersion, LegalDocuments.AllConsents, DateTime.UtcNow);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        return new TestUser(user.Id, email, password, role, key);
    }

    /// <summary>
    /// Inserts an organization (company) straight into the database. The registry id defaults to a unique one; its normalized
    /// form is computed with the same helper the API uses. A deactivated one gets <c>DeactivatedAt</c> = now.
    /// </summary>
    public async Task<Guid> CreateOrganizationAsync(string? name = null, string? registryId = null, bool active = true)
    {
        registryId ??= "T-" + Guid.NewGuid().ToString("N")[..12];
        var now = DateTime.UtcNow;
        var organization = new Domain.Organizations.Organization
        {
            Id = Guid.NewGuid(),
            Name = name ?? "Test Company",
            RegistryId = registryId,
            NormalizedRegistryId = Application.Abstractions.Companies.OrganizationRegistryId.Normalize(registryId),
            CreatedAt = now,
            UpdatedAt = now,
            DeactivatedAt = active ? null : now,
        };
        await using var db = Database.CreateDbContext();
        db.Organizations.Add(organization);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return organization.Id;
    }

    /// <summary>
    /// A company admin of <paramref name="organizationId"/>: the stored roles of <paramref name="level"/> (Premium by default) plus
    /// <c>CompanyAdmin</c>, the organization set, no 2FA, current legal documents accepted.
    /// </summary>
    public Task<TestUser> CreateCompanyAdminAsync(Guid organizationId, RoleLevel level = RoleLevel.Premium, int? companyUserLimit = DefaultCompanyUserLimit) =>
        CreateOrganizationAccountAsync(organizationId, level, companyAdmin: true, companyUserLimit);

    /// <summary>The seat limit test company admins get unless a test says otherwise: roomy, so only the limit tests ever hit it.</summary>
    public const int DefaultCompanyUserLimit = 1000;

    /// <summary>An ordinary member of <paramref name="organizationId"/> at <paramref name="level"/> (no 2FA, consents accepted).</summary>
    public Task<TestUser> CreateOrganizationMemberAsync(Guid organizationId, RoleLevel level = RoleLevel.User) =>
        CreateOrganizationAccountAsync(organizationId, level, companyAdmin: false);

    private async Task<TestUser> CreateOrganizationAccountAsync(Guid organizationId, RoleLevel level, bool companyAdmin, int? companyUserLimit = null)
    {
        var stored = Roles.StoredRolesFor(level);
        var user = await CreateUserAsync(stored[0], enrolled: false);
        await using var scope = Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var entity = await users.FindByIdAsync(user.Id.ToString()) ?? throw new InvalidOperationException("The account was not found.");
        foreach (var role in stored.Skip(1).Concat(companyAdmin ? [Roles.CompanyAdmin] : []))
        {
            if (!await roles.RoleExistsAsync(role))
            {
                Check(await roles.CreateAsync(new IdentityRole<Guid>(role)));
            }

            Check(await users.AddToRoleAsync(entity, role));
        }

        entity.OrganizationId = organizationId;
        entity.CompanyUserLimit = companyAdmin ? companyUserLimit : null;
        Check(await users.UpdateAsync(entity));
        return user;
    }

    /// <summary>
    /// Records consent rows for an existing account: by default all four documents at <see cref="LegalDocuments.CurrentVersion"/>
    /// (what sign-up writes). Use another <paramref name="version"/> or fewer <paramref name="kinds"/> to put the account in a
    /// given legal state.
    /// </summary>
    public async Task RecordConsentsAsync(
        Guid userId,
        string? version = null,
        IEnumerable<ConsentKind>? kinds = null,
        DateTime? acceptedAtUtc = null)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FridgeForkDbContext>();
        AddConsents(db, userId, version ?? LegalDocuments.CurrentVersion, kinds ?? LegalDocuments.AllConsents, acceptedAtUtc ?? DateTime.UtcNow);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>The consent rows of an account, as the API reads them (no grouping: every row).</summary>
    public async Task<List<UserConsent>> ConsentRowsAsync(Guid userId)
    {
        await using var db = Database.CreateDbContext();
        return await db.UserConsents.AsNoTracking().Where(c => c.UserId == userId).ToListAsync(TestContext.Current.CancellationToken);
    }

    private static void AddConsents(FridgeForkDbContext db, Guid userId, string version, IEnumerable<ConsentKind> kinds, DateTime acceptedAtUtc)
    {
        foreach (var kind in kinds)
        {
            db.UserConsents.Add(new UserConsent
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Kind = kind,
                DocumentVersion = version,
                AcceptedAt = acceptedAtUtc,
            });
        }
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException("Identity: " + string.Join(", ", result.Errors.Select(e => e.Code + " " + e.Description)));
        }
    }

    /// <summary>POST /auth/login.</summary>
    public Task<HttpResponseMessage> LoginRawAsync(string email, string password) =>
        PostAsync("/api/v1/auth/login", new { email, password, turnstileToken = TurnstileToken });

    /// <summary>Signs a user without 2FA in and returns the session (asserts <c>signedIn</c> and the cookie).</summary>
    public async Task<ApiSession> LoginAsync(TestUser user)
    {
        using var response = await LoginRawAsync(user.Email, user.Password);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var json = await JsonAsync(response);
        json.GetProperty("status").GetString().ShouldBe("signedIn");
        var cookie = RefreshCookieOf(response).ShouldNotBeNull();
        return new ApiSession(json.GetProperty("session").GetProperty("accessToken").GetString()!, cookie.Value, user.Id);
    }

    /// <summary>Password step of an admin sign-in; returns the challenge token (asserts <c>twoFactorRequired</c>).</summary>
    public async Task<string> StartAdminLoginAsync(TestUser admin)
    {
        using var response = await LoginRawAsync(admin.Email, admin.Password);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await JsonAsync(response);
        json.GetProperty("status").GetString().ShouldBe("twoFactorRequired");
        return json.GetProperty("challenge").GetProperty("token").GetString()!;
    }

    /// <summary>A complete admin sign-in with the authenticator code of step <paramref name="codeOffset"/> (-1, 0 or 1).</summary>
    public async Task<ApiSession> LoginAdminAsync(TestUser admin, int codeOffset = 0)
    {
        var challenge = await StartAdminLoginAsync(admin);
        using var response = await PostAsync("/api/v1/auth/login/2fa", new { challengeToken = challenge, code = Totp.Code(admin.TotpKey!, codeOffset) });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var json = await JsonAsync(response);
        var cookie = RefreshCookieOf(response).ShouldNotBeNull();
        return new ApiSession(json.GetProperty("accessToken").GetString()!, cookie.Value, admin.Id);
    }

    // ---------------------------------------------------------------- audit

    /// <summary>The audit rows (oldest first), optionally of one action.</summary>
    public async Task<List<AuditLog>> AuditAsync(string? action = null)
    {
        await using var db = Database.CreateDbContext();
        var query = db.AuditLogs.AsNoTracking();
        if (action is not null)
        {
            query = query.Where(a => a.Action == action);
        }

        return await query.OrderBy(a => a.Id).ToListAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Factory.DisposeAsync();
    }
}

using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// The access-control matrix of the new route groups, one row per endpoint and one column per role: <c>/company/*</c> is for a
/// company admin only (a guest gets 401; User, Pro, Premium, Admin and even SuperAdmin get 403: the role is outside the
/// ladder), and <c>/admin/organizations/*</c> is for the SuperAdmin only (a company admin gets 403 on every row, so a company
/// admin never passes an Admin policy). The legal gate must also cover the company writes.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class CompanyAccessControlTests(SqlServerFixture database) : CompanyApiTestBase(database)
{
    private static readonly Guid Some = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid Other = Guid.Parse("66666666-7777-8888-9999-000000000000");

    private sealed record Endpoint(string Method, string Path, object? Body = null)
    {
        public override string ToString() => $"{Method} {Path}";
    }

    private static readonly object Plan = new { plan = "pro" };
    private static readonly object Note = new { note = "x" };
    private static readonly object FridgeItems = new { items = new[] { new { productId = Some } } };
    private static readonly object ListBody = new { fridgeId = Some, customMenuIds = new[] { Other }, savedMenuIds = Array.Empty<Guid>() };
    private static readonly object OrgBody = new { name = "Co", registryId = "X-1", countryCode = (string?)null };

    /// <summary>Every company route (<c>/api/v1/company/*</c>), with a body that would be valid.</summary>
    private static readonly Endpoint[] CompanyEndpoints =
    [
        new("GET", "/api/v1/company"),
        new("GET", "/api/v1/company/users"),
        new("GET", $"/api/v1/company/users/{Some}"),
        new("POST", "/api/v1/company/users", new { email = "a@example.test", displayName = "A", plan = "pro", password = "Long-Enough-Passw0rd!" }),
        new("PUT", $"/api/v1/company/users/{Some}/plan", Plan),
        new("DELETE", $"/api/v1/company/users/{Some}"),
        new("GET", $"/api/v1/company/users/{Some}/fridges"),
        new("GET", $"/api/v1/company/users/{Some}/fridges/{Other}"),
        new("POST", $"/api/v1/company/users/{Some}/fridges/{Other}/items", FridgeItems),
        new("PATCH", $"/api/v1/company/users/{Some}/fridges/{Other}/items/{Some}", new { quantity = new { unit = "gram", amount = 1 } }),
        new("DELETE", $"/api/v1/company/users/{Some}/fridges/{Other}/items/{Some}"),
        new("GET", $"/api/v1/company/users/{Some}/menus"),
        new("GET", $"/api/v1/company/users/{Some}/meal-plan?from=2026-11-20&to=2026-11-26"),
        new("GET", $"/api/v1/company/users/{Some}/shopping-list"),
        new("POST", $"/api/v1/company/users/{Some}/shopping-list/preview", ListBody),
        new("POST", $"/api/v1/company/users/{Some}/shopping-list", ListBody),
        new("GET", "/api/v1/company/submissions"),
        new("GET", $"/api/v1/company/submissions/{Some}"),
        new("POST", $"/api/v1/company/submissions/{Some}/approve"),
        new("POST", $"/api/v1/company/submissions/{Some}/reject", Note),
        new("POST", $"/api/v1/company/submissions/{Some}/decline-visibility", Note),
    ];

    /// <summary>Every organization route (<c>/api/v1/admin/organizations/*</c>), with a body that would be valid.</summary>
    private static readonly Endpoint[] OrganizationEndpoints =
    [
        new("GET", "/api/v1/admin/organizations"),
        new("GET", $"/api/v1/admin/organizations/{Some}"),
        new("POST", "/api/v1/admin/organizations", OrgBody),
        new("PUT", $"/api/v1/admin/organizations/{Some}", OrgBody),
        new("POST", $"/api/v1/admin/organizations/{Some}/deactivate"),
        new("POST", $"/api/v1/admin/organizations/{Some}/reactivate"),
        new("DELETE", $"/api/v1/admin/organizations/{Some}"),
        new("POST", $"/api/v1/admin/organizations/{Some}/company-admins", new { email = "ca@example.test", displayName = "CA", password = "Long-Enough-Passw0rd!", userLimit = 5 }),
        new("PUT", $"/api/v1/admin/organizations/{Some}/company-admins/{Other}/user-limit", new { userLimit = 5 }),
        new("DELETE", $"/api/v1/admin/organizations/{Some}/company-admins/{Other}"),
    ];

    private Task<HttpResponseMessage> SendAsync(Endpoint endpoint, string? bearer) =>
        App.SendAsync(new HttpMethod(endpoint.Method), endpoint.Path, endpoint.Body, bearer);

    private async Task<Dictionary<string, string?>> BearersAsync()
    {
        var tenant = await NewTenantAsync();
        var user = await MemberAsync(tenant.OrganizationId, RoleLevel.User);
        var pro = await MemberAsync(tenant.OrganizationId, RoleLevel.Pro);
        var premium = await MemberAsync(tenant.OrganizationId, RoleLevel.Premium);
        var admin = await App.LoginAdminAsync(await App.CreateUserAsync(Roles.Admin));
        var superAdmin = await SuperAdminAsync();
        return new Dictionary<string, string?>
        {
            ["guest"] = null,
            ["user"] = user.Session.AccessToken,
            ["pro"] = pro.Session.AccessToken,
            ["premium"] = premium.Session.AccessToken,
            ["admin"] = admin.AccessToken,
            ["superAdmin"] = superAdmin.AccessToken,
            ["companyAdmin"] = tenant.AdminSession.AccessToken,
        };
    }

    [Fact]
    public async Task TheCompanyRoutes_AreForACompanyAdminOnly_EveryOtherRoleIsRefused()
    {
        await StartSeededAsync();
        var bearers = await BearersAsync();
        var failures = new List<string>();

        foreach (var (role, bearer) in bearers.Where(b => b.Key != "companyAdmin"))
        {
            var expected = role == "guest" ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden;
            foreach (var endpoint in CompanyEndpoints)
            {
                using var response = await SendAsync(endpoint, bearer);
                if (response.StatusCode != expected)
                {
                    failures.Add($"{role} {endpoint}: {(int)response.StatusCode}, expected {(int)expected}");
                }
            }
        }

        failures.ShouldBeEmpty();
    }

    [Fact]
    public async Task ACompanyAdmin_PassesTheCompanyPolicy_OnEveryCompanyRoute()
    {
        await StartSeededAsync();
        var bearers = await BearersAsync();
        var failures = new List<string>();

        foreach (var endpoint in CompanyEndpoints)
        {
            using var response = await SendAsync(endpoint, bearers["companyAdmin"]);

            // The ids are made up, so the handler answers 400 / 404 / 409 / 428: anything but a policy refusal.
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden && !await IsHandlerRefusalAsync(response))
            {
                failures.Add($"{endpoint}: {(int)response.StatusCode}");
            }
        }

        failures.ShouldBeEmpty();
    }

    /// <summary>A 403 from a handler (not the policy) carries a stable <c>code</c> such as <c>cannot-manage-self</c>.</summary>
    private static async Task<bool> IsHandlerRefusalAsync(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.Forbidden)
        {
            return false;
        }

        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return text.Contains("\"code\"", StringComparison.Ordinal) && !text.Contains("\"code\":\"forbidden\"", StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheOrganizationRoutes_AreForTheSuperAdminOnly_AndACompanyAdminNeverPassesThem()
    {
        await StartSeededAsync();
        var bearers = await BearersAsync();
        var failures = new List<string>();

        foreach (var (role, bearer) in bearers.Where(b => b.Key != "superAdmin"))
        {
            var expected = role == "guest" ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden;
            foreach (var endpoint in OrganizationEndpoints)
            {
                using var response = await SendAsync(endpoint, bearer);
                if (response.StatusCode != expected)
                {
                    failures.Add($"{role} {endpoint}: {(int)response.StatusCode}, expected {(int)expected}");
                }
            }
        }

        failures.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheSuperAdmin_PassesTheOrganizationPolicy_OnEveryRoute()
    {
        await StartSeededAsync();
        var bearers = await BearersAsync();
        var failures = new List<string>();

        foreach (var endpoint in OrganizationEndpoints)
        {
            using var response = await SendAsync(endpoint, bearers["superAdmin"]);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                failures.Add($"{endpoint}: {(int)response.StatusCode}");
            }
        }

        failures.ShouldBeEmpty();
    }

    [Fact]
    public async Task ACompanyAdmin_NeverPassesAnyOtherAdminPolicy()
    {
        await StartSeededAsync();
        var bearers = await BearersAsync();
        string[] adminPaths =
        [
            "/api/v1/admin/users",
            $"/api/v1/admin/users/{Some}",
            "/api/v1/admin/review-queue",
            "/api/v1/admin/submissions",
            $"/api/v1/admin/recipes/{Some}",
            "/api/v1/admin/go-live-status",
            "/api/v1/admin/comments",
        ];
        var failures = new List<string>();

        // Writes: a role change, a delete, an undo of an approval batch and the catalogue reload.
        foreach (var write in new Endpoint[]
        {
            new("PUT", $"/api/v1/admin/users/{Some}/role", new { role = "user", proExpiresAt = (DateTimeOffset?)null }),
            new("DELETE", $"/api/v1/admin/users/{Some}"),
            new("POST", $"/api/v1/admin/approval-batches/{Some}/undo"),
            new("POST", "/api/v1/admin/catalogue/reload"),
        })
        {
            using var response = await SendAsync(write, bearers["companyAdmin"]);
            if (response.StatusCode != HttpStatusCode.Forbidden)
            {
                failures.Add($"{write}: {(int)response.StatusCode}");
            }
        }

        foreach (var path in adminPaths)
        {
            using var response = await App.GetAsync(path, bearers["companyAdmin"]);
            if (response.StatusCode != HttpStatusCode.Forbidden)
            {
                failures.Add($"GET {path}: {(int)response.StatusCode}");
            }
        }

        failures.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- the legal gate

    [Fact]
    public async Task ThePendingLegalGate_CoversEveryCompanyWrite_ButNotTheReads()
    {
        var tenant = await StartTenantAsync();
        await using (var db = Database.CreateDbContext())
        {
            await db.UserConsents.Where(c => c.UserId == tenant.Admin.Id).ExecuteDeleteAsync(Token);
        }

        var failures = new List<string>();
        foreach (var endpoint in CompanyEndpoints)
        {
            using var response = await SendAsync(endpoint, tenant.AdminSession.AccessToken);
            var isWrite = endpoint.Method != "GET";
            var gated = response.StatusCode == HttpStatusCode.Forbidden
                && (await response.Content.ReadAsStringAsync(Token)).Contains("legal-acceptance-required", StringComparison.Ordinal);
            if (isWrite != gated)
            {
                failures.Add($"{endpoint}: {(int)response.StatusCode}, gated={gated}");
            }
        }

        failures.ShouldBeEmpty();
    }
}

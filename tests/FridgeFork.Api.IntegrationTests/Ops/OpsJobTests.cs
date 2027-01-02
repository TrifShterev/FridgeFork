using System.Net;
using System.Reflection;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Billing;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Api.Nutrition;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Ops;
using FridgeFork.Domain.Ai;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Fridge;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Infrastructure.Auth;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Ops;

/// <summary>The scheduled jobs (<c>/api/v1/ops/jobs/*</c>, T1.3): the ops key, one run at a time, independent steps.</summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class OpsJobTests(SqlServerFixture database) : BillingTestBase(database)
{
    private static readonly string[] Jobs = ["billing", "scan-retention", "ai-log-retention", "nutrition-recalc"];

    private static Dictionary<string, string> Key(string value) => new() { ["X-Ops-Key"] = value };

    private Task<HttpResponseMessage> RunAsync(string job, string? key = DbApiFactory.OpsKey, string? bearer = null) =>
        App.SendAsync(HttpMethod.Post, $"/api/v1/ops/jobs/{job}", bearer: bearer, headers: key is null ? null : Key(key));

    private Task StartJobsAsync(Action<IServiceCollection>? configureServices = null, int batchSize = 200) =>
        StartAsync(
            settings: new Dictionary<string, string?>
            {
                ["Billing:Jobs:Enabled"] = "true",
                ["Billing:Jobs:BatchSize"] = batchSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Nutrition:RecalcEnabled"] = "true",
                ["Launch:Public"] = "false",
            },
            configureServices: configureServices);

    private static Dictionary<string, (string Status, int Processed, int Failed)> StepsOf(JsonElement json) =>
        json.GetProperty("steps").EnumerateArray().ToDictionary(
            s => s.GetProperty("step").GetString()!,
            s => (s.GetProperty("status").GetString()!, s.GetProperty("processed").GetInt32(), s.GetProperty("failed").GetInt32()));

    [Fact]
    public async Task WithTheKey_EveryJobRuns_WhileNotLaunched()
    {
        await StartJobsAsync();

        foreach (var job in Jobs)
        {
            using var response = await RunAsync(job);
            var json = await JsonOfAsync(response);

            json.GetProperty("job").GetString().ShouldBe(job);
            json.GetProperty("enabled").GetBoolean().ShouldBeTrue(job);
            StepsOf(json).Values.ShouldAllBe(s => s.Status == "done" && s.Failed == 0, job);
        }

        using var goLive = await App.GetAsync("/api/v1/admin/go-live-status", headers: Key(DbApiFactory.OpsKey));
        goLive.StatusCode.ShouldBe(HttpStatusCode.OK, await goLive.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task WithoutTheKey_EveryJobIsRefused_AlsoForAdminAndSuperAdmin()
    {
        await StartJobsAsync();
        var admin = await AdminAsync();
        var super = await App.CreateUserAsync(Roles.Admin);
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
            {
                (await roles.CreateAsync(new IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
            }

            (await users.AddToRoleAsync((await users.FindByIdAsync(super.Id.ToString())).ShouldNotBeNull(), Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        }

        var superAdmin = await App.LoginAdminAsync(super);

        foreach (var job in Jobs)
        {
            using var noKey = await RunAsync(job, key: null);
            using var wrongKey = await RunAsync(job, key: DbApiFactory.OpsKey + "x");
            using var asAdmin = await RunAsync(job, key: null, admin.AccessToken);
            using var asSuperAdmin = await RunAsync(job, key: null, superAdmin.AccessToken);

            noKey.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, job);
            wrongKey.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, job);
            asAdmin.StatusCode.ShouldBe(HttpStatusCode.Forbidden, job);
            asSuperAdmin.StatusCode.ShouldBe(HttpStatusCode.Forbidden, job);
        }
    }

    [Fact]
    public async Task WithNoKeyConfigured_EveryJobIsRefused()
    {
        await StartAsync(settings: new Dictionary<string, string?> { ["Auth:OpsKey"] = "" });

        foreach (var job in Jobs)
        {
            using var empty = await RunAsync(job, key: "");
            using var any = await RunAsync(job);

            empty.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, job);
            any.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, job);
        }
    }

    [Fact]
    public async Task TheKeyOpensOnlyTheJobsAndTheGoLiveStatus()
    {
        await StartJobsAsync();

        var opened = App.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetOrderedMetadata<IAuthorizeData>()
                .Any(a => a.Policy is AuthPolicies.OpsKey or AuthPolicies.AdminOrOpsKey))
            .Select(e => e.RoutePattern.RawText!.Replace("/api/v1", "", StringComparison.Ordinal).TrimStart('/'))
            .Order(StringComparer.Ordinal)
            .ToList();

        opened.ShouldBe(["admin/go-live-status", .. Jobs.Select(j => "ops/jobs/" + j).Order(StringComparer.Ordinal)]);

        foreach (var path in new[] { "/api/v1/me", "/api/v1/admin/users", "/api/v1/me/subscription" })
        {
            using var response = await App.GetAsync(path, headers: Key(DbApiFactory.OpsKey));
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, path);
        }

        using var reload = await App.SendAsync(HttpMethod.Post, "/api/v1/admin/catalogue/reload", headers: Key(DbApiFactory.OpsKey));
        reload.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ARunningJob_Is409_AndTheLockIsReleasedAfterwards()
    {
        await StartJobsAsync();
        var locks = App.Factory.Services.GetRequiredService<OpsJobLocks>();

        using (var held = locks.TryEnter(OpsJobNames.Billing).ShouldNotBeNull())
        {
            using var busy = await RunAsync("billing");
            (await busy.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("job-already-running");
        }

        using var first = await RunAsync("billing");
        using var second = await RunAsync("billing");
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AFailingStep_Is500_WhileTheOthersRun_AndNoExceptionTextLeaks()
    {
        await StartJobsAsync(services =>
        {
            var original = services.Last(d => d.ServiceType == typeof(IBillingStore));
            services.Remove(original);
            services.AddScoped<IBillingStore>(provider =>
            {
                var proxy = DispatchProxy.Create<IBillingStore, FailingDueStartStore>();
                ((FailingDueStartStore)(object)proxy).Inner =
                    (IBillingStore)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!);
                return proxy;
            });
        });

        using var response = await RunAsync("billing");

        var problem = await response.ShouldBeProblemAsync(HttpStatusCode.InternalServerError, "server-error");
        problem.GetProperty("code").GetString().ShouldBe("job-failed");
        var steps = StepsOf(problem);
        steps["prepaid-start"].Status.ShouldBe("failed");
        steps.Count.ShouldBe(6);
        steps.Keys.ShouldContain("deleted-account-renewals");
        steps.Where(s => s.Key != "prepaid-start").ShouldAllBe(s => s.Value.Status == "done");
        problem.GetRawText().ShouldNotContain(FailingDueStartStore.Message);
        problem.GetRawText().ShouldNotContain("InvalidOperationException");

        using var retention = await RunAsync("billing");
        retention.StatusCode.ShouldBe(HttpStatusCode.InternalServerError, "the lock was released, so it runs and fails again");
    }

    /// <summary>The real store, except that the first billing step's read throws.</summary>
    public class FailingDueStartStore : DispatchProxy
    {
        public const string Message = "secret-internal-detail";

        public IBillingStore Inner { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == nameof(IBillingStore.ListPrepaidDueToStartAsync)
                ? throw new InvalidOperationException(Message)
                : targetMethod.Invoke(Inner, args);
    }

    [Fact]
    public async Task AFullBatch_ReportsMoreRemains_AndARepeatDoesNothing()
    {
        await StartJobsAsync(batchSize: 1);
        for (var i = 0; i < 2; i++)
        {
            var user = await App.CreateUserAsync();
            await PrepaidSeed.AddYearAsync(Database, user.Id, BillingTier.Pro, SubscriptionStatus.PendingStart, App.Clock.GetUtcNow().UtcDateTime.AddHours(-1));
        }

        async Task<(bool More, int Started)> RunBillingAsync()
        {
            using var response = await RunAsync("billing");
            var json = await JsonOfAsync(response);
            return (json.GetProperty("moreRemains").GetBoolean(), StepsOf(json)["prepaid-start"].Processed);
        }

        (await RunBillingAsync()).ShouldBe((true, 1));
        (await RunBillingAsync()).ShouldBe((true, 1));
        (await RunBillingAsync()).ShouldBe((false, 0));
    }

    [Fact]
    public async Task ScanRetention_DeletesTheOldScan_AndKeepsTheRecentOne()
    {
        await StartJobsAsync();
        var user = await App.CreateUserAsync();
        var now = App.Clock.GetUtcNow().UtcDateTime;
        var old = Scan(user.Id, now.AddDays(-91), 'a');
        var recent = Scan(user.Id, now.AddDays(-89), 'b');
        await using (var db = Database.CreateDbContext())
        {
            db.FridgeScans.AddRange(old, recent);
            await db.SaveChangesAsync(Token);
        }

        using var response = await RunAsync("scan-retention");
        var json = await JsonOfAsync(response);

        StepsOf(json)["scan-history"].ShouldBe(("done", 1, 0));
        await using var check = Database.CreateDbContext();
        (await check.FridgeScans.AsNoTracking().Select(s => s.Id).ToListAsync(Token)).ShouldBe([recent.Id]);
    }

    private static FridgeScan Scan(Guid userId, DateTime createdAt, char sha) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        CreatedAt = createdAt,
        Status = FridgeScanStatus.Failed,
        ImageSha256 = [.. Enumerable.Repeat((byte)sha, 32)],
        ImageWidth = 64,
        ImageHeight = 64,
        ImageQuality = ScanImageQuality.None,
    };

    [Fact]
    public async Task AiLogRetention_DeletesRowsOlderThan400Days_AndKeepsNewerOnes()
    {
        await StartJobsAsync();
        var now = App.Clock.GetUtcNow();
        await using (var db = Database.CreateDbContext())
        {
            db.AiCallLogs.AddRange(new[] { 500, 401, 399, 1 }.Select(days => new AiCallLog
            {
                CreatedAt = now.AddDays(-days),
                FeatureKey = "days-" + days,
                RequestedModel = "fake",
            }));
            await db.SaveChangesAsync(Token);
        }

        using var response = await RunAsync("ai-log-retention");
        var json = await JsonOfAsync(response);

        StepsOf(json)["ai-call-logs"].ShouldBe(("done", 2, 0));
        json.GetProperty("moreRemains").GetBoolean().ShouldBeFalse();
        await using var check = Database.CreateDbContext();
        (await check.AiCallLogs.AsNoTracking().Select(l => l.FeatureKey).OrderBy(k => k).ToListAsync(Token))
            .ShouldBe(["days-1", "days-399"]);
    }

    [Fact]
    public async Task NutritionRecalcJob_RecalculatesAStaleRecipe()
    {
        // Without the in-process worker, so only the job can have done the work.
        await StartAsync(
            ShoppingSeed.SeedAsync,
            new Dictionary<string, string?> { ["Nutrition:RecalcEnabled"] = "true" },
            services => services.Remove(services.Single(d => d.ImplementationType == typeof(NutritionRecalcWorker))));
        var before = App.Clock.GetUtcNow().UtcDateTime.AddDays(-1);
        await using (var db = Database.CreateDbContext())
        {
            db.RecipeNutrition.Add(new RecipeNutrition
            {
                RecipeId = ShoppingSeed.Soup,
                CalcVersion = 1,
                InputHash = new byte[32],
                Status = NutritionStatus.Low,
                BaseServings = 4,
                LinesTotal = 3,
                CalculatedAt = before,
                IsStale = true,
                StaleSince = before,
            });
            await db.SaveChangesAsync(Token);
        }

        using var response = await RunAsync("nutrition-recalc");
        var json = await JsonOfAsync(response);

        var step = StepsOf(json)["nutrition"];
        step.Status.ShouldBe("done");
        step.Failed.ShouldBe(0);
        step.Processed.ShouldBeGreaterThanOrEqualTo(1);
        await using var check = Database.CreateDbContext();
        var row = await check.RecipeNutrition.AsNoTracking().SingleAsync(n => n.RecipeId == ShoppingSeed.Soup, Token);
        row.IsStale.ShouldBeFalse();
        row.CalculatedAt.ShouldBeGreaterThan(before);
    }
}

using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Domain.Nutrition;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Nutrition;

/// <summary>
/// The Admin → Nutrition review API (<c>/api/v1/admin/nutrition</c>) end to end against a real SQL Server: who may call it, the queue,
/// the detail, the food search, the writes with their audit rows, concurrency and the bulk confirmation (nutrition plan sections 7.2 and 9).
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class AdminNutritionApiTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string Root = "/api/v1/admin/nutrition";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private NutritionReviewSeed _seed = null!;
    private string _admin = null!;
    private Guid _adminId;

    private async Task StartAsync(bool superAdmin = false)
    {
        await StartAsync(async db => _seed = await NutritionReviewSeed.RunAsync(db, Token), null, null);
        var user = await App.CreateUserAsync(Roles.Admin);
        if (superAdmin)
        {
            await using var scope = App.Factory.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
            {
                (await roles.CreateAsync(new IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
            }

            (await users.AddToRoleAsync((await users.FindByIdAsync(user.Id.ToString()))!, Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        }

        _admin = (await App.LoginAdminAsync(user)).AccessToken;
        _adminId = user.Id;
    }

    private async Task<JsonElement> GetOkAsync(string url)
    {
        using var response = await App.GetAsync(url, _admin);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, url + " " + await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null) => App.SendAsync(method, Root + path, body, _admin);

    private async Task<T> WithDbAsync<T>(Func<FridgeFork.Infrastructure.Persistence.FridgeForkDbContext, Task<T>> action)
    {
        await using var db = Database.CreateDbContext();
        return await action(db);
    }

    private async Task<string?> VersionAsync(Guid productId)
    {
        var json = await GetOkAsync($"{Root}/products/{productId}");
        return json.GetProperty("product").GetProperty("rowVersion").GetString();
    }

    private async Task<int> AuditCountAsync(Guid productId) =>
        await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "nutrition.product-reviewed" && a.TargetId == productId.ToString(), Token));

    private async Task<HttpResponseMessage> DeleteWeightAsync(Guid productId, string unit)
    {
        var version = await VersionAsync(productId);
        var query = version is null ? string.Empty : "?rowVersion=" + Uri.EscapeDataString(version);
        return await App.SendAsync(HttpMethod.Delete, $"{Root}/products/{productId}/unit-weights/{unit}{query}", bearer: _admin);
    }

    // ---------------------------------------------------------------- who may call

    [Fact]
    public async Task EveryRoute_Is401ForGuests_403ForUserProPremium_And_AnAdminWithoutMfaOpensNothing()
    {
        await StartAsync();
        var id = _seed.Suggested;
        var routes = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Get, "/products", null),
            (HttpMethod.Get, $"/products/{id}", null),
            (HttpMethod.Get, "/foods?q=apple", null),
            (HttpMethod.Get, "/sources", null),
            (HttpMethod.Get, "/stats", null),
            (HttpMethod.Post, $"/products/{id}/preview", new { }),
            (HttpMethod.Post, $"/products/{id}/confirm", new { rowVersion = (string?)null }),
            (HttpMethod.Put, $"/products/{id}/food", new { rowVersion = (string?)null, foodId = _seed.PearFood }),
            (HttpMethod.Post, $"/products/{id}/no-match", new { rowVersion = (string?)null }),
            (HttpMethod.Put, $"/products/{id}/negligible", new { rowVersion = (string?)null, isNegligible = true }),
            (HttpMethod.Put, $"/products/{id}/density", new { rowVersion = (string?)null, densityGPerMl = 1m }),
            (HttpMethod.Put, $"/products/{id}/default-amount", new { rowVersion = (string?)null, defaultAmountGrams = 25m }),
            (HttpMethod.Put, $"/products/{id}/unit-weights/piece", new { rowVersion = (string?)null, gramsPerUnit = 100m }),
            (HttpMethod.Delete, $"/products/{id}/unit-weights/piece", null),
            (HttpMethod.Post, $"/products/{id}/reset", new { rowVersion = (string?)null }),
            (HttpMethod.Post, "/products/confirm", new { items = new[] { new { productId = id, rowVersion = (string?)null } } }),
            (HttpMethod.Post, "/products/confirm-all", new { scope = "all", dryRun = true }),
        };
        var tokens = new Dictionary<string, string>
        {
            ["user"] = (await App.LoginAsync(await App.CreateUserAsync(Roles.User))).AccessToken,
            ["pro"] = (await App.LoginAsync(await App.CreateUserAsync(Roles.Pro))).AccessToken,
            ["premium"] = (await App.LoginAsync(await App.CreateUserAsync(Roles.Premium))).AccessToken,
        };
        var unenrolled = await App.CreateUserAsync(Roles.Admin, enrolled: false);
        using var login = await App.LoginRawAsync(unenrolled.Email, unenrolled.Password);
        var challenge = (await TestApp.JsonAsync(login)).GetProperty("challenge").GetProperty("token").GetString()!;

        foreach (var (method, path, body) in routes)
        {
            using var guest = await App.SendAsync(method, Root + path, body);
            guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"{method} {path} guest");
            foreach (var (who, token) in tokens)
            {
                using var response = await App.SendAsync(method, Root + path, body, token);
                response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {path} {who}");
            }

            using var withChallenge = await App.SendAsync(method, Root + path, body, challenge);
            ((int)withChallenge.StatusCode).ShouldBeOneOf(401, 403);
        }

        (await AuditCountAsync(id)).ShouldBe(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdminAndSuperAdmin_Get200_AndTheAnswersAreNoStore(bool superAdmin)
    {
        await StartAsync(superAdmin);

        using var queue = await App.GetAsync(Root + "/products", _admin);
        using var sources = await App.GetAsync(Root + "/sources", _admin);
        using var stats = await App.GetAsync(Root + "/stats", _admin);

        queue.StatusCode.ShouldBe(HttpStatusCode.OK);
        sources.StatusCode.ShouldBe(HttpStatusCode.OK);
        stats.StatusCode.ShouldBe(HttpStatusCode.OK);
        queue.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    [Fact]
    public async Task Me_CanReviewNutrition_IsTrueOnlyFromAdminUp()
    {
        await StartAsync();
        var admin = await GetOkAsync("/api/v1/me");
        admin.GetProperty("capabilities").GetProperty("canReviewNutrition").GetBoolean().ShouldBeTrue();

        foreach (var role in new[] { Roles.User, Roles.Pro, Roles.Premium })
        {
            var token = (await App.LoginAsync(await App.CreateUserAsync(role))).AccessToken;
            using var response = await App.GetAsync("/api/v1/me", token);
            var me = await TestApp.JsonAsync(response);
            me.GetProperty("capabilities").GetProperty("canReviewNutrition").GetBoolean().ShouldBeFalse(role);
        }

        using var guest = await App.GetAsync("/api/v1/me");
        guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---------------------------------------------------------------- queue

    private async Task<string[]> QueueAsync(string query)
    {
        var json = await GetOkAsync($"{Root}/products{query}");
        return [.. json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("externalId").GetString()!)];
    }

    [Fact]
    public async Task Queue_FiltersByStatus_Method_Search_Density_AndNeedsUnitWeight()
    {
        await StartAsync();

        (await QueueAsync(string.Empty)).Length.ShouldBe(7);
        (await QueueAsync("?status=unmatched")).Order().ShouldBe(["n:negligible", "n:noprofile"]);
        (await QueueAsync("?status=suggested")).Order().ShouldBe(["n:suggested", "n:unusable"]);
        (await QueueAsync("?status=confirmed")).ShouldBe(["n:confirmed"]);
        (await QueueAsync("?status=noMatch")).Order().ShouldBe(["n:adminnone", "n:ainone"]);
        (await QueueAsync("?status=done")).Order().ShouldBe(["n:adminnone", "n:confirmed", "n:negligible"]);
        (await QueueAsync("?status=pending")).Order().ShouldBe(["n:ainone", "n:noprofile", "n:suggested", "n:unusable"]);
        (await QueueAsync("?method=ai")).ShouldBe(["n:ainone"]);
        (await QueueAsync("?method=none")).Order().ShouldBe(["n:negligible", "n:noprofile"]);
        (await QueueAsync("?confidence=low")).ShouldBe(["n:ainone"]);
        (await QueueAsync("?source=usda-sr")).ShouldBe(["n:confirmed"]);
        (await QueueAsync("?hasDensity=true")).ShouldBe(["n:confirmed"]);
        (await QueueAsync("?q=ghost")).ShouldBe(["n:ainone"]);
        (await QueueAsync("?q=%25")).ShouldBeEmpty();
        (await QueueAsync("?needsUnitWeight=true")).Order().ShouldBe(["n:confirmed", "n:suggested"]);
    }

    [Fact]
    public async Task Queue_IsOrderedByUsage_Paged_AndTheRowCarriesProfileFoodAndVersion()
    {
        await StartAsync();

        var page = await GetOkAsync($"{Root}/products?pageSize=2&page=1");

        page.GetProperty("totalCount").GetInt32().ShouldBe(7);
        var items = page.GetProperty("items").EnumerateArray().ToArray();
        items[0].GetProperty("externalId").GetString().ShouldBe("n:suggested");
        items[1].GetProperty("usageCount").GetInt32().ShouldBeLessThanOrEqualTo(3);
        var first = items[0];
        first.GetProperty("usageCount").GetInt32().ShouldBe(3);
        first.GetProperty("hasProfile").GetBoolean().ShouldBeTrue();
        first.GetProperty("rowVersion").GetString().ShouldNotBeNullOrEmpty();
        first.GetProperty("profile").GetProperty("status").GetString().ShouldBe("suggested");
        first.GetProperty("food").GetProperty("source").GetString().ShouldBe("fineli");
        first.GetProperty("isDone").GetBoolean().ShouldBeFalse();
        first.GetProperty("needsUnitWeight").GetBoolean().ShouldBeTrue();

        var rows = (await GetOkAsync($"{Root}/products?status=unmatched")).GetProperty("items").EnumerateArray().ToArray();
        var none = rows.Single(r => r.GetProperty("externalId").GetString() == "n:noprofile");
        none.GetProperty("hasProfile").GetBoolean().ShouldBeFalse();
        none.GetProperty("rowVersion").ValueKind.ShouldBe(JsonValueKind.Null);
        none.GetProperty("profile").GetProperty("status").GetString().ShouldBe("unmatched");
    }

    [Theory]
    [InlineData("?status=nonsense")]
    [InlineData("?page=0")]
    [InlineData("?pageSize=101")]
    [InlineData("?source=Bad%20Code")]
    public async Task Queue_BadParameters_Are400(string query)
    {
        await StartAsync();

        using var response = await App.GetAsync($"{Root}/products{query}", _admin);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ---------------------------------------------------------------- detail, search, sources, stats

    [Fact]
    public async Task Detail_HasTheProductsFood_Candidates_Units_AndExampleRecipes()
    {
        await StartAsync();

        var detail = await GetOkAsync($"{Root}/products/{_seed.Suggested}?lang=en");

        detail.GetProperty("product").GetProperty("externalId").GetString().ShouldBe("n:suggested");
        detail.GetProperty("food").GetProperty("food").GetProperty("sourceFoodId").GetString().ShouldBe("11");
        detail.GetProperty("food").GetProperty("portions").GetArrayLength().ShouldBe(1);
        var candidates = detail.GetProperty("candidates").EnumerateArray().ToArray();
        candidates.ShouldNotBeEmpty();
        candidates.Count(c => c.GetProperty("isCurrent").GetBoolean()).ShouldBeLessThanOrEqualTo(1);
        var units = detail.GetProperty("units").EnumerateArray().Select(u => (u.GetProperty("unit").GetString(), u.GetProperty("lineCount").GetInt32())).ToArray();
        units.Order().ShouldBe([("gram", 1), ("piece", 2)]);
        detail.GetProperty("recipes").EnumerateArray().Select(r => r.GetProperty("slug").GetString()).Order().ShouldBe(["nutrition-one", "nutrition-two"]);
    }

    [Fact]
    public async Task Detail_UnknownProduct_Is404()
    {
        await StartAsync();

        using var response = await App.GetAsync($"{Root}/products/{Guid.NewGuid()}", _admin);

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task FoodSearch_FindsByName_FiltersBySource_HidesUnusableUnlessAsked_AndChecksTheQuery()
    {
        await StartAsync();

        async Task<string[]> Search(string query) =>
            [.. (await GetOkAsync($"{Root}/foods{query}")).GetProperty("items").EnumerateArray().Select(h => h.GetProperty("food").GetProperty("sourceFoodId").GetString()!)];

        (await Search("?q=apple")).Order().ShouldBe(["11", "44"]);
        (await Search("?q=pear")).ShouldBe(["22"]);
        (await Search("?q=pear&source=fineli")).ShouldBeEmpty();
        (await Search("?q=retired")).ShouldBeEmpty();
        (await Search("?q=retired&includeUnusable=true")).ShouldBe(["33"]);
        foreach (var bad in new[] { "?q=a", "?q=", "?q=apple&pageSize=51", "?q=apple&page=0" })
        {
            using var response = await App.GetAsync($"{Root}/foods{bad}", _admin);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, bad);
        }
    }

    [Fact]
    public async Task Sources_ListTheReferenceSources_WithFoodCounts()
    {
        await StartAsync();

        var sources = (await GetOkAsync($"{Root}/sources")).GetProperty("items").EnumerateArray().ToDictionary(s => s.GetProperty("code").GetString()!, s => s.GetProperty("foodCount").GetInt32());

        sources["fineli"].ShouldBe(3);
        sources["usda-sr"].ShouldBe(1);
    }

    [Fact]
    public async Task Stats_CountTheGate_AndItIsNotMetWithASmallCatalogue()
    {
        await StartAsync();

        var stats = await GetOkAsync($"{Root}/stats");

        stats.GetProperty("products").GetInt32().ShouldBe(4);
        stats.GetProperty("confirmed").GetInt32().ShouldBe(1);
        stats.GetProperty("negligible").GetInt32().ShouldBe(1);
        stats.GetProperty("suggested").GetInt32().ShouldBe(1);
        stats.GetProperty("noMatchSuggested").GetInt32().ShouldBe(1);
        stats.GetProperty("done").GetInt32().ShouldBe(2);
        stats.GetProperty("gate").GetProperty("met").GetBoolean().ShouldBeFalse();
        stats.GetProperty("gate").GetProperty("doneMet").GetBoolean().ShouldBeFalse();
        using var bad = await App.GetAsync($"{Root}/stats?top=0", _admin);
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ---------------------------------------------------------------- writes

    [Fact]
    public async Task Confirm_StoresConfirmed_WritesOneAuditRow_AndMarksTheRecipesStale()
    {
        await StartAsync();
        var version = await VersionAsync(_seed.Suggested);

        using var response = await SendAsync(HttpMethod.Post, $"/products/{_seed.Suggested}/confirm", new { rowVersion = version });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var body = await TestApp.JsonAsync(response);
        body.GetProperty("product").GetProperty("profile").GetProperty("status").GetString().ShouldBe("confirmed");
        body.GetProperty("product").GetProperty("rowVersion").GetString().ShouldNotBe(version);
        body.GetProperty("recipesMarkedStale").GetInt32().ShouldBe(2);

        var profile = await WithDbAsync(db => db.ProductNutritionProfiles.AsNoTracking().SingleAsync(p => p.ProductId == _seed.Suggested, Token));
        (profile.MatchStatus, profile.ReviewedBy).ShouldBe((NutritionMatchStatus.Confirmed, _adminId));
        profile.ReviewedAt.ShouldNotBeNull();
        var audit = await WithDbAsync(db => db.AuditLogs.AsNoTracking().SingleAsync(a => a.Action == "nutrition.product-reviewed", Token));
        (audit.ActorId, audit.TargetType, audit.TargetId).ShouldBe((_adminId, "Product", _seed.Suggested.ToString()));
        audit.DetailsJson!.ShouldContain("\"change\":\"confirm\"");
        var stale = await WithDbAsync(db => db.RecipeNutrition.AsNoTracking().Where(r => r.IsStale).Select(r => r.RecipeId).ToListAsync(Token));
        stale.Order().ShouldBe(new[] { _seed.RecipeOne, _seed.RecipeTwo }.Order());
    }

    [Fact]
    public async Task EveryAction_WritesExactlyOneAuditRow()
    {
        await StartAsync();
        var id = _seed.Suggested;
        var actions = new List<(HttpMethod Method, string Path, Func<string?, object?> Body)>
        {
            (HttpMethod.Put, $"/products/{id}/food", v => new { rowVersion = v, foodId = _seed.PearFood }),
            (HttpMethod.Put, $"/products/{id}/negligible", v => new { rowVersion = v, isNegligible = true }),
            (HttpMethod.Put, $"/products/{id}/density", v => new { rowVersion = v, densityGPerMl = 0.8m }),
            (HttpMethod.Put, $"/products/{id}/unit-weights/piece", v => new { rowVersion = v, gramsPerUnit = 120m }),
            (HttpMethod.Post, $"/products/{id}/no-match", v => new { rowVersion = v }),
            (HttpMethod.Post, $"/products/{id}/confirm", v => new { rowVersion = v }),
            (HttpMethod.Post, $"/products/{id}/reset", v => new { rowVersion = v }),
        };

        var expected = 0;
        foreach (var (method, path, body) in actions)
        {
            var version = await VersionAsync(id);
            using var response = await SendAsync(method, path, body(version));
            response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{method} {path}: {await response.Content.ReadAsStringAsync(Token)}");
            (await AuditCountAsync(id)).ShouldBe(++expected, $"{method} {path}");
        }

        using var delete = await DeleteWeightAsync(id, "piece");
        delete.StatusCode.ShouldBe(HttpStatusCode.OK, await delete.Content.ReadAsStringAsync(Token));
        (await AuditCountAsync(id)).ShouldBe(++expected);
        var changes = await WithDbAsync(db => db.AuditLogs.AsNoTracking().Where(a => a.Action == "nutrition.product-reviewed").OrderBy(a => a.Id).Select(a => a.DetailsJson!).ToListAsync(Token));
        changes.Select(c => JsonDocument.Parse(c).RootElement.GetProperty("change").GetString()).ShouldBe(
            ["change-food", "negligible", "density", "unit-weight", "no-match", "confirm", "reset", "unit-weight-delete"]);
    }

    [Fact]
    public async Task ChangeFood_DropsAPortionDensityAndSuggestedPortionWeights_OnlyWhenTheFoodChanges()
    {
        await StartAsync();
        await WithDbAsync(async db =>
        {
            await db.ProductNutritionProfiles.Where(p => p.ProductId == _seed.Suggested)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.DensityGPerMl, 0.7m).SetProperty(p => p.DensitySource, DensitySource.Portion), Token);
            db.ProductUnitWeights.Add(new ProductUnitWeight { ProductId = _seed.Suggested, Unit = Unit.Piece, GramsPerUnit = 150m, Source = UnitWeightSource.Portion, Status = UnitWeightStatus.Suggested });
            db.ProductUnitWeights.Add(new ProductUnitWeight { ProductId = _seed.Suggested, Unit = Unit.Clove, GramsPerUnit = 5m, Source = UnitWeightSource.Admin, Status = UnitWeightStatus.Confirmed });
            await db.SaveChangesAsync(Token);
            return 0;
        });

        // same food: nothing is dropped
        using var same = await SendAsync(HttpMethod.Put, $"/products/{_seed.Suggested}/food", new { rowVersion = await VersionAsync(_seed.Suggested), foodId = _seed.AppleFood });
        var sameBody = await TestApp.JsonAsync(same);
        sameBody.GetProperty("product").GetProperty("profile").GetProperty("densityGPerMl").GetDecimal().ShouldBe(0.7m);
        sameBody.GetProperty("unitWeights").GetArrayLength().ShouldBe(2);

        // another food: the portion density and the suggested portion weight go, the admin weight stays
        using var other = await SendAsync(HttpMethod.Put, $"/products/{_seed.Suggested}/food", new { rowVersion = await VersionAsync(_seed.Suggested), foodId = _seed.PearFood });
        var body = await TestApp.JsonAsync(other);
        body.GetProperty("product").GetProperty("profile").GetProperty("densityGPerMl").ValueKind.ShouldBe(JsonValueKind.Null);
        body.GetProperty("unitWeights").EnumerateArray().Select(w => w.GetProperty("unit").GetString()).ShouldBe(["clove"]);
        body.GetProperty("product").GetProperty("profile").GetProperty("method").GetString().ShouldBe("admin");
    }

    [Fact]
    public async Task StaleVersion_Is412_AndNothingIsWritten()
    {
        await StartAsync();
        var seen = await VersionAsync(_seed.Suggested);
        using (var first = await SendAsync(HttpMethod.Put, $"/products/{_seed.Suggested}/negligible", new { rowVersion = seen, isNegligible = true }))
        {
            first.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        using var stale = await SendAsync(HttpMethod.Post, $"/products/{_seed.Suggested}/confirm", new { rowVersion = seen });

        await stale.ShouldBeProblemAsync(HttpStatusCode.PreconditionFailed, "precondition-failed");
        (await AuditCountAsync(_seed.Suggested)).ShouldBe(1);
    }

    [Fact]
    public async Task AProfileThatAppearedAfterTheReviewerSawNone_Is412_AndSoIsAMissingVersionForAnExistingOne()
    {
        await StartAsync();
        // the reviewer saw "no profile" (null) for NoProfile; someone else created it meanwhile
        await WithDbAsync(async db =>
        {
            db.ProductNutritionProfiles.Add(new ProductNutritionProfile { ProductId = _seed.NoProfile, UpdatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync(Token);
            return 0;
        });

        using var appeared = await SendAsync(HttpMethod.Put, $"/products/{_seed.NoProfile}/negligible", new { rowVersion = (string?)null, isNegligible = true });
        using var missing = await SendAsync(HttpMethod.Put, $"/products/{_seed.Confirmed}/negligible", new { rowVersion = (string?)null, isNegligible = true });

        await appeared.ShouldBeProblemAsync(HttpStatusCode.PreconditionFailed, "precondition-failed");
        await missing.ShouldBeProblemAsync(HttpStatusCode.PreconditionFailed, "precondition-failed");
    }

    [Fact]
    public async Task ARowVersionOfNull_IsAcceptedForAProductWithoutAProfile_AndCreatesTheRow()
    {
        await StartAsync();

        using var response = await SendAsync(HttpMethod.Put, $"/products/{_seed.NoProfile}/negligible", new { rowVersion = (string?)null, isNegligible = true });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(response)).GetProperty("product").GetProperty("hasProfile").GetBoolean().ShouldBeTrue();
        (await AuditCountAsync(_seed.NoProfile)).ShouldBe(1);
    }

    [Fact]
    public async Task Conflicts_Are409WithTheirCodes_AndNothingIsWritten()
    {
        await StartAsync();

        using var nothing = await SendAsync(HttpMethod.Post, $"/products/{_seed.NoProfile}/confirm", new { rowVersion = (string?)null });
        using var unusableConfirm = await SendAsync(HttpMethod.Post, $"/products/{_seed.UnusableSuggested}/confirm", new { rowVersion = await VersionAsync(_seed.UnusableSuggested) });
        using var unusableFood = await SendAsync(HttpMethod.Put, $"/products/{_seed.Suggested}/food", new { rowVersion = await VersionAsync(_seed.Suggested), foodId = _seed.RetiredFood });

        (await nothing.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("nutrition-nothing-to-confirm");
        (await unusableConfirm.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("nutrition-food-unusable");
        (await unusableFood.ShouldBeProblemAsync(HttpStatusCode.Conflict, "conflict")).GetProperty("code").GetString().ShouldBe("nutrition-food-unusable");
        (await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "nutrition.product-reviewed", Token))).ShouldBe(0);
    }

    [Fact]
    public async Task NotFound_Is404_ForUnknownProductsAndForUnitWeightsThatDoNotExist()
    {
        await StartAsync();
        var missing = Guid.NewGuid();

        using var product = await SendAsync(HttpMethod.Post, $"/products/{missing}/no-match", new { rowVersion = (string?)null });
        using var confirmMissingWeight = await SendAsync(HttpMethod.Put, $"/products/{_seed.Suggested}/unit-weights/clove", new { rowVersion = await VersionAsync(_seed.Suggested), gramsPerUnit = (decimal?)null });
        using var deleteMissingWeight = await DeleteWeightAsync(_seed.Suggested, "clove");

        await product.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await confirmMissingWeight.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
        await deleteMissingWeight.ShouldBeProblemAsync(HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task Validation_RejectsBadBodiesAndMassUnits()
    {
        await StartAsync();
        var id = _seed.Suggested;
        var version = await VersionAsync(id);

        (HttpMethod, string, object)[] bad =
        [
            (HttpMethod.Put, $"/products/{id}/density", new { rowVersion = version, densityGPerMl = 4m }),
            (HttpMethod.Put, $"/products/{id}/density", new { rowVersion = version, densityGPerMl = 0.04m }),
            (HttpMethod.Put, $"/products/{id}/unit-weights/piece", new { rowVersion = version, gramsPerUnit = 0m }),
            (HttpMethod.Put, $"/products/{id}/unit-weights/gram", new { rowVersion = version, gramsPerUnit = 10m }),
            (HttpMethod.Put, $"/products/{id}/unit-weights/kilogram", new { rowVersion = version, gramsPerUnit = 10m }),
            (HttpMethod.Post, $"/products/{id}/confirm", new { rowVersion = "###" }),
            (HttpMethod.Post, "/products/confirm", new { items = Array.Empty<object>() }),
            (HttpMethod.Put, $"/products/{id}/unit-weights/bushel", new { rowVersion = version, gramsPerUnit = 10m }),
        ];
        foreach (var (method, path, body) in bad)
        {
            using var response = await SendAsync(method, path, body);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, $"{method} {path} {JsonSerializer.Serialize(body)}");
        }

        (await AuditCountAsync(id)).ShouldBe(0);
    }

    // ---------------------------------------------------------------- preview and bulk

    [Fact]
    public async Task Preview_ComputesBeforeAndAfterOnExampleRecipes_AndWritesNothing()
    {
        await StartAsync();
        var versionBefore = await VersionAsync(_seed.Suggested);

        using var response = await SendAsync(HttpMethod.Post, $"/products/{_seed.Suggested}/preview?lang=en", new { foodId = _seed.PearFood, unitWeights = new[] { new { unit = "piece", gramsPerUnit = 150m } } });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var body = await TestApp.JsonAsync(response);
        var recipes = body.GetProperty("recipes").EnumerateArray().ToArray();
        recipes.Select(r => r.GetProperty("slug").GetString()).Order().ShouldBe(["nutrition-one", "nutrition-two"]);
        recipes[0].GetProperty("before").GetProperty("linesTotal").GetInt32().ShouldBeGreaterThan(0);
        recipes[0].GetProperty("lines").GetArrayLength().ShouldBeGreaterThan(0);
        (await VersionAsync(_seed.Suggested)).ShouldBe(versionBefore);
        (await AuditCountAsync(_seed.Suggested)).ShouldBe(0);
        (await WithDbAsync(db => db.RecipeNutrition.CountAsync(r => r.IsStale, Token))).ShouldBe(0);
        (await WithDbAsync(db => db.ProductUnitWeights.CountAsync(Token))).ShouldBe(0);
    }

    [Theory]
    [InlineData("both")]
    [InlineData("density")]
    public async Task Preview_BadBodies_Are400(string which)
    {
        await StartAsync();
        object body = which == "both"
            ? new { foodId = _seed.PearFood, noMatch = true }
            : new { densityGPerMl = 9m };

        using var response = await SendAsync(HttpMethod.Post, $"/products/{_seed.Suggested}/preview", body);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Bulk_AMixOfConfirmedNotFoundSkippedAndConflict_EachItsOwnCommitAndAuditRow()
    {
        await StartAsync();
        var missing = Guid.NewGuid();
        var items = new object[]
        {
            new { productId = _seed.Suggested, rowVersion = await VersionAsync(_seed.Suggested) },
            new { productId = _seed.AiNone, rowVersion = await VersionAsync(_seed.AiNone) },
            new { productId = _seed.Confirmed, rowVersion = await VersionAsync(_seed.Confirmed) },
            new { productId = _seed.UnusableSuggested, rowVersion = await VersionAsync(_seed.UnusableSuggested) },
            new { productId = _seed.NoProfile, rowVersion = (string?)null },
            new { productId = _seed.Negligible, rowVersion = Convert.ToBase64String(new byte[8]) },
            new { productId = missing, rowVersion = (string?)null },
        };

        using var response = await SendAsync(HttpMethod.Post, "/products/confirm", new { items });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var body = await TestApp.JsonAsync(response);
        body.GetProperty("confirmed").EnumerateArray().Select(c => (c.GetProperty("productId").GetGuid(), c.GetProperty("status").GetString())).ShouldBe(
            [(_seed.Suggested, "confirmed"), (_seed.AiNone, "noMatch")]);
        body.GetProperty("notFound").EnumerateArray().Select(g => g.GetGuid()).ShouldBe([missing]);
        body.GetProperty("skipped").EnumerateArray().Select(s => (s.GetProperty("productId").GetGuid(), s.GetProperty("reason").GetString())).ShouldBe(
        [
            (_seed.Confirmed, "alreadyReviewed"),
            (_seed.UnusableSuggested, "foodUnusable"),
            (_seed.NoProfile, "notSuggested"),
            (_seed.Negligible, "conflict"),
        ]);
        body.GetProperty("recipesMarkedStale").GetInt32().ShouldBe(2);
        (await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "nutrition.product-reviewed" && a.DetailsJson!.Contains("\"bulk\":true"), Token))).ShouldBe(2);
        (await AuditCountAsync(_seed.Confirmed)).ShouldBe(0);
        (await WithDbAsync(db => db.AuditLogs.CountAsync(a => a.Action == "nutrition.product-reviewed" && a.DetailsJson!.Contains("\"scope\""), Token))).ShouldBe(0);
        var aiNone = await WithDbAsync(db => db.ProductNutritionProfiles.AsNoTracking().SingleAsync(p => p.ProductId == _seed.AiNone, Token));
        (aiNone.MatchStatus, aiNone.MatchMethod, aiNone.ReviewedAt is not null).ShouldBe((NutritionMatchStatus.NoMatch, NutritionMatchMethod.Admin, true));
    }

    [Fact]
    public async Task Bulk_MoreThan100Items_Is400()
    {
        await StartAsync();
        var items = Enumerable.Range(0, 101).Select(_ => new { productId = Guid.NewGuid(), rowVersion = (string?)null }).ToArray();

        using var response = await SendAsync(HttpMethod.Post, "/products/confirm", new { items });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ---------------------------------------------------------------- confirm all (by filter)

    private async Task<JsonElement> ConfirmAllAsync(object body)
    {
        using var response = await SendAsync(HttpMethod.Post, "/products/confirm-all", body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private Task<int> ReviewAuditsAsync(string? scope = null) =>
        WithDbAsync(db => db.AuditLogs.CountAsync(
            a => a.Action == "nutrition.product-reviewed" && a.DetailsJson!.Contains("\"bulk\":true")
                && (scope == null || a.DetailsJson!.Contains("\"scope\":\"" + scope + "\"")),
            Token));

    private Task<(NutritionMatchStatus Status, NutritionMatchMethod? Method, bool Reviewed)> StateAsync(Guid productId) =>
        WithDbAsync(async db =>
        {
            var p = await db.ProductNutritionProfiles.AsNoTracking().SingleAsync(x => x.ProductId == productId, Token);
            return (p.MatchStatus, p.MatchMethod, p.ReviewedAt is not null);
        });

    [Fact]
    public async Task ConfirmAll_Suggested_ConfirmsUsableSuggestionsOnly_AuditsEachAndEndsInOneCall()
    {
        await StartAsync();

        var body = await ConfirmAllAsync(new { scope = "suggested" });

        body.GetProperty("scope").GetString().ShouldBe("suggested");
        body.GetProperty("dryRun").GetBoolean().ShouldBeFalse();
        (body.GetProperty("matched").GetInt32(), body.GetProperty("confirmed").GetInt32(), body.GetProperty("remaining").GetInt32()).ShouldBe((1, 1, 0));
        (body.GetProperty("lowConfidence").GetInt32(), body.GetProperty("unusableFood").GetInt32()).ShouldBe((0, 1));
        body.GetProperty("notFound").GetInt32().ShouldBe(0);
        body.GetProperty("skipped").GetProperty("conflict").GetInt32().ShouldBe(0);
        body.GetProperty("recipesMarkedStale").GetInt32().ShouldBe(2);
        (await StateAsync(_seed.Suggested)).ShouldBe((NutritionMatchStatus.Confirmed, NutritionMatchMethod.Exact, true));
        (await StateAsync(_seed.AiNone)).ShouldBe((NutritionMatchStatus.NoMatch, NutritionMatchMethod.Ai, false));
        (await StateAsync(_seed.UnusableSuggested)).Status.ShouldBe(NutritionMatchStatus.Suggested);
        (await StateAsync(_seed.Confirmed)).Status.ShouldBe(NutritionMatchStatus.Confirmed);
        (await ReviewAuditsAsync("suggested-filter")).ShouldBe(1);
        (await ReviewAuditsAsync()).ShouldBe(1);

        var again = await ConfirmAllAsync(new { scope = "suggested" });
        (again.GetProperty("matched").GetInt32(), again.GetProperty("confirmed").GetInt32(), again.GetProperty("unusableFood").GetInt32()).ShouldBe((0, 0, 1));
    }

    [Fact]
    public async Task ConfirmAll_All_AlsoReviewsUnreviewedNoMatch_ButNeverTouchesReviewedOrUnmatched()
    {
        await StartAsync();

        var body = await ConfirmAllAsync(new { scope = "all" });

        (body.GetProperty("matched").GetInt32(), body.GetProperty("confirmed").GetInt32(), body.GetProperty("remaining").GetInt32()).ShouldBe((2, 2, 0));
        (body.GetProperty("lowConfidence").GetInt32(), body.GetProperty("unusableFood").GetInt32()).ShouldBe((1, 1));
        (await StateAsync(_seed.Suggested)).Status.ShouldBe(NutritionMatchStatus.Confirmed);
        (await StateAsync(_seed.AiNone)).ShouldBe((NutritionMatchStatus.NoMatch, NutritionMatchMethod.Admin, true));
        (await StateAsync(_seed.AdminNone)).ShouldBe((NutritionMatchStatus.NoMatch, NutritionMatchMethod.Admin, true));
        (await StateAsync(_seed.Negligible)).Status.ShouldBe(NutritionMatchStatus.Unmatched);
        (await StateAsync(_seed.UnusableSuggested)).Status.ShouldBe(NutritionMatchStatus.Suggested);
        (await ReviewAuditsAsync("all-filter")).ShouldBe(2);
        (await AuditCountAsync(_seed.Confirmed)).ShouldBe(0);
        (await AuditCountAsync(_seed.AdminNone)).ShouldBe(0);
    }

    [Fact]
    public async Task ConfirmAll_DryRun_IntersectsWithTheQueueFilters_AndWritesNothing()
    {
        await StartAsync();
        async Task<(int Matched, int Low, int Unusable, int Remaining)> DryAsync(Dictionary<string, object?> filter)
        {
            filter["dryRun"] = true;
            var r = await ConfirmAllAsync(filter);
            r.GetProperty("dryRun").GetBoolean().ShouldBeTrue();
            r.GetProperty("confirmed").GetInt32().ShouldBe(0);
            return (r.GetProperty("matched").GetInt32(), r.GetProperty("lowConfidence").GetInt32(), r.GetProperty("unusableFood").GetInt32(), r.GetProperty("remaining").GetInt32());
        }

        static Dictionary<string, object?> F(string scope, string? status = null, string? q = null, string? confidence = null, string? source = null)
        {
            var d = new Dictionary<string, object?> { ["scope"] = scope };
            if (status is not null) d["status"] = status;
            if (q is not null) d["q"] = q;
            if (confidence is not null) d["confidence"] = confidence;
            if (source is not null) d["source"] = source;
            return d;
        }

        (await DryAsync(F("suggested"))).ShouldBe((1, 0, 1, 1));
        (await DryAsync(F("all"))).ShouldBe((2, 1, 1, 2));
        (await DryAsync(F("suggested", status: "confirmed"))).Matched.ShouldBe(0);
        (await DryAsync(F("all", status: "noMatch"))).ShouldBe((1, 1, 0, 1));
        (await DryAsync(F("all", status: "suggested"))).Matched.ShouldBe(1);
        (await DryAsync(F("all", q: "Ghost"))).ShouldBe((1, 1, 0, 1));
        (await DryAsync(F("all", confidence: "low"))).ShouldBe((1, 1, 0, 1));
        (await DryAsync(F("all", source: "usda-sr"))).Matched.ShouldBe(0);
        (await DryAsync(F("suggested", q: "Retired"))).ShouldBe((0, 0, 1, 0));

        (await ReviewAuditsAsync()).ShouldBe(0);
        (await StateAsync(_seed.Suggested)).Status.ShouldBe(NutritionMatchStatus.Suggested);
        (await StateAsync(_seed.AiNone)).ShouldBe((NutritionMatchStatus.NoMatch, NutritionMatchMethod.Ai, false));
    }

    [Fact]
    public async Task ConfirmAll_OnlyUnusableFoods_NeverConfirmsThem_AndEndsInOneCall()
    {
        await StartAsync();

        var body = await ConfirmAllAsync(new { scope = "all", q = "Retired" });

        (body.GetProperty("matched").GetInt32(), body.GetProperty("confirmed").GetInt32(), body.GetProperty("unusableFood").GetInt32(), body.GetProperty("remaining").GetInt32())
            .ShouldBe((0, 0, 1, 0));
        (await StateAsync(_seed.UnusableSuggested)).Status.ShouldBe(NutritionMatchStatus.Suggested);
        (await ReviewAuditsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task ConfirmAll_Limit_SplitsTheWork_MostUsedFirst_UntilRemainingIsZero()
    {
        await StartAsync();

        var first = await ConfirmAllAsync(new { scope = "all", limit = 1 });

        (first.GetProperty("matched").GetInt32(), first.GetProperty("confirmed").GetInt32(), first.GetProperty("remaining").GetInt32()).ShouldBe((2, 1, 1));
        (await StateAsync(_seed.Suggested)).Status.ShouldBe(NutritionMatchStatus.Confirmed);
        (await StateAsync(_seed.AiNone)).ShouldBe((NutritionMatchStatus.NoMatch, NutritionMatchMethod.Ai, false));

        var second = await ConfirmAllAsync(new { scope = "all", limit = 1 });

        (second.GetProperty("matched").GetInt32(), second.GetProperty("confirmed").GetInt32(), second.GetProperty("remaining").GetInt32()).ShouldBe((1, 1, 0));
        (await StateAsync(_seed.AiNone)).ShouldBe((NutritionMatchStatus.NoMatch, NutritionMatchMethod.Admin, true));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"scope\":\"everything\"}")]
    [InlineData("{\"scope\":\"all\",\"limit\":0}")]
    [InlineData("{\"scope\":\"all\",\"limit\":501}")]
    [InlineData("{\"scope\":\"all\",\"status\":\"nope\"}")]
    [InlineData("{\"scope\":\"all\",\"source\":\"Bad Source\"}")]
    public async Task ConfirmAll_BadBodies_Are400_AndWriteNothing(string json)
    {
        await StartAsync();

        using var response = await SendAsync(HttpMethod.Post, "/products/confirm-all", JsonSerializer.Deserialize<JsonElement>(json));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReviewAuditsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task UnitWeight_AddEditConfirmDelete_RoundTrip_AndTheConversionImproves()
    {
        await StartAsync();
        var id = _seed.Suggested;

        using var add = await SendAsync(HttpMethod.Put, $"/products/{id}/unit-weights/piece", new { rowVersion = await VersionAsync(id), gramsPerUnit = 180m });
        var added = await TestApp.JsonAsync(add);
        added.GetProperty("unitWeights").EnumerateArray().Single().GetProperty("status").GetString().ShouldBe("confirmed");
        added.GetProperty("product").GetProperty("needsUnitWeight").GetBoolean().ShouldBeFalse();

        var detail = await GetOkAsync($"{Root}/products/{id}");
        var piece = detail.GetProperty("units").EnumerateArray().Single(u => u.GetProperty("unit").GetString() == "piece");
        piece.GetProperty("conversion").GetProperty("converts").GetBoolean().ShouldBeTrue();
        piece.GetProperty("conversion").GetProperty("gramsPerUnit").GetDecimal().ShouldBe(180m);

        using var delete = await DeleteWeightAsync(id, "piece");
        (await TestApp.JsonAsync(delete)).GetProperty("unitWeights").GetArrayLength().ShouldBe(0);
        (await WithDbAsync(db => db.ProductUnitWeights.CountAsync(Token))).ShouldBe(0);
    }

    // ---------------------------------------------------------------- default amount per line

    [Fact]
    public async Task DefaultAmount_SetChangeClear_Audits_MarksStale_AndFeedsPreviewRecipeViewAndStats()
    {
        await StartAsync();
        var id = _seed.Suggested;
        await WithDbAsync(async db =>
        {
            db.RecipeIngredients.Add(new FridgeFork.Domain.Recipes.RecipeIngredient { RecipeId = _seed.RecipeOne, ProductId = id, Position = 5, Quantity = Quantity.ToTaste });
            await db.SaveChangesAsync(Token);
            return 0;
        });
        var statsBefore = await GetOkAsync($"{Root}/stats");

        // Preview "after" shows the line as assumed; nothing is stored.
        using var preview = await SendAsync(HttpMethod.Post, $"/products/{id}/preview?lang=en", new { defaultAmountGrams = 30m });
        preview.StatusCode.ShouldBe(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync(Token));
        var assumed = (await TestApp.JsonAsync(preview)).GetProperty("recipes").EnumerateArray()
            .Single(r => r.GetProperty("slug").GetString() == "nutrition-one")
            .GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("position").GetInt32() == 5);
        assumed.GetProperty("before").GetProperty("reason").GetString().ShouldBe("noAmount");
        assumed.GetProperty("after").GetProperty("outcome").GetString().ShouldBe("calculated");
        assumed.GetProperty("after").GetProperty("path").GetString().ShouldBe("defaultAmount");
        assumed.GetProperty("after").GetProperty("quality").GetString().ShouldBe("assumed");
        assumed.GetProperty("after").GetProperty("grams").GetDecimal().ShouldBe(30m);
        (await AuditCountAsync(id)).ShouldBe(0);

        // Set.
        var seen = await VersionAsync(id);
        using var set = await SendAsync(HttpMethod.Put, $"/products/{id}/default-amount", new { rowVersion = seen, defaultAmountGrams = 30m });
        set.StatusCode.ShouldBe(HttpStatusCode.OK, await set.Content.ReadAsStringAsync(Token));
        var setBody = await TestApp.JsonAsync(set);
        setBody.GetProperty("product").GetProperty("profile").GetProperty("defaultAmountGrams").GetDecimal().ShouldBe(30m);
        setBody.GetProperty("product").GetProperty("rowVersion").GetString().ShouldNotBe(seen);
        setBody.GetProperty("recipesMarkedStale").GetInt32().ShouldBe(2);
        (await WithDbAsync(db => db.ProductNutritionProfiles.AsNoTracking().Where(p => p.ProductId == id).Select(p => p.DefaultAmountGrams).SingleAsync(Token))).ShouldBe(30m);
        (await WithDbAsync(db => db.RecipeNutrition.CountAsync(r => r.IsStale, Token))).ShouldBe(2);

        // A stale version is rejected and writes nothing.
        using var stale = await SendAsync(HttpMethod.Put, $"/products/{id}/default-amount", new { rowVersion = seen, defaultAmountGrams = 99m });
        await stale.ShouldBeProblemAsync(HttpStatusCode.PreconditionFailed, "precondition-failed");
        (await AuditCountAsync(id)).ShouldBe(1);

        // Change.
        using var change = await SendAsync(HttpMethod.Put, $"/products/{id}/default-amount", new { rowVersion = await VersionAsync(id), defaultAmountGrams = 45.25m });
        (await TestApp.JsonAsync(change)).GetProperty("product").GetProperty("profile").GetProperty("defaultAmountGrams").GetDecimal().ShouldBe(45.25m);

        // The admin recipe view lists the assumed line (and only for the recipe that has one); stats count it as convertible.
        var view = await GetOkAsync($"{Root}/recipes/{_seed.RecipeOne}");
        var line = view.GetProperty("assumedLines").EnumerateArray().ShouldHaveSingleItem();
        (line.GetProperty("position").GetInt32(), line.GetProperty("productId").GetGuid(), line.GetProperty("quality").GetString()).ShouldBe((5, id, "assumed"));
        line.GetProperty("grams").GetDecimal().ShouldBe(45.3m);
        line.GetProperty("outcome").GetString().ShouldBe("calculated");
        (await GetOkAsync($"{Root}/recipes/{_seed.RecipeTwo}")).GetProperty("assumedLines").GetArrayLength().ShouldBe(0);
        var statsAfter = await GetOkAsync($"{Root}/stats");
        statsAfter.GetProperty("convertibleLines").GetInt32().ShouldBe(statsBefore.GetProperty("convertibleLines").GetInt32() + 1);
        statsAfter.GetProperty("noAmountLines").GetInt32().ShouldBe(statsBefore.GetProperty("noAmountLines").GetInt32() - 1);

        // Clear.
        using var clear = await SendAsync(HttpMethod.Put, $"/products/{id}/default-amount", new { rowVersion = await VersionAsync(id), defaultAmountGrams = (decimal?)null });
        clear.StatusCode.ShouldBe(HttpStatusCode.OK, await clear.Content.ReadAsStringAsync(Token));
        (await TestApp.JsonAsync(clear)).GetProperty("product").GetProperty("profile").GetProperty("defaultAmountGrams").ValueKind.ShouldBe(JsonValueKind.Null);
        (await GetOkAsync($"{Root}/recipes/{_seed.RecipeOne}")).GetProperty("assumedLines").GetArrayLength().ShouldBe(0);

        var audits = await WithDbAsync(db => db.AuditLogs.AsNoTracking().Where(a => a.Action == "nutrition.product-reviewed" && a.TargetId == id.ToString()).Select(a => a.DetailsJson).ToListAsync(Token));
        audits.Count.ShouldBe(3);
        audits.ShouldAllBe(d => d!.Contains("\"change\":\"default-amount\""));
    }

    [Fact]
    public async Task RecipeView_AssumedLines_IncludePortionAndFryingLines_WithTheirPath()
    {
        await StartAsync();
        var id = _seed.Suggested;
        await WithDbAsync(async db =>
        {
            // The suggested product is now a fat bought whole: 175 g a serving, oil density 0.9.
            await db.ProductNutritionProfiles.Where(p => p.ProductId == id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.PortionGramsPerServing, 175m).SetProperty(p => p.DensityGPerMl, 0.9m).SetProperty(p => p.DensitySource, DensitySource.Admin), Token);
            await db.FoodNutrition.Where(f => f.Id == _seed.AppleFood).ExecuteUpdateAsync(s => s.SetProperty(f => f.FatG, 100m), Token);
            db.RecipeIngredients.Add(new FridgeFork.Domain.Recipes.RecipeIngredient { RecipeId = _seed.RecipeOne, ProductId = id, Position = 5, Quantity = Quantity.Of(1m, Unit.Litre) });
            await db.SaveChangesAsync(Token);
            return 0;
        });

        var view = await GetOkAsync($"{Root}/recipes/{_seed.RecipeOne}");

        var lines = view.GetProperty("assumedLines").EnumerateArray().OrderBy(l => l.GetProperty("position").GetInt32()).ToList();
        lines.Count.ShouldBe(2);
        lines[0].GetProperty("position").GetInt32().ShouldBe(1);
        lines[0].GetProperty("path").GetString().ShouldBe("portionPerServing");
        lines[0].GetProperty("grams").GetDecimal().ShouldBe(350m); // 2 servings x 175 g, whatever the piece count
        lines[0].GetProperty("quality").GetString().ShouldBe("assumed");
        lines[1].GetProperty("position").GetInt32().ShouldBe(5);
        lines[1].GetProperty("path").GetString().ShouldBe("fryingOilPerServing");
        lines[1].GetProperty("grams").GetDecimal().ShouldBe(45m); // 2 servings x 25 ml x 0.9
    }

    [Fact]
    public async Task DefaultAmount_CreatesAProfileWhenNone_404ForUnknown_400ForBadValues()
    {
        await StartAsync();

        using var created = await SendAsync(HttpMethod.Put, $"/products/{_seed.NoProfile}/default-amount", new { rowVersion = (string?)null, defaultAmountGrams = 20m });
        created.StatusCode.ShouldBe(HttpStatusCode.OK, await created.Content.ReadAsStringAsync(Token));
        var product = (await TestApp.JsonAsync(created)).GetProperty("product");
        product.GetProperty("hasProfile").GetBoolean().ShouldBeTrue();
        product.GetProperty("profile").GetProperty("defaultAmountGrams").GetDecimal().ShouldBe(20m);
        product.GetProperty("profile").GetProperty("status").GetString().ShouldBe("unmatched");
        (await AuditCountAsync(_seed.NoProfile)).ShouldBe(1);

        using var unknown = await SendAsync(HttpMethod.Put, $"/products/{Guid.NewGuid()}/default-amount", new { rowVersion = (string?)null, defaultAmountGrams = 20m });
        unknown.StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var version = await VersionAsync(_seed.Suggested);
        foreach (var bad in new[] { 0.09m, 1000.01m, 12.345m })
        {
            using var response = await SendAsync(HttpMethod.Put, $"/products/{_seed.Suggested}/default-amount", new { rowVersion = version, defaultAmountGrams = bad });
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, bad.ToString());
        }

        using var badVersion = await SendAsync(HttpMethod.Put, $"/products/{_seed.Suggested}/default-amount", new { rowVersion = "%%", defaultAmountGrams = 5m });
        badVersion.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using var badPreview = await SendAsync(HttpMethod.Post, $"/products/{_seed.Suggested}/preview", new { defaultAmountGrams = 0.09m });
        badPreview.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await AuditCountAsync(_seed.Suggested)).ShouldBe(0);
    }
}

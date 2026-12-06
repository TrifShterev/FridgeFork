using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Ai;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Ai;

/// <summary>
/// SuperAdmin → AI Management, part 1: who may call the 16 routes, the one-time seeding from the effective configuration, the global
/// settings and the kill switch (a user recipe is saved untranslated, a fridge scan answers 503). Zero real AI calls: the provider is Fake.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class AdminAiAccessAndSettingsApiTests(SqlServerFixture database) : AdminAiTestBase(database)
{
    private static readonly Guid Nothing = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>All 16 routes, with placeholder ids and bodies (authorization runs before binding and before the handler).</summary>
    private static (HttpMethod Method, string Path, object? Body)[] Routes() =>
    [
        (HttpMethod.Get, AiUrl + "/overview", null),
        (HttpMethod.Put, AiUrl + "/settings", new { aiEnabled = true }),
        (HttpMethod.Get, FeaturesUrl, null),
        (HttpMethod.Get, FeaturesUrl + "/translate-recipes", null),
        (HttpMethod.Put, FeaturesUrl + "/translate-recipes", new { enabled = true }),
        (HttpMethod.Post, FeaturesUrl + "/translate-recipes/check", new { enabled = true, primaryModelId = Nothing }),
        (HttpMethod.Get, ModelsUrl, null),
        (HttpMethod.Post, ModelsUrl, new { slug = Mistral }),
        (HttpMethod.Patch, $"{ModelsUrl}/{Nothing}", new { enabled = false }),
        (HttpMethod.Delete, $"{ModelsUrl}/{Nothing}", null),
        (HttpMethod.Post, $"{ModelsUrl}/{Nothing}/refresh", null),
        (HttpMethod.Post, $"{ModelsUrl}/{Nothing}/tests", new { featureKey = "translate-recipes" }),
        (HttpMethod.Get, $"{ModelsUrl}/{Nothing}/tests", null),
        (HttpMethod.Get, AiUrl + "/catalogue", null),
        (HttpMethod.Get, AiUrl + "/usage", null),
        (HttpMethod.Get, AiUrl + "/usage/errors", null),
    ];

    [Fact]
    public async Task EveryRoute_Is401ForGuests_And403ForUsersProsPremiumsAndAdmins()
    {
        await StartAiAsync();
        var tokens = new Dictionary<string, string>
        {
            ["user"] = (await SignInAtAsync(RoleLevel.User)).Token,
            ["pro"] = (await SignInAtAsync(RoleLevel.Pro)).Token,
            ["premium"] = (await SignInAtAsync(RoleLevel.Premium)).Token,
            ["admin"] = (await SignInAtAsync(RoleLevel.Admin)).Token,
        };

        Routes().Length.ShouldBe(16);
        foreach (var (method, path, body) in Routes())
        {
            using var guest = await SendAsync(method, path, null, body);
            guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"{method} {path} as guest");
            foreach (var (who, token) in tokens)
            {
                using var response = await SendAsync(method, path, token, body);
                response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {path} as {who}");
            }
        }

        // Nothing was seeded by those refusals.
        (await ConfigRowsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task ASuperAdminWithoutAnAuthenticator_GetsNoSession_SoTheChallengeTokenOpensNothing()
    {
        await StartAiAsync();
        var unenrolled = await App.CreateUserAsync(Roles.Admin, enrolled: false);
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<FridgeFork.Infrastructure.Persistence.ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.RoleManager<Microsoft.AspNetCore.Identity.IdentityRole<Guid>>>();
            if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
            {
                (await roles.CreateAsync(new Microsoft.AspNetCore.Identity.IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
            }

            (await users.AddToRoleAsync((await users.FindByIdAsync(unenrolled.Id.ToString()))!, Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        }

        using var login = await App.LoginRawAsync(unenrolled.Email, unenrolled.Password);
        var json = await TestApp.JsonAsync(login);
        json.GetProperty("status").GetString().ShouldBe("enrolmentRequired");
        json.GetProperty("session").ValueKind.ShouldBe(JsonValueKind.Null);
        var challenge = json.GetProperty("challenge").GetProperty("token").GetString()!;

        foreach (var (method, path, body) in Routes())
        {
            using var response = await SendAsync(method, path, challenge, body);
            response.StatusCode.ShouldBeOneOf([HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden], $"{method} {path}");
        }

        (await ConfigRowsAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task ASuperAdminWithTheAuthenticator_Gets2xxOnEveryRoute_AndNoStore()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();
        var feature = await FeatureAsync(token, "classify-products");
        var added = await AddModelAsync(token, Mistral);
        var modelId = added.GetProperty("id").GetGuid();
        var overview = await GetJsonAsync(AiUrl + "/overview", token);

        var calls = new (HttpMethod Method, string Path, object? Body, HttpStatusCode Status)[]
        {
            (HttpMethod.Get, AiUrl + "/overview", null, HttpStatusCode.OK),
            (HttpMethod.Put, AiUrl + "/settings", SettingsBody(overview.GetProperty("settings")), HttpStatusCode.OK),
            (HttpMethod.Get, FeaturesUrl, null, HttpStatusCode.OK),
            (HttpMethod.Get, FeaturesUrl + "/classify-products", null, HttpStatusCode.OK),
            (HttpMethod.Put, FeaturesUrl + "/classify-products", FeatureBody(feature), HttpStatusCode.OK),
            (HttpMethod.Post, FeaturesUrl + "/classify-products/check", new { enabled = true, primaryModelId = modelId }, HttpStatusCode.OK),
            (HttpMethod.Get, ModelsUrl, null, HttpStatusCode.OK),
            (HttpMethod.Post, $"{ModelsUrl}/{modelId}/refresh", null, HttpStatusCode.OK),
            (HttpMethod.Post, $"{ModelsUrl}/{modelId}/tests", new { featureKey = "classify-products" }, HttpStatusCode.OK),
            (HttpMethod.Get, $"{ModelsUrl}/{modelId}/tests", null, HttpStatusCode.OK),
            (HttpMethod.Get, AiUrl + "/catalogue", null, HttpStatusCode.OK),
            (HttpMethod.Get, AiUrl + "/usage", null, HttpStatusCode.OK),
            (HttpMethod.Get, AiUrl + "/usage/errors", null, HttpStatusCode.OK),
        };

        foreach (var (method, path, body, status) in calls)
        {
            using var response = await SendAsync(method, path, token, body);
            response.StatusCode.ShouldBe(status, $"{method} {path}: {await response.Content.ReadAsStringAsync(Token)}");
            response.Header("Cache-Control").ShouldNotBeNull($"{method} {path}").ShouldContain("no-store", Case.Insensitive);
        }

        // The last two need the model's current rowVersion (the refresh and the test bumped it).
        var current = await ModelBySlugAsync(token, Mistral);
        using (var patch = await SendAsync(HttpMethod.Patch, $"{ModelsUrl}/{modelId}", token, new { displayName = "Mistral renamed", rowVersion = current.GetProperty("rowVersion").GetString() }))
        {
            patch.StatusCode.ShouldBe(HttpStatusCode.OK, await patch.Content.ReadAsStringAsync(Token));
            patch.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store", Case.Insensitive);
        }

        using (var delete = await SendAsync(HttpMethod.Delete, $"{ModelsUrl}/{modelId}", token))
        {
            delete.StatusCode.ShouldBe(HttpStatusCode.NoContent);
            delete.Header("Cache-Control").ShouldNotBeNull().ShouldContain("no-store", Case.Insensitive);
        }

        // POST /models (201) above plus these 15 calls cover all 16 routes.
        (await ModelBySlugOrNullAsync(token, Mistral)).ShouldBeNull();
    }

    private async Task<JsonElement?> ModelBySlugOrNullAsync(string token, string slug) =>
        (await ModelsAsync(token)).GetProperty("items").EnumerateArray().Cast<JsonElement?>().FirstOrDefault(m => m!.Value.GetProperty("slug").GetString() == slug);

    private static object SettingsBody(JsonElement settings) => new Dictionary<string, object?>
    {
        ["aiEnabled"] = settings.GetProperty("aiEnabled").GetBoolean(),
        ["requestsPerMinute"] = settings.GetProperty("requestsPerMinute"),
        ["maxRequestsPerDay"] = settings.GetProperty("maxRequestsPerDay"),
        ["maxRetryAttempts"] = settings.GetProperty("maxRetryAttempts"),
        ["retryBaseDelayMs"] = settings.GetProperty("retryBaseDelayMs"),
        ["maxRetryDelayMs"] = settings.GetProperty("maxRetryDelayMs"),
        ["attemptTimeoutMs"] = settings.GetProperty("attemptTimeoutMs"),
        ["totalTimeoutMs"] = settings.GetProperty("totalTimeoutMs"),
        ["temperature"] = settings.GetProperty("temperature"),
        ["maxOutputTokens"] = settings.GetProperty("maxOutputTokens"),
        ["bulkMaxOutputTokens"] = settings.GetProperty("bulkMaxOutputTokens"),
        ["structuredOutputs"] = settings.GetProperty("structuredOutputs").GetBoolean(),
    };

    // ---------------------------------------------------------------- seeding

    [Fact]
    public async Task TheFirstOverview_SeedsOnceFromTheOverriddenConfiguration_WithOneAuditRow_AndNeverShowsTheKey()
    {
        const string key = "sk-or-test-not-a-secret-0123456789";
        await StartAiAsync(Settings(
            ("Ai:OpenRouter:InstantModel", "vendor/instant-x"),
            ("Ai:OpenRouter:VisionModel", "vendor/vision-x"),
            ("Ai:OpenRouter:Temperature", "0.7"),
            ("Ai:OpenRouter:ApiKey", key)));
        var token = await SuperAdminAsync();

        using var response = await SendAsync(HttpMethod.Get, AiUrl + "/overview", token);
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        var overview = JsonDocument.Parse(text).RootElement;

        overview.GetProperty("provider").GetString().ShouldBe("Fake");
        overview.GetProperty("realCalls").GetBoolean().ShouldBeFalse();
        overview.GetProperty("apiKeyConfigured").GetBoolean().ShouldBeTrue();
        overview.GetProperty("aiEnabled").GetBoolean().ShouldBeTrue();
        overview.GetProperty("settings").GetProperty("temperature").GetDouble().ShouldBe(0.7);
        overview.GetProperty("featureCount").GetInt32().ShouldBe(AiFeatureKeys.All.Count);
        overview.GetProperty("configVersion").GetInt64().ShouldBe(1);
        text.ShouldNotContain(key);

        (await FeatureAsync(token, "translate-recipes")).GetProperty("primary").GetProperty("slug").GetString().ShouldBe("vendor/instant-x");
        (await FeatureAsync(token, "detect-fridge-products")).GetProperty("primary").GetProperty("slug").GetString().ShouldBe("vendor/vision-x");
        (await AuditRowsAsync("ai.config.seeded")).Count.ShouldBe(1);
        (await AuditRowsAsync("ai.config.seeded"))[0].ActorId.ShouldBeNull();
    }

    [Fact]
    public async Task TheSeed_HoldsTheShippedDefaults_InTheFeatureList()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();

        var list = await GetJsonAsync(FeaturesUrl, token);

        list.GetProperty("aiEnabled").GetBoolean().ShouldBeTrue();
        var items = list.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("key").GetString()!);
        items.Count.ShouldBe(AiFeatureKeys.All.Count);
        string Primary(string k) => items[k].GetProperty("primary").GetProperty("slug").GetString()!;
        string? Fallback(string k) => items[k].TryGetProperty("fallback", out var f) && f.ValueKind == JsonValueKind.Object ? f.GetProperty("slug").GetString() : null;

        foreach (var key in new[] { "translate-recipes", "translate-products", "translate-user-recipe", "classify-recipes", "classify-products", "classify-product-diets", "classify-recipe-diets", "pick-recipe-photo", "structure-recipes", "draft-shop-hints" })
        {
            (Primary(key), Fallback(key)).ShouldBe((Gemma, Luna), key);
        }

        (Primary("detect-fridge-products"), Fallback("detect-fridge-products")).ShouldBe((Gemini, Gemma));
        (Primary("bulk-translate"), Fallback("bulk-translate")).ShouldBe((LunaBatch, Gemma));
        (Primary("bulk-shop-hints"), Fallback("bulk-shop-hints")).ShouldBe((LunaBatch, Gemma));
        items["web-recipe-search"].GetProperty("enabled").GetBoolean().ShouldBeFalse();
        items.Values.Where(i => i.GetProperty("key").GetString() != "web-recipe-search").ShouldAllBe(i => i.GetProperty("enabled").GetBoolean() && i.GetProperty("existing").GetBoolean());
    }

    [Fact]
    public async Task AfterSeeding_ChangingTheConfiguration_NeitherReseedsNorOverwritesTheRows()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();
        await GetJsonAsync(AiUrl + "/overview", token);
        var before = await ConfigRowsAsync();

        // The options an operator might change later are only seed values: the managed rows win.
        await using (var scope = App.Factory.Services.CreateAsyncScope())
        {
            var options = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<FridgeFork.Infrastructure.Ai.AiOptions>>().Value;
            options.OpenRouter.InstantModel = "vendor/changed-later";
        }

        await GetJsonAsync(AiUrl + "/overview", token);
        await GetJsonAsync(FeaturesUrl, token);

        (await ConfigRowsAsync()).ShouldBe(before);
        (await FeatureAsync(token, "translate-recipes")).GetProperty("primary").GetProperty("slug").GetString().ShouldBe(Gemma);
        (await AuditRowsAsync("ai.config.seeded")).Count.ShouldBe(1);
    }

    // ---------------------------------------------------------------- settings and the kill switch

    [Fact]
    public async Task APutOnSettings_WritesOneAuditRow_WithTheChangedFieldsOnly()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();
        var settings = (await GetJsonAsync(AiUrl + "/overview", token)).GetProperty("settings");
        var body = (Dictionary<string, object?>)SettingsBody(settings);
        body["requestsPerMinute"] = 37;
        body["temperature"] = 0.5;

        var saved = await OkAsync(HttpMethod.Put, AiUrl + "/settings", token, body);

        saved.GetProperty("requestsPerMinute").GetInt32().ShouldBe(37);
        var audit = (await AuditRowsAsync("ai.settings.update")).ShouldHaveSingleItem();
        audit.DetailsJson.ShouldNotBeNull().ShouldContain("requestsPerMinute");
        audit.DetailsJson.ShouldContain("temperature");
        audit.DetailsJson.ShouldNotContain("maxRetryAttempts");
        audit.DetailsJson.ShouldNotContain("aiEnabled");
        audit.DetailsJson.Length.ShouldBeLessThanOrEqualTo(4000);
        (await GetJsonAsync(AiUrl + "/overview", token)).GetProperty("configVersion").GetInt64().ShouldBe(2);
    }

    [Fact]
    public async Task InvalidSettings_Are400WithTheFieldNames()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();
        var body = (Dictionary<string, object?>)SettingsBody((await GetJsonAsync(AiUrl + "/overview", token)).GetProperty("settings"));
        body["requestsPerMinute"] = 0;
        body["temperature"] = 3;

        using var response = await SendAsync(HttpMethod.Put, AiUrl + "/settings", token, body);

        var fields = await response.ShouldBeValidationProblemAsync();
        fields.ShouldContain(f => f.Equals("requestsPerMinute", StringComparison.OrdinalIgnoreCase));
        fields.ShouldContain(f => f.Equals("temperature", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task TheKillSwitch_SavesAUserRecipeUntranslated_AndAnswersAScan503()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();
        var author = await SignInAtAsync(RoleLevel.Pro);
        var overview = await GetJsonAsync(AiUrl + "/overview", token);
        var body = (Dictionary<string, object?>)SettingsBody(overview.GetProperty("settings"));
        body["aiEnabled"] = false;
        (await OkAsync(HttpMethod.Put, AiUrl + "/settings", token, body)).GetProperty("aiEnabled").GetBoolean().ShouldBeFalse();
        var callsBefore = AiCalls;

        using var recipe = await App.PostAsync("/api/v1/me/recipes", UserRecipeBody("Kill switch soup"), author.Token);
        using var scan = await ScanAsync(author.Token, Jpeg(64, 64));

        recipe.StatusCode.ShouldBe(HttpStatusCode.Created, await recipe.Content.ReadAsStringAsync(Token));
        var created = await TestApp.JsonAsync(recipe);
        created.GetProperty("title").GetString().ShouldBe("Kill switch soup");
        ProblemAssertionsExtra.TranslationsOf(created).ShouldBe(["en"]);
        var problem = await scan.ShouldBeProblemAsync(HttpStatusCode.ServiceUnavailable, "scan-unavailable");
        problem.GetProperty("code").GetString().ShouldBe("scan-unavailable");
        AiCalls.ShouldBe(callsBefore);
        (await UsageRowsAsync()).ShouldAllBe(r => r.Outcome == AiCallOutcome.Disabled || r.Tier == AiCallTier.Test);
    }

    [Fact]
    public async Task TurningTheKillSwitchOffAgain_ServesAiCallsAgain()
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();
        var author = await SignInAtAsync(RoleLevel.Pro);
        var settings = (await GetJsonAsync(AiUrl + "/overview", token)).GetProperty("settings");
        var off = (Dictionary<string, object?>)SettingsBody(settings);
        off["aiEnabled"] = false;
        await OkAsync(HttpMethod.Put, AiUrl + "/settings", token, off);
        using (var blocked = await ScanAsync(author.Token, Jpeg(64, 64)))
        {
            blocked.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        }

        var on = (Dictionary<string, object?>)SettingsBody(settings);
        await OkAsync(HttpMethod.Put, AiUrl + "/settings", token, on);

        using var scan = await ScanAsync(author.Token, Jpeg(64, 64));
        scan.StatusCode.ShouldBe(HttpStatusCode.OK, await scan.Content.ReadAsStringAsync(Token));
    }

    private static object UserRecipeBody(string title) => new
    {
        lang = "en",
        title,
        description = (string?)null,
        baseServings = 2,
        minutes = 20,
        prepMinutes = (int?)null,
        cookMinutes = (int?)null,
        difficulty = (string?)null,
        course = "starter",
        cuisine = (string?)null,
        ingredients = new[]
        {
            new { productId = ShoppingList.ShoppingSeed.Tomato, quantity = new { unit = "gram", amount = 300 }, isOptional = false, note = (string?)null },
        },
        steps = new[] { "Cook it." },
        visibility = "private",
    };
}

internal static class ProblemAssertionsExtra
{
    /// <summary>The language codes a created user recipe answer lists (its own text plus any translation that was produced).</summary>
    public static string[] TranslationsOf(JsonElement recipe)
    {
        foreach (var name in new[] { "languages", "translations" })
        {
            if (recipe.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array)
            {
                return [.. list.EnumerateArray().Select(l => l.ValueKind == JsonValueKind.String ? l.GetString()! : l.GetProperty("lang").GetString()!)];
            }
        }

        return [];
    }
}

using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.Scans;
using FridgeFork.Domain.Ai;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Ai;

/// <summary>
/// The plumbing of the SuperAdmin AI Management tests: the API over the shopping catalogue with the FAKE AI (no real call is ever
/// made), a SuperAdmin session, JSON helpers for the <c>/admin/ai</c> routes and the AI tables. Concrete classes carry
/// a <c>[Collection(DatabaseCollection.A)]</c> + <c>[Trait("DbGroup", "A")]</c> + <c>[Trait("Category", "Database")]</c> themselves.
/// </summary>
public abstract class AdminAiTestBase(SqlServerFixture database) : ScanTestBase(database)
{
    protected const string AiUrl = "/api/v1/admin/ai";
    protected const string FeaturesUrl = AiUrl + "/features";
    protected const string ModelsUrl = AiUrl + "/models";

    protected const string Gemma = "google/gemma-4-31b-it";
    protected const string Luna = "openai/gpt-6-luna-pro";
    protected const string LunaBatch = "openai/gpt-6-luna-pro:batch";
    protected const string Gemini = "google/gemini-3.5-flash-lite";
    protected const string Mistral = "mistralai/mistral-large-3";

    protected Task StartAiAsync(IReadOnlyDictionary<string, string?>? settings = null) => StartScansAsync(settings);

    protected async Task<string> SuperAdminAsync() => (await SignInAtAsync(RoleLevel.SuperAdmin)).Token;

    // ---------------------------------------------------------------- calls

    protected Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, object? body = null) =>
        App.SendAsync(method, path, body, token);

    protected async Task<JsonElement> OkAsync(HttpMethod method, string path, string token, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await SendAsync(method, path, token, body);
        response.StatusCode.ShouldBe(expected, $"{method} {path}: {await response.Content.ReadAsStringAsync(Token)}");
        return response.Content.Headers.ContentLength == 0 || response.StatusCode == HttpStatusCode.NoContent
            ? default
            : await TestApp.JsonAsync(response);
    }

    protected Task<JsonElement> GetJsonAsync(string path, string token) => OkAsync(HttpMethod.Get, path, token);

    protected async Task<JsonElement> FeatureAsync(string token, string key) =>
        (await GetJsonAsync($"{FeaturesUrl}/{key}", token)).GetProperty("feature");

    protected async Task<JsonElement> ModelsAsync(string token) => await GetJsonAsync(ModelsUrl, token);

    protected async Task<JsonElement> ModelBySlugAsync(string token, string slug) =>
        (await ModelsAsync(token)).GetProperty("items").EnumerateArray().Single(m => m.GetProperty("slug").GetString() == slug);

    protected async Task<Guid> ModelIdAsync(string token, string slug) => (await ModelBySlugAsync(token, slug)).GetProperty("id").GetGuid();

    /// <summary>POST /models for a slug of the fake catalogue (asserts 201) and returns the model.</summary>
    protected Task<JsonElement> AddModelAsync(string token, string slug, string? displayName = null) =>
        OkAsync(HttpMethod.Post, ModelsUrl, token, new { slug, displayName }, HttpStatusCode.Created);

    protected Task<JsonElement> TestModelAsync(string token, Guid modelId, string featureKey) =>
        OkAsync(HttpMethod.Post, $"{ModelsUrl}/{modelId}/tests", token, new { featureKey });

    /// <summary>The PUT body of a feature as it is now, with edits applied by <paramref name="edit"/>.</summary>
    protected static Dictionary<string, object?> FeatureBody(JsonElement feature, Action<Dictionary<string, object?>>? edit = null)
    {
        var parameters = feature.GetProperty("parameters");
        var body = new Dictionary<string, object?>
        {
            ["enabled"] = feature.GetProperty("enabled").GetBoolean(),
            ["primaryModelId"] = feature.GetProperty("primary").GetProperty("id").GetGuid(),
            ["fallbackModelId"] = feature.TryGetProperty("fallback", out var fallback) && fallback.ValueKind == JsonValueKind.Object ? fallback.GetProperty("id").GetGuid() : null,
            ["attemptTimeoutMs"] = Raw(parameters, "attemptTimeoutMs"),
            ["totalTimeoutMs"] = Raw(parameters, "totalTimeoutMs"),
            ["maxRetries"] = Raw(parameters, "maxRetries"),
            ["transientRetries"] = Raw(parameters, "transientRetries"),
            ["temperature"] = Raw(parameters, "temperature"),
            ["maxOutputTokens"] = Raw(parameters, "maxOutputTokens"),
            ["structuredOutputs"] = parameters.GetProperty("structuredOutputs").GetBoolean(),
            ["imageFirst"] = parameters.GetProperty("imageFirst").GetBoolean(),
            ["dataCollectionDeny"] = parameters.GetProperty("dataCollectionDeny").GetBoolean(),
            ["rowVersion"] = feature.GetProperty("rowVersion").GetString(),
        };
        edit?.Invoke(body);
        return body;
    }

    private static object? Raw(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    protected Task<HttpResponseMessage> PutFeatureAsync(string token, string key, object body) =>
        SendAsync(HttpMethod.Put, $"{FeaturesUrl}/{key}", token, body);

    protected static async Task<JsonElement> ProblemOfAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(status, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    // ---------------------------------------------------------------- the AI tables

    protected Task<List<AuditAction>> AuditRowsAsync(string action) =>
        WithDbAsync(async db => (await db.AuditLogs.AsNoTracking().Where(a => a.Action == action).OrderBy(a => a.Id).ToListAsync(Token))
            .Select(a => new AuditAction(a.Action, a.DetailsJson, a.ActorId)).ToList());

    protected sealed record AuditAction(string Action, string? DetailsJson, Guid? ActorId);

    protected Task<List<AiCallLog>> UsageRowsAsync(string? featureKey = null) =>
        WithDbAsync(db => db.AiCallLogs.AsNoTracking()
            .Where(l => featureKey == null || l.FeatureKey == featureKey)
            .OrderBy(l => l.CreatedAt).ThenBy(l => l.Id)
            .ToListAsync(Token));

    protected Task<int> ConfigRowsAsync() =>
        WithDbAsync(db => db.AiModels.CountAsync(Token));
}

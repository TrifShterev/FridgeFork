using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Domain.Ai;

namespace FridgeFork.Api.IntegrationTests.Ai;

/// <summary>
/// SuperAdmin → AI Management, usage: the aggregates and error list of <c>GET /admin/ai/usage</c> and <c>/usage/errors</c> over rows
/// written straight into <c>AiCallLogs</c> (the recorder itself is covered by <c>AiStoresTests</c>): grouping, totals, the 30-day
/// default, day boundaries, filters, range errors, the error list order and take limits.
/// </summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class AdminAiUsageApiTests(SqlServerFixture database) : AdminAiTestBase(database)
{
    private const string UsageUrl = AiUrl + "/usage";

    private static DateTimeOffset Today => new(DateTime.UtcNow.Date, TimeSpan.Zero);

    private static string Day(DateTimeOffset d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static AiCallLog Log(DateTimeOffset at, string feature = "translate-recipes", string model = Gemma, AiCallOutcome outcome = AiCallOutcome.Success,
        AiCallTier tier = AiCallTier.Primary, decimal cost = 0.1m, int latency = 100, int? status = null) =>
        new()
        {
            CreatedAt = at,
            FeatureKey = feature,
            Mode = AiExecutionMode.Sync,
            Tier = tier,
            RequestedModel = model,
            Outcome = outcome,
            HttpStatus = status,
            PromptTokens = 10,
            CompletionTokens = 5,
            CostUsd = cost,
            LatencyMs = latency,
            ItemCount = 1,
            Source = AiCallSource.Api,
        };

    private Task SeedAsync(params AiCallLog[] logs) =>
        WithDbAsync(async db =>
        {
            db.AiCallLogs.AddRange(logs);
            await db.SaveChangesAsync(Token);
            return 0;
        });

    private async Task<(string Token, JsonElement Usage)> UsageAsync(string query = "")
    {
        var token = await SuperAdminAsync();
        return (token, await GetJsonAsync(UsageUrl + query, token));
    }

    [Fact]
    public async Task WithoutRows_TheDefaultIsThirtyDays_AndEverythingIsZero()
    {
        await StartAiAsync();

        var (_, usage) = await UsageAsync();

        usage.GetProperty("groupBy").GetString().ShouldBe("day");
        usage.GetProperty("to").GetString().ShouldBe(Day(Today));
        usage.GetProperty("from").GetString().ShouldBe(Day(Today.AddDays(-29)));
        usage.GetProperty("rows").GetArrayLength().ShouldBe(0);
        usage.GetProperty("totals").GetProperty("calls").GetInt64().ShouldBe(0);
    }

    [Fact]
    public async Task Rows_AreGroupedByDayFeatureAndModel_WithTotalsAndRates()
    {
        await StartAiAsync();
        var d = Today.AddDays(-3);
        await SeedAsync(
            Log(d.AddHours(1), "classify-products", Gemma, cost: 0.1m, latency: 100),
            Log(d.AddHours(2), "classify-products", Gemma, AiCallOutcome.HttpError, cost: 0.2m, latency: 300, status: 503),
            Log(d.AddDays(1).AddHours(1), "translate-recipes", Luna, tier: AiCallTier.Fallback, cost: 0.3m, latency: 200),
            Log(d.AddDays(1).AddHours(2), "translate-recipes", Luna, tier: AiCallTier.Test, cost: 0.4m, latency: 400));
        var q = $"?from={Day(d)}&to={Day(d.AddDays(1))}";

        var (token, byDay) = await UsageAsync(q);
        var byFeature = await GetJsonAsync(UsageUrl + q + "&groupBy=feature", token);
        var byModel = await GetJsonAsync(UsageUrl + q + "&groupBy=model", token);

        byDay.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("key").GetString()).ShouldBe([Day(d), Day(d.AddDays(1))]);
        byDay.GetProperty("rows")[0].GetProperty("calls").GetInt64().ShouldBe(2);
        byDay.GetProperty("rows")[0].GetProperty("errorRate").GetDouble().ShouldBe(0.5);
        byFeature.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("key").GetString()).ShouldBe(["classify-products", "translate-recipes"]);
        byModel.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("key").GetString()).ShouldBe([Gemma, Luna]);
        var totals = byDay.GetProperty("totals");
        totals.GetProperty("calls").GetInt64().ShouldBe(4);
        totals.GetProperty("costUsd").GetDecimal().ShouldBe(1.0m);
        totals.GetProperty("promptTokens").GetInt64().ShouldBe(40);
        totals.GetProperty("errors").GetInt64().ShouldBe(1);
        totals.GetProperty("fallbacks").GetInt64().ShouldBe(1);
        totals.GetProperty("fallbackRate").GetDouble().ShouldBe(0.25);
        totals.GetProperty("errorsByOutcome").EnumerateArray().Single().GetProperty("outcome").GetString().ShouldBe("httpError");
        totals.GetProperty("p95LatencyMs").GetInt32().ShouldBe(400);
    }

    [Fact]
    public async Task TheRange_IsInclusiveOfBothDays_AndFiltersApply()
    {
        await StartAiAsync();
        var d = Today.AddDays(-5);
        await SeedAsync(
            Log(d.AddHours(-1)),
            Log(d, "translate-recipes", Gemma),
            Log(d.AddDays(1).AddHours(23), "classify-products", Luna),
            Log(d.AddDays(2)));
        var range = $"?from={Day(d)}&to={Day(d.AddDays(1))}";

        var (token, all) = await UsageAsync(range);
        var feature = await GetJsonAsync(UsageUrl + range + "&feature=classify-products", token);
        var model = await GetJsonAsync(UsageUrl + range + "&model=" + Uri.EscapeDataString(Gemma), token);

        all.GetProperty("totals").GetProperty("calls").GetInt64().ShouldBe(2);
        feature.GetProperty("totals").GetProperty("calls").GetInt64().ShouldBe(1);
        model.GetProperty("totals").GetProperty("calls").GetInt64().ShouldBe(1);
    }

    [Theory]
    [InlineData("?from=2026-12-05&to=2026-12-01")]
    [InlineData("?from=2024-01-01&to=2026-12-01")]
    [InlineData("?groupBy=week")]
    [InlineData("?from=not-a-date")]
    public async Task ABadRange_OrGrouping_Is400(string query)
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();

        using var response = await SendAsync(HttpMethod.Get, UsageUrl + query, token);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task Errors_AreNewestFirst_ExcludeSuccess_AndHonourTakeAndFilters()
    {
        await StartAiAsync();
        var d = Today.AddDays(-2);
        await SeedAsync(
            Log(d.AddHours(1), outcome: AiCallOutcome.HttpError, status: 500),
            Log(d.AddHours(2)),
            Log(d.AddHours(3), "classify-products", Luna, AiCallOutcome.Timeout),
            Log(d.AddHours(4), outcome: AiCallOutcome.SchemaInvalid));
        var token = await SuperAdminAsync();
        var q = $"?from={Day(d)}&to={Day(d)}";

        var all = (await GetJsonAsync(UsageUrl + "/errors" + q, token)).GetProperty("items").EnumerateArray().ToArray();
        var one = (await GetJsonAsync(UsageUrl + "/errors" + q + "&take=1", token)).GetProperty("items").GetArrayLength();
        var filtered = (await GetJsonAsync(UsageUrl + "/errors" + q + "&feature=classify-products", token)).GetProperty("items").EnumerateArray().ToArray();

        all.Select(e => e.GetProperty("outcome").GetString()).ShouldBe(["schemaInvalid", "timeout", "httpError"]);
        all[2].GetProperty("httpStatus").GetInt32().ShouldBe(500);
        one.ShouldBe(1);
        filtered.Single().GetProperty("requestedModel").GetString().ShouldBe(Luna);
    }

    [Theory]
    [InlineData("?take=0")]
    [InlineData("?take=201")]
    public async Task ErrorsTake_OutOfRange_Is400(string query)
    {
        await StartAiAsync();
        var token = await SuperAdminAsync();

        using var response = await SendAsync(HttpMethod.Get, UsageUrl + "/errors" + query, token);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Token));
    }

    [Fact]
    public async Task TheOverview_ReportsTheMonthToDateFromTheSameRows()
    {
        await StartAiAsync();
        await SeedAsync(Log(DateTimeOffset.UtcNow.AddMinutes(-1), cost: 0.25m), Log(DateTimeOffset.UtcNow.AddMinutes(-2), outcome: AiCallOutcome.Timeout, cost: 0.25m));
        var token = await SuperAdminAsync();

        var overview = await GetJsonAsync(AiUrl + "/overview", token);

        var month = overview.GetProperty("monthToDate");
        month.GetProperty("calls").GetInt64().ShouldBeGreaterThanOrEqualTo(2);
        month.GetProperty("costUsd").GetDecimal().ShouldBeGreaterThanOrEqualTo(0.5m);
        month.GetProperty("errors").GetInt64().ShouldBeGreaterThanOrEqualTo(1);
    }
}

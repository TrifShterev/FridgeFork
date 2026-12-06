using FridgeFork.Api.Http;
using FridgeFork.Application.Admin.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Infrastructure.Auth;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace FridgeFork.Api.Endpoints;

/// <summary>
/// SuperAdmin → AI Management (<c>/admin/ai</c>): the managed AI configuration (global settings and kill switch, one route per
/// feature, the model registry), the provider's model catalogue, model tests and usage. SuperAdmin only: the
/// <c>superadmin</c> policy (SuperAdmin signed in with TOTP) guards the group and every handler checks again. Every write is
/// audited (<c>ai.*</c>). Responses are <c>no-store</c>. The API key is never returned. Not behind the launch switch.
/// </summary>
internal static class AdminAiEndpoints
{
    private const string RejectedDescription =
        "422 `validation` with `code`: `ai-model-incompatible` (every finding in `issues`: `code`, `severity`, `message`, " +
        "`role`, `slug`), `ai-model-not-tested` (a model new to the route has no passing test for this feature in the last 7 " +
        "days) or `ai-model-unknown`.";

    public static RouteGroupBuilder MapAdminAi(this RouteGroupBuilder v1)
    {
        ArgumentNullException.ThrowIfNull(v1);
        var ai = v1.MapGroup("/admin/ai")
            .WithTags(AdminEndpoints.AdminTag)
            .RequireAuthorization(AuthPolicies.SuperAdmin)
            .AddEndpointFilter(NoStore)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        MapOverview(ai);
        MapFeatures(ai.MapGroup("/features"));
        MapModels(ai.MapGroup("/models"));
        MapCatalogue(ai);
        MapUsage(ai.MapGroup("/usage"));
        return v1;
    }

    private static void MapOverview(RouteGroupBuilder ai)
    {
        ai.MapGet("/overview", async Task<Ok<AiOverviewDto>> (GetAiOverviewHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(cancellationToken)))
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("GetAiOverview")
            .WithSummary("AI Management overview (SuperAdmin)")
            .WithDescription(
                "`provider` (`Ai:Provider`: `Fake`, `OpenRouter`, `Gemini`), `apiKeyConfigured` (yes/no only; the key is never " +
                "returned), `realCalls`, the kill switch `aiEnabled`, the global `settings`, `monthToDate` usage (calls, tokens, " +
                "cost, errors; `key` = `yyyy-MM`), feature and model counts and the configuration version. The first read on an " +
                "empty database seeds the configuration from the effective `Ai:OpenRouter` options (audited `ai.config.seeded`). " +
                "503 `code` = `ai-config-unavailable` when it cannot be read.");

        ai.MapPut("/settings", async Task<Results<Ok<AiSettingsDto>, ValidationProblem>> (
                UpdateAiSettingsRequest body,
                UpdateAiSettingsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<UpdateAiSettingsRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(body, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("UpdateAiSettings")
            .WithSummary("Change the global AI settings and the kill switch (SuperAdmin)")
            .WithDescription(
                "Every field: `aiEnabled` (false = kill switch: every AI feature answers \"AI unavailable\"), " +
                "`requestsPerMinute` 1–1,000, `maxRequestsPerDay` 1–100,000, `maxRetryAttempts` 1–10, `retryBaseDelayMs` " +
                "100–60,000, `maxRetryDelayMs` 1,000–600,000 (≥ base), `attemptTimeoutMs` 5,000–1,800,000, `totalTimeoutMs` " +
                "≥ attempt and ≤ 7,200,000, `temperature` 0–2, `maxOutputTokens` and `bulkMaxOutputTokens` 256–262,144, " +
                "`structuredOutputs`. No rowVersion: the last write wins. Takes effect at once on this instance and within " +
                "30 s on others. Audited (`ai.settings.update`, changed fields before and after).");
    }

    private static void MapFeatures(RouteGroupBuilder features)
    {
        features.MapGet(string.Empty, async Task<Ok<AiFeatureListResponse>> (ListAiFeaturesHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(cancellationToken)))
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("ListAiFeatures")
            .WithSummary("AI features and their routes (SuperAdmin)")
            .WithDescription(
                "Every routable feature in catalogue order: `mode` (`sync`/`batch`), `userFacing`, `needsImage`, " +
                "`minContextLength`, `canBeEnabled`/`notBuilt`, `testable`, `enabled`, `available` (enabled and the kill " +
                "switch off), `primary` and `fallback` models, `parameters` (each override next to its effective value; " +
                "durations in ms), `existing` (seeded, not re-tested), `rowVersion`, and `last24h` usage (calls, error, " +
                "fallback and success rates, cost, p95 latency).");

        features.MapGet("/{key}", async Task<Results<Ok<AiFeatureDetailDto>, ValidationProblem>> (
                string key,
                GetAiFeatureHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new AiFeatureKeyQuery(key);
                if (await ValidationFilter<AiFeatureKeyQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("GetAiFeature")
            .WithSummary("One AI feature (SuperAdmin)")
            .WithDescription(
                "The feature (as in the list), the compatibility `issues` of its current route and the test status of its " +
                "primary and fallback models (`newToRoute`, `testRequired`, `latestPassing`, `satisfied`). 404 unknown key.");

        features.MapPut("/{key}", async Task<Results<Ok<UpdateAiFeatureResponse>, ValidationProblem>> (
                string key,
                UpdateAiFeatureRequest body,
                UpdateAiFeatureHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<UpdateAiFeatureRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new UpdateAiFeatureCommand(key, body);
                if (await ValidationFilter<UpdateAiFeatureCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("UpdateAiFeature")
            .WithSummary("Change an AI feature's route (SuperAdmin)")
            .WithDescription(
                "Replaces the route: `enabled`, `primaryModelId`, `fallbackModelId` (≠ primary, or null), the overrides " +
                "`attemptTimeoutMs` (2,000–1,800,000), `totalTimeoutMs` (≥ attempt, ≤ 7,200,000; user-facing features: both " +
                "≤ 240,000), `maxRetries` and `transientRetries` (1–10), `temperature` (0–2), `maxOutputTokens` " +
                "(256–262,144) — null uses the global value — and `structuredOutputs`, `imageFirst`, `dataCollectionDeny`, " +
                "with the `rowVersion` read (409 `code` = `ai-config-changed` when stale). " + RejectedDescription +
                " Models already on the route (seeded \"existing\" ones included) and parameter-only edits need no test. " +
                "Changing a model clears `existing`. 404 unknown key. Returns the feature and the non-blocking `warnings`. " +
                "Takes effect at once on this instance and within 30 s on others. Audited (`ai.feature.update`).");

        features.MapPost("/{key}/check", async Task<Results<Ok<CheckAiFeatureResponse>, ValidationProblem>> (
                string key,
                CheckAiFeatureRequest body,
                CheckAiFeatureHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<CheckAiFeatureRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new CheckAiFeatureCommand(key, body);
                if (await ValidationFilter<CheckAiFeatureCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("CheckAiFeature")
            .WithSummary("Dry-run an AI feature assignment (SuperAdmin)")
            .WithDescription(
                "Checks `enabled`, `primaryModelId`, `fallbackModelId` and `structuredOutputs` (null keeps the route's) " +
                "without saving: `compatible`, `testRequirementMet`, `canSave`, every compatibility finding in `issues`, and " +
                "the test status of each proposed model. 404 unknown key; 422 `ai-model-unknown` for an unregistered model. " +
                "Not audited.");
    }

    private static void MapModels(RouteGroupBuilder models)
    {
        models.MapGet(string.Empty, async Task<Ok<AiModelListResponse>> (ListAiModelsHandler handler, CancellationToken cancellationToken) =>
                TypedResults.Ok(await handler.HandleAsync(cancellationToken)))
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("ListAiModels")
            .WithSummary("The AI model registry (SuperAdmin)")
            .WithDescription(
                "Every registered model by slug: provider, `enabled`, `source` (`seeded`/`added`), `capabilities` (context " +
                "length, input modalities, supported parameters), `pricing` (USD per million prompt/completion tokens, per " +
                "image, per request), `batchCapable`, `isBatchSlug`, the request flags `sendsTemperature` and " +
                "`disableReasoning`, `refreshedAt`, `rowVersion`, `assignedTo` (feature and role) and the latest test per feature.");

        models.MapPost(string.Empty, async Task<Results<Created<AiModelDto>, ValidationProblem>> (
                AddAiModelRequest body,
                AddAiModelHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<AddAiModelRequest>.CheckAsync(context, body) is { } invalid)
                {
                    return invalid;
                }

                var model = await handler.HandleAsync(body, cancellationToken);
                return TypedResults.Created($"{ApiV1Endpoints.Prefix}/admin/ai/models/{model.Id}", model);
            })
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("AddAiModel")
            .WithSummary("Register a model from the provider's catalogue (SuperAdmin)")
            .WithDescription(
                "`slug` (max 140, `vendor/model` or `vendor/model:variant`) must be listed by the provider's catalogue (422 " +
                "`code` = `ai-model-not-in-catalogue`); optional `displayName` (1–200 chars plain text; default the catalogue " +
                "name) and `enabled` (default true). Capabilities, prices and batch support are copied from the catalogue; " +
                "`sendsTemperature` follows the supported parameters; `disableReasoning` is false. 409 `ai-model-exists`; 503 " +
                "`ai-catalogue-unavailable`. A new model must pass a test before it can be assigned. Audited (`ai.model.add`). " +
                "201 with `Location`.");

        models.MapPatch("/{id:guid}", async Task<Results<Ok<AiModelDto>, ValidationProblem>> (
                Guid id,
                UpdateAiModelRequest body,
                UpdateAiModelHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<UpdateAiModelRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new UpdateAiModelCommand(id, body);
                if (await ValidationFilter<UpdateAiModelCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("UpdateAiModel")
            .WithSummary("Change a model (SuperAdmin)")
            .WithDescription(
                "Any of `enabled`, `displayName` (1–200 chars plain text), `sendsTemperature`, `disableReasoning` (null " +
                "leaves a value; at least one), with the `rowVersion` read (409 `ai-config-changed` when stale). Disabling an " +
                "assigned model answers 409 `ai-model-in-use`. Seeded models may be changed too. 404 unknown id. Audited " +
                "(`ai.model.update`).");

        models.MapDelete("/{id:guid}", async Task<Results<NoContent, ValidationProblem>> (
                Guid id,
                RemoveAiModelHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new AiModelIdCommand(id);
                if (await ValidationFilter<AiModelIdCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                await handler.HandleAsync(command, cancellationToken);
                return TypedResults.NoContent();
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("RemoveAiModel")
            .WithSummary("Remove a model (SuperAdmin)")
            .WithDescription(
                "Only while no feature uses it (409 `code` = `ai-model-in-use`). Usage history keeps the slug; its test runs " +
                "go with it. 404 unknown id. Audited (`ai.model.remove`). 204.");

        models.MapPost("/{id:guid}/refresh", async Task<Results<Ok<AiModelDto>, ValidationProblem>> (
                Guid id,
                RefreshAiModelHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var command = new AiModelIdCommand(id);
                if (await ValidationFilter<AiModelIdCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("RefreshAiModel")
            .WithSummary("Re-read a model's catalogue snapshot (SuperAdmin)")
            .WithDescription(
                "Reads the provider's catalogue afresh and updates only the capability and price snapshot and `batchCapable` " +
                "(values the provider no longer reports are kept), and stamps `refreshedAt`. The switch, name and request flags " +
                "are never changed. 422 `ai-model-not-in-catalogue` when the provider no longer lists it; 503 " +
                "`ai-catalogue-unavailable`. 404 unknown id. Audited (`ai.model.update`, `refresh` = true).");

        models.MapPost("/{id:guid}/tests", async Task<Results<Ok<AiModelTestRunDto>, ValidationProblem>> (
                Guid id,
                RunAiModelTestRequest body,
                RunAiModelTestHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (await ValidationFilter<RunAiModelTestRequest>.CheckAsync(context, body) is { } invalidBody)
                {
                    return invalidBody;
                }

                var command = new RunAiModelTestCommand(id, body);
                if (await ValidationFilter<RunAiModelTestCommand>.CheckAsync(context, command) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(command, cancellationToken));
            })
            .RequireRateLimiting(RateLimits.AiModelTest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("RunAiModelTest")
            .WithSummary("Test a model for a feature (SuperAdmin)")
            .WithDescription(
                "Runs the feature's fixed canary (`featureKey`: a built feature) on this model only — no fallback — through " +
                "the feature's real prompts, schema and validators; usage is recorded as tier `test`. A failed test is a " +
                "result (`passed` false with `errorCode`), not an error. A pass allows assigning the model to the feature for " +
                "7 days (`validUntil`). Batch features are tested synchronously on the base slug. Each run is a paid AI call " +
                "with a real provider: 20 an hour per user (429 with Retry-After). 404 unknown model. Audited (`ai.model.test`).");

        models.MapGet("/{id:guid}/tests", async Task<Results<Ok<AiModelTestRunListResponse>, ValidationProblem>> (
                Guid id,
                [FromQuery(Name = "take")] int? take,
                ListAiModelTestsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new AiModelTestListQuery(id, take);
                if (await ValidationFilter<AiModelTestListQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("ListAiModelTests")
            .WithSummary("A model's test runs (SuperAdmin)")
            .WithDescription("Newest first, `take` 1–200 (default 50), each with `validUntil` and `countsForAssignment`. 404 unknown model.");
    }

    private static void MapCatalogue(RouteGroupBuilder ai)
    {
        ai.MapGet("/catalogue", async Task<Results<Ok<AiCatalogueResponse>, ValidationProblem>> (
                [FromQuery(Name = "search")] string? search,
                [FromQuery(Name = "input")] string? input,
                [FromQuery(Name = "batch")] bool? batch,
                [FromQuery(Name = "take")] int? take,
                [FromQuery(Name = "refresh")] bool? refresh,
                ListAiCatalogueHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new AiCatalogueQuery(search, input, batch, take, refresh);
                if (await ValidationFilter<AiCatalogueQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithName("ListAiCatalogue")
            .WithSummary("The provider's model catalogue (SuperAdmin)")
            .WithDescription(
                "The models the provider offers (cached for 1 hour; `refresh=true` re-reads it), by slug: `search` (max 100 " +
                "chars) matches slug or name; `input` (`text`, `image`, `file`, `audio`, `video`) keeps models accepting that " +
                "input; `batch=true` keeps batch-capable models, `batch=false` drops `:batch` slugs; `take` 1–200 (default 50). " +
                "`total` counts the matches before `take`. `registeredModelId` marks slugs already in the registry. With the " +
                "Fake provider a fixed list is returned and no request is sent. 503 `ai-catalogue-unavailable`.");
    }

    private static void MapUsage(RouteGroupBuilder usage)
    {
        usage.MapGet(string.Empty, async Task<Results<Ok<AiUsageReportDto>, ValidationProblem>> (
                [FromQuery(Name = "from")] DateOnly? from,
                [FromQuery(Name = "to")] DateOnly? to,
                [FromQuery(Name = "feature")] string? feature,
                [FromQuery(Name = "model")] string? model,
                [FromQuery(Name = "groupBy"), EnumParameter(typeof(AiUsageGroupBy))] string? groupBy,
                GetAiUsageHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
                var parsedGroupBy = EnumParameter.Parse<AiUsageGroupBy>(groupBy, "groupBy", errors);
                if (EnumParameter.Problem(context, errors, ("groupBy", typeof(AiUsageGroupBy))) is { } unknownValue)
                {
                    return unknownValue;
                }

                var query = new AiUsageQueryRequest(from, to, feature, model, parsedGroupBy);
                if (await ValidationFilter<AiUsageQueryRequest>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .WithName("GetAiUsage")
            .WithSummary("AI usage and cost (SuperAdmin)")
            .WithDescription(
                "Aggregates of every provider call (test runs included) for UTC days `from`..`to` inclusive (`yyyy-MM-dd`; " +
                "default the last 30 days up to today; at most 400 days; `from` ≤ `to`, else 400), optionally one `feature` " +
                "and one requested `model` slug, grouped by `groupBy` = `day` (default), `feature` or `model`. Each row and " +
                "`totals`: calls, items, prompt/completion/reasoning/cached tokens, cost (USD), errors with `errorRate` and " +
                "`errorsByOutcome`, fallbacks with `fallbackRate`, p50 and p95 latency. No user data.");

        usage.MapGet("/errors", async Task<Results<Ok<AiErrorListResponse>, ValidationProblem>> (
                [FromQuery(Name = "from")] DateOnly? from,
                [FromQuery(Name = "to")] DateOnly? to,
                [FromQuery(Name = "feature")] string? feature,
                [FromQuery(Name = "model")] string? model,
                [FromQuery(Name = "take")] int? take,
                ListAiUsageErrorsHandler handler,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var query = new AiUsageErrorsQuery(from, to, feature, model, take);
                if (await ValidationFilter<AiUsageErrorsQuery>.CheckAsync(context, query) is { } invalid)
                {
                    return invalid;
                }

                return TypedResults.Ok(await handler.HandleAsync(query, cancellationToken));
            })
            .WithName("ListAiUsageErrors")
            .WithSummary("Recent failed AI calls (SuperAdmin)")
            .WithDescription(
                "The newest failed provider calls (`take` 1–200, default 50) in the same day range as the usage query, " +
                "optionally one `feature` and one requested `model`: time, feature, tier, model, outcome, HTTP status, " +
                "latency, source. No prompt or response content and no user data.");
    }

    private static async ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return await next(context);
    }
}

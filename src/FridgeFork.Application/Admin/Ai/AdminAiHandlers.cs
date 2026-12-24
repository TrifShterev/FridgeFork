using FridgeFork.Application.Abstractions.Ai;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Application.Translation.Ai.Routing.Testing;
using FridgeFork.Domain.Ai;

namespace FridgeFork.Application.Admin.Ai;

// Every handler starts with caller.RequireSuperAdmin() (the endpoint's superadmin policy checks it too). Every write passes
// its audit entry to the store, which writes it in the same transaction, then marks the router's snapshot stale.

/// <summary>Use case: the AI Management landing card (provider, key configured, kill switch, settings, month-to-date usage).</summary>
public sealed class GetAiOverviewHandler(
    IAiConfigStore store,
    IAiRouteProvider router,
    IAiUsageReader usage,
    IAiProviderStatus provider,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AiOverviewDto> HandleAsync(CancellationToken cancellationToken)
    {
        caller.RequireSuperAdmin();
        var snapshot = await AiAdmin.LoadAsync(store, router, cancellationToken);
        var monthToDate = await usage.GetMonthToDateAsync(timeProvider.GetUtcNow(), cancellationToken);
        var info = provider.Get();
        return new AiOverviewDto(
            info.Provider,
            info.ApiKeyConfigured,
            info.RealCalls,
            snapshot.Settings.AiEnabled,
            AiAdmin.ToDto(snapshot.Settings),
            AiAdmin.ToDto(monthToDate),
            snapshot.Routes.Count,
            snapshot.Routes.Count(r => r.Enabled),
            snapshot.Models.Count,
            snapshot.ConfigVersion,
            snapshot.SeededAt,
            snapshot.UpdatedAt);
    }
}

/// <summary>Use case: replace the global AI settings and the kill switch. Last write wins. Audited (<c>ai.settings.update</c>).</summary>
public sealed class UpdateAiSettingsHandler(IAiConfigStore store, IAiRouteProvider router, ICurrentUser caller)
{
    public async Task<AiSettingsDto> HandleAsync(UpdateAiSettingsRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = caller.RequireSuperAdmin();
        var snapshot = await AiAdmin.LoadAsync(store, router, cancellationToken);
        var settings = AiAdmin.ToSettings(request);
        var before = AiAdmin.Fields(snapshot.Settings);
        var after = AiAdmin.Fields(settings);
        var audit = new AiAuditEntry(actor.ActorId, AuditActions.AiSettingsUpdated, "AiSettings", "1", actor.Ip, AiAdmin.ChangeDetails(before, after));
        var result = await store.UpdateSettingsAsync(new AiSettingsUpdate(settings, actor.ActorId), audit, cancellationToken);
        AiAdmin.ThrowUnlessOk(result, "AiSettings", "1");
        router.Invalidate();
        return AiAdmin.ToDto(result.Value!);
    }
}

/// <summary>Use case: every routable feature with its route, parameters and last-24-hour usage.</summary>
public sealed class ListAiFeaturesHandler(
    IAiConfigStore store,
    IAiRouteProvider router,
    IAiUsageReader usage,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AiFeatureListResponse> HandleAsync(CancellationToken cancellationToken)
    {
        caller.RequireSuperAdmin();
        var snapshot = await AiAdmin.LoadAsync(store, router, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var report = await usage.GetUsageAsync(new AiUsageQuery(now.AddHours(-24), now, null, null, AiUsageGroupBy.Feature), cancellationToken);
        var byFeature = report.Rows.ToDictionary(r => r.Key, StringComparer.Ordinal);
        var order = AiFeatureCatalog.All.Select((feature, index) => (feature.Key, index)).ToDictionary(p => p.Key, p => p.index, StringComparer.Ordinal);
        var items = snapshot.Routes
            .OrderBy(r => order.GetValueOrDefault(r.FeatureKey, int.MaxValue))
            .ThenBy(r => r.FeatureKey, StringComparer.Ordinal)
            .Select(r => AiAdmin.ToDto(snapshot, r, byFeature.GetValueOrDefault(r.FeatureKey)))
            .ToList();
        return new AiFeatureListResponse(snapshot.Settings.AiEnabled, items);
    }
}

/// <summary>Use case: one feature with its current compatibility findings and the test status of its models. 404 when unknown.</summary>
public sealed class GetAiFeatureHandler(
    IAiConfigStore store,
    IAiRouteProvider router,
    IAiUsageReader usage,
    IAiModelTestStore tests,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AiFeatureDetailDto> HandleAsync(AiFeatureKeyQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireSuperAdmin();
        var snapshot = await AiAdmin.LoadAsync(store, router, cancellationToken);
        var route = AiAdmin.RouteOf(snapshot, query.FeatureKey);
        return await AiFeatureDetails.BuildAsync(snapshot, route, usage, tests, timeProvider.GetUtcNow(), cancellationToken);
    }
}

/// <summary>
/// Use case: change a feature's route (models, switch, parameters) with optimistic concurrency.
/// <list type="bullet">
/// <item>Compatibility errors answer 422 <c>ai-model-incompatible</c> (findings in <c>issues</c>); warnings are returned with the result.</item>
/// <item>A model that is not on the current route in any role needs a passing test for this feature within 7 days, else 422
/// <c>ai-model-not-tested</c>. Models already on the route (seeded "existing" ones included) and parameter-only edits need none.</item>
/// <item>A stale <c>rowVersion</c> answers 409 <c>ai-config-changed</c>; an unknown feature 404; an unknown model 422 <c>ai-model-unknown</c>.</item>
/// </list>
/// Audited (<c>ai.feature.update</c>, changed fields before and after).
/// </summary>
public sealed class UpdateAiFeatureHandler(
    IAiConfigStore store,
    IAiRouteProvider router,
    IAiUsageReader usage,
    IAiModelTestStore tests,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<UpdateAiFeatureResponse> HandleAsync(UpdateAiFeatureCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireSuperAdmin();
        var body = command.Body;
        if (!AiRowVersion.TryDecode(body.RowVersion, out var rowVersion))
        {
            // The validator refuses a malformed value first; this only guards a direct call.
            throw new StateConflictException(AiAdminProblemCodes.ConfigChanged, "The rowVersion is not valid.");
        }

        var snapshot = await AiAdmin.LoadAsync(store, router, cancellationToken);
        var current = AiAdmin.RouteOf(snapshot, command.FeatureKey);
        var primary = AiAdmin.RequireModel(snapshot, body.PrimaryModelId, "primaryModelId");
        var fallback = body.FallbackModelId is { } fallbackId ? AiAdmin.RequireModel(snapshot, fallbackId, "fallbackModelId") : null;
        var now = timeProvider.GetUtcNow();

        var issues = AiAdmin.Check(command.FeatureKey, body.Enabled, primary, fallback, snapshot.Settings.StructuredOutputs && body.StructuredOutputs);
        AiFeatureDetails.ThrowOnErrors(issues);
        await AiFeatureDetails.RequireTestsAsync(tests, current, primary, fallback, now, cancellationToken);

        var models = snapshot.Models.ToDictionary(m => m.Id);
        var modelsChanged = current.PrimaryModelId != primary.Id || current.FallbackModelId != fallback?.Id;
        var proposed = current with
        {
            Enabled = body.Enabled,
            PrimaryModelId = primary.Id,
            FallbackModelId = fallback?.Id,
            AttemptTimeout = Duration(body.AttemptTimeoutMs),
            TotalTimeout = Duration(body.TotalTimeoutMs),
            MaxRetries = body.MaxRetries,
            TransientRetries = body.TransientRetries,
            Temperature = body.Temperature,
            MaxOutputTokens = body.MaxOutputTokens,
            StructuredOutputs = body.StructuredOutputs,
            ImageFirst = body.ImageFirst,
            DataCollectionDeny = body.DataCollectionDeny,
            Existing = current.Existing && !modelsChanged,
        };
        var details = AiAdmin.ChangeDetails(AiAdmin.Fields(current, models), AiAdmin.Fields(proposed, models));
        var audit = new AiAuditEntry(actor.ActorId, AuditActions.AiFeatureUpdated, "AiFeatureRoute", command.FeatureKey, actor.Ip, details);

        var update = new AiRouteUpdate(
            proposed.Enabled,
            proposed.PrimaryModelId,
            proposed.FallbackModelId,
            proposed.AttemptTimeout,
            proposed.TotalTimeout,
            proposed.MaxRetries,
            proposed.TransientRetries,
            proposed.Temperature,
            proposed.MaxOutputTokens,
            proposed.StructuredOutputs,
            proposed.ImageFirst,
            proposed.DataCollectionDeny,
            actor.ActorId);
        var result = await store.UpdateRouteAsync(command.FeatureKey, update, rowVersion, audit, cancellationToken);
        AiAdmin.ThrowUnlessOk(result, "AiFeature", command.FeatureKey);
        router.Invalidate();

        var saved = result.Value!;
        var after = snapshot with { Routes = [.. snapshot.Routes.Select(r => r.FeatureKey == saved.FeatureKey ? saved : r)] };
        var report = await usage.GetUsageAsync(new AiUsageQuery(now.AddHours(-24), now, command.FeatureKey, null, AiUsageGroupBy.Feature), cancellationToken);
        var feature = AiAdmin.ToDto(after, saved, report.Rows.FirstOrDefault(r => r.Key == command.FeatureKey));
        return new UpdateAiFeatureResponse(feature, [.. issues.Where(i => i.Severity == AiIssueSeverity.Warning)]);
    }

    private static TimeSpan? Duration(int? milliseconds) => milliseconds is { } ms ? TimeSpan.FromMilliseconds(ms) : null;
}

/// <summary>Use case: dry-run a proposed assignment (compatibility and test status). Nothing is saved or audited.</summary>
public sealed class CheckAiFeatureHandler(
    IAiConfigStore store,
    IAiRouteProvider router,
    IAiModelTestStore tests,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<CheckAiFeatureResponse> HandleAsync(CheckAiFeatureCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        caller.RequireSuperAdmin();
        var body = command.Body;
        var snapshot = await AiAdmin.LoadAsync(store, router, cancellationToken);
        var current = AiAdmin.RouteOf(snapshot, command.FeatureKey);
        var primary = AiAdmin.RequireModel(snapshot, body.PrimaryModelId, "primaryModelId");
        var fallback = body.FallbackModelId is { } fallbackId ? AiAdmin.RequireModel(snapshot, fallbackId, "fallbackModelId") : null;
        var now = timeProvider.GetUtcNow();

        var structured = snapshot.Settings.StructuredOutputs && (body.StructuredOutputs ?? current.StructuredOutputs);
        var issues = AiAdmin.Check(command.FeatureKey, body.Enabled, primary, fallback, structured);
        var primaryTest = await AiAdmin.TestStatusAsync(tests, current, primary, AiModelRole.Primary, now, cancellationToken);
        var fallbackTest = fallback is null ? null : await AiAdmin.TestStatusAsync(tests, current, fallback, AiModelRole.Fallback, now, cancellationToken);
        var compatible = issues.All(i => i.Severity != AiIssueSeverity.Error);
        var tested = primaryTest.Satisfied && (fallbackTest?.Satisfied ?? true);
        return new CheckAiFeatureResponse(compatible, tested, compatible && tested, issues, primaryTest, fallbackTest);
    }
}

/// <summary>Shared pieces of the feature handlers.</summary>
internal static class AiFeatureDetails
{
    public static async Task<AiFeatureDetailDto> BuildAsync(
        AiConfigSnapshot snapshot,
        AiFeatureRouteConfig route,
        IAiUsageReader usage,
        IAiModelTestStore tests,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var report = await usage.GetUsageAsync(new AiUsageQuery(now.AddHours(-24), now, route.FeatureKey, null, AiUsageGroupBy.Feature), cancellationToken);
        var feature = AiAdmin.ToDto(snapshot, route, report.Rows.FirstOrDefault(r => r.Key == route.FeatureKey));
        var primary = snapshot.Models.FirstOrDefault(m => m.Id == route.PrimaryModelId);
        var fallback = route.FallbackModelId is { } fallbackId ? snapshot.Models.FirstOrDefault(m => m.Id == fallbackId) : null;
        var issues = primary is null
            ? []
            : AiAdmin.Check(route.FeatureKey, route.Enabled, primary, fallback, snapshot.Settings.StructuredOutputs && route.StructuredOutputs);
        var primaryTest = primary is null
            ? new AiModelTestStatusDto(route.PrimaryModelId, string.Empty, AiModelRole.Primary, false, false, null, true)
            : await AiAdmin.TestStatusAsync(tests, route, primary, AiModelRole.Primary, now, cancellationToken);
        var fallbackTest = fallback is null ? null : await AiAdmin.TestStatusAsync(tests, route, fallback, AiModelRole.Fallback, now, cancellationToken);
        return new AiFeatureDetailDto(feature, issues, primaryTest, fallbackTest);
    }

    /// <summary>422 <c>ai-model-incompatible</c> when any finding is an error.</summary>
    public static void ThrowOnErrors(IReadOnlyList<AiCompatibilityIssueDto> issues)
    {
        var errors = issues.Where(i => i.Severity == AiIssueSeverity.Error).ToList();
        if (errors.Count == 0)
        {
            return;
        }

        var fields = errors
            .Select(e => new AiConfigRejection(
                e.Role switch
                {
                    AiModelRole.Primary => "primaryModelId",
                    AiModelRole.Fallback => "fallbackModelId",
                    _ => e.Code == AiCompatibilityCodes.FeatureNotBuilt ? "enabled" : "featureKey",
                },
                e.Code + ": " + e.Message))
            .ToList();
        throw new AiConfigRejectedException(AiAdminProblemCodes.ModelIncompatible, "The proposed models are not compatible with the feature.", fields, issues);
    }

    /// <summary>422 <c>ai-model-not-tested</c> when a model new to the route has no passing test for the feature within 7 days.</summary>
    public static async Task RequireTestsAsync(
        IAiModelTestStore tests,
        AiFeatureRouteConfig current,
        AiModelConfig primary,
        AiModelConfig? fallback,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var missing = new List<AiConfigRejection>();
        var primaryStatus = await AiAdmin.TestStatusAsync(tests, current, primary, AiModelRole.Primary, now, cancellationToken);
        if (!primaryStatus.Satisfied)
        {
            missing.Add(new AiConfigRejection("primaryModelId", $"'{primary.Slug}' has no passing test for '{current.FeatureKey}' in the last 7 days."));
        }

        if (fallback is not null)
        {
            var fallbackStatus = await AiAdmin.TestStatusAsync(tests, current, fallback, AiModelRole.Fallback, now, cancellationToken);
            if (!fallbackStatus.Satisfied)
            {
                missing.Add(new AiConfigRejection("fallbackModelId", $"'{fallback.Slug}' has no passing test for '{current.FeatureKey}' in the last 7 days."));
            }
        }

        if (missing.Count > 0)
        {
            throw new AiConfigRejectedException(AiAdminProblemCodes.ModelNotTested, "Test the model for this feature before assigning it.", missing);
        }
    }
}

/// <summary>Shared model mapping.</summary>
internal static class AiModelDetails
{
    private const int TestsPerModel = 100;

    public static async Task<AiModelDto> BuildAsync(
        AiConfigSnapshot snapshot,
        AiModelConfig model,
        IAiModelTestStore tests,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var runs = await tests.ListForModelAsync(model.Id, TestsPerModel, cancellationToken);
        return Map(snapshot, model, runs, now);
    }

    public static AiModelDto Map(AiConfigSnapshot snapshot, AiModelConfig model, IReadOnlyList<AiModelTestRun> runs, DateTimeOffset now)
    {
        var assignments = new List<AiModelAssignmentDto>();
        foreach (var route in snapshot.Routes.OrderBy(r => r.FeatureKey, StringComparer.Ordinal))
        {
            if (route.PrimaryModelId == model.Id)
            {
                assignments.Add(new AiModelAssignmentDto(route.FeatureKey, AiModelRole.Primary, route.Enabled));
            }

            if (route.FallbackModelId == model.Id)
            {
                assignments.Add(new AiModelAssignmentDto(route.FeatureKey, AiModelRole.Fallback, route.Enabled));
            }
        }

        var latest = runs
            .GroupBy(r => r.FeatureKey, StringComparer.Ordinal)
            .Select(g => g.OrderByDescending(r => r.CreatedAt).First())
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => AiAdmin.ToDto(r, now))
            .ToList();

        return new AiModelDto(
            model.Id,
            model.Slug,
            model.DisplayName,
            model.Provider,
            model.Enabled,
            model.Source,
            AiAdmin.Capabilities(model.ContextLength, model.InputModalities, model.SupportedParameters),
            AiAdmin.Pricing(model.PromptPricePerMillionUsd, model.CompletionPricePerMillionUsd, model.ImagePriceUsd, model.RequestPriceUsd),
            model.BatchCapable,
            AiCompatibilityChecker.IsBatchSlug(model.Slug),
            model.SendsTemperature,
            model.DisableReasoning,
            model.CreatedAt,
            model.RefreshedAt,
            AiRowVersion.Encode(model.RowVersion),
            assignments,
            latest);
    }

    /// <summary>The snapshot with one model replaced (or added).</summary>
    public static AiConfigSnapshot With(AiConfigSnapshot snapshot, AiModelConfig model) =>
        snapshot with { Models = [.. snapshot.Models.Where(m => m.Id != model.Id), model] };
}

/// <summary>Use case: the model registry with capabilities, prices, assignments and the latest test per feature.</summary>
public sealed class ListAiModelsHandler(
    IAiConfigStore store,
    IAiRouteProvider router,
    IAiModelTestStore tests,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AiModelListResponse> HandleAsync(CancellationToken cancellationToken)
    {
        caller.RequireSuperAdmin();
        var snapshot = await AiAdmin.LoadAsync(store, router, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var items = new List<AiModelDto>(snapshot.Models.Count);
        foreach (var model in snapshot.Models.OrderBy(m => m.Slug, StringComparer.Ordinal))
        {
            items.Add(await AiModelDetails.BuildAsync(snapshot, model, tests, now, cancellationToken));
        }

        return new AiModelListResponse(items);
    }
}

/// <summary>
/// Use case: register a model the provider's catalogue lists (422 <c>ai-model-not-in-catalogue</c> otherwise; 409
/// <c>ai-model-exists</c> when registered). Capabilities, prices and batch support come from the catalogue entry; the
/// temperature is sent when the model supports it (or its parameters are unknown); reasoning stays on. Audited (<c>ai.model.add</c>).
/// </summary>
public sealed class AddAiModelHandler(
    IAiConfigStore store,
    IAiRouteProvider router,
    IAiModelDiscovery discovery,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public const string OpenRouterProvider = "OpenRouter";

    public async Task<AiModelDto> HandleAsync(AddAiModelRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = caller.RequireSuperAdmin();
        var snapshot = await AiAdmin.LoadAsync(store, router, cancellationToken);
        var slug = request.Slug.Trim();
        if (snapshot.Models.Any(m => string.Equals(m.Slug, slug, StringComparison.Ordinal)))
        {
            throw new StateConflictException(AiAdminProblemCodes.ModelExists, "A model with this slug is already registered.");
        }

        var entry = await AiCatalogue.FindAsync(discovery, slug, forceRefresh: false, cancellationToken)
            ?? await AiCatalogue.FindAsync(discovery, slug, forceRefresh: true, cancellationToken)
            ?? throw AiCatalogue.NotListed(slug);

        var parameters = AiAdmin.Parameters(entry);
        var create = new AiModelCreate(
            OpenRouterProvider,
            entry.Slug,
            AiAdmin.Name(request.DisplayName ?? entry.Name, entry.Slug),
            request.Enabled ?? true,
            entry.ContextLength,
            AiAdmin.Modalities(entry),
            parameters,
            entry.PromptPricePerMillionUsd,
            entry.CompletionPricePerMillionUsd,
            entry.ImagePriceUsd,
            entry.RequestPriceUsd,
            entry.BatchCapable,
            SendsTemperature: parameters.Count == 0 || entry.SupportsTemperature,
            DisableReasoning: false);

        var fields = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["slug"] = create.Slug,
            ["displayName"] = create.DisplayName,
            ["enabled"] = create.Enabled,
            ["contextLength"] = create.ContextLength,
            ["inputModalities"] = create.InputModalities,
            ["supportedParameters"] = create.SupportedParameters,
            ["promptPricePerMillionUsd"] = create.PromptPricePerMillionUsd,
            ["completionPricePerMillionUsd"] = create.CompletionPricePerMillionUsd,
            ["imagePriceUsd"] = create.ImagePriceUsd,
            ["requestPriceUsd"] = create.RequestPriceUsd,
            ["batchCapable"] = create.BatchCapable,
            ["sendsTemperature"] = create.SendsTemperature,
            ["disableReasoning"] = create.DisableReasoning,
        };
        var audit = new AiAuditEntry(actor.ActorId, AuditActions.AiModelAdded, "AiModel", entry.Slug, actor.Ip, AiAdmin.Details(fields));
        var result = await store.AddModelAsync(create, audit, cancellationToken);
        AiAdmin.ThrowUnlessOk(result, "AiModel", entry.Slug);
        router.Invalidate();
        var model = result.Value!;
        return AiModelDetails.Map(AiModelDetails.With(snapshot, model), model, [], timeProvider.GetUtcNow());
    }
}

/// <summary>
/// Use case: change a model's switch, name or request flags (seeded models included). Disabling an assigned model answers 409
/// <c>ai-model-in-use</c>; a stale <c>rowVersion</c> 409 <c>ai-config-changed</c>. Audited (<c>ai.model.update</c>) when something changed.
/// </summary>
public sealed class UpdateAiModelHandler(
    IAiConfigStore store,
    IAiRouteProvider router,
    IAiModelTestStore tests,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AiModelDto> HandleAsync(UpdateAiModelCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireSuperAdmin();
        var body = command.Body;
        if (!AiRowVersion.TryDecode(body.RowVersion, out var rowVersion))
        {
            // The validator refuses a malformed value first; this only guards a direct call.
            throw new StateConflictException(AiAdminProblemCodes.ConfigChanged, "The rowVersion is not valid.");
        }

        var snapshot = await AiAdmin.LoadAsync(store, router, cancellationToken);
        var current = AiAdmin.ModelOf(snapshot, command.ModelId);
        var displayName = body.DisplayName is null ? null : AiAdmin.Name(body.DisplayName, current.Slug);
        var proposed = current with
        {
            Enabled = body.Enabled ?? current.Enabled,
            DisplayName = displayName ?? current.DisplayName,
            SendsTemperature = body.SendsTemperature ?? current.SendsTemperature,
            DisableReasoning = body.DisableReasoning ?? current.DisableReasoning,
        };
        var audit = new AiAuditEntry(
            actor.ActorId, AuditActions.AiModelUpdated, "AiModel", current.Id.ToString(), actor.Ip,
            AiAdmin.ChangeDetails(AiAdmin.Fields(current), AiAdmin.Fields(proposed), new Dictionary<string, object?> { ["slug"] = current.Slug }));
        var update = new AiModelUpdate(
            DisplayName: displayName,
            Enabled: body.Enabled,
            SendsTemperature: body.SendsTemperature,
            DisableReasoning: body.DisableReasoning);
        var result = await store.UpdateModelAsync(current.Id, update, rowVersion, audit, cancellationToken);
        AiAdmin.ThrowUnlessOk(result, "AiModel", current.Id.ToString());
        router.Invalidate();
        var model = result.Value!;
        return await AiModelDetails.BuildAsync(AiModelDetails.With(snapshot, model), model, tests, timeProvider.GetUtcNow(), cancellationToken);
    }
}

/// <summary>
/// Use case: remove a model that no route uses (409 <c>ai-model-in-use</c> otherwise). Usage history keeps the slug. Audited
/// (<c>ai.model.remove</c>).
/// </summary>
public sealed class RemoveAiModelHandler(IAiConfigStore store, IAiRouteProvider router, ICurrentUser caller)
{
    public async Task HandleAsync(AiModelIdCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireSuperAdmin();
        var snapshot = await AiAdmin.LoadAsync(store, router, cancellationToken);
        var model = AiAdmin.ModelOf(snapshot, command.ModelId);
        if (snapshot.Routes.Any(r => r.PrimaryModelId == model.Id || r.FallbackModelId == model.Id))
        {
            throw new StateConflictException(AiAdminProblemCodes.ModelInUse, "The model is assigned to a feature; reassign it first.");
        }

        var audit = new AiAuditEntry(actor.ActorId, AuditActions.AiModelRemoved, "AiModel", model.Id.ToString(), actor.Ip, AiAdmin.Details(AiAdmin.Fields(model)));
        var result = await store.RemoveModelAsync(model.Id, audit, cancellationToken);
        AiAdmin.ThrowUnlessOk(result, "AiModel", model.Id.ToString());
        router.Invalidate();
    }
}

/// <summary>
/// Use case: re-read a model's capability and price snapshot from the provider's catalogue (fresh, not cached). The switch,
/// name and request flags are never changed. 422 <c>ai-model-not-in-catalogue</c> when the provider no longer lists it.
/// Audited (<c>ai.model.update</c>, <c>refresh</c> = true, changed fields).
/// </summary>
public sealed class RefreshAiModelHandler(
    IAiConfigStore store,
    IAiRouteProvider router,
    IAiModelDiscovery discovery,
    IAiModelTestStore tests,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AiModelDto> HandleAsync(AiModelIdCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireSuperAdmin();
        var snapshot = await AiAdmin.LoadAsync(store, router, cancellationToken);
        var current = AiAdmin.ModelOf(snapshot, command.ModelId);
        var entry = await AiCatalogue.FindAsync(discovery, current.Slug, forceRefresh: true, cancellationToken) ?? throw AiCatalogue.NotListed(current.Slug);

        var modalities = AiAdmin.Modalities(entry);
        var parameters = AiAdmin.Parameters(entry);
        var proposed = current with
        {
            ContextLength = entry.ContextLength ?? current.ContextLength,
            InputModalities = modalities.Count > 0 ? modalities : current.InputModalities,
            SupportedParameters = parameters.Count > 0 ? parameters : current.SupportedParameters,
            PromptPricePerMillionUsd = entry.PromptPricePerMillionUsd ?? current.PromptPricePerMillionUsd,
            CompletionPricePerMillionUsd = entry.CompletionPricePerMillionUsd ?? current.CompletionPricePerMillionUsd,
            ImagePriceUsd = entry.ImagePriceUsd ?? current.ImagePriceUsd,
            RequestPriceUsd = entry.RequestPriceUsd ?? current.RequestPriceUsd,
            BatchCapable = entry.BatchCapable,
        };
        var audit = new AiAuditEntry(
            actor.ActorId, AuditActions.AiModelUpdated, "AiModel", current.Id.ToString(), actor.Ip,
            AiAdmin.ChangeDetails(
                AiAdmin.Fields(current),
                AiAdmin.Fields(proposed),
                new Dictionary<string, object?> { ["slug"] = current.Slug, ["refresh"] = true }));
        var update = new AiModelUpdate(
            ContextLength: entry.ContextLength,
            InputModalities: modalities.Count > 0 ? modalities : null,
            SupportedParameters: parameters.Count > 0 ? parameters : null,
            PromptPricePerMillionUsd: entry.PromptPricePerMillionUsd,
            CompletionPricePerMillionUsd: entry.CompletionPricePerMillionUsd,
            ImagePriceUsd: entry.ImagePriceUsd,
            RequestPriceUsd: entry.RequestPriceUsd,
            BatchCapable: entry.BatchCapable,
            Refreshed: true);
        var result = await store.UpdateModelAsync(current.Id, update, expectedRowVersion: null, audit, cancellationToken);
        AiAdmin.ThrowUnlessOk(result, "AiModel", current.Id.ToString());
        router.Invalidate();
        var model = result.Value!;
        return await AiModelDetails.BuildAsync(AiModelDetails.With(snapshot, model), model, tests, timeProvider.GetUtcNow(), cancellationToken);
    }
}

/// <summary>Catalogue reads with the provider's failures turned into 503 <c>ai-catalogue-unavailable</c>.</summary>
internal static class AiCatalogue
{
    public static async Task<AiCatalogueModel?> FindAsync(IAiModelDiscovery discovery, string slug, bool forceRefresh, CancellationToken cancellationToken)
    {
        try
        {
            return await discovery.FindAsync(slug, forceRefresh, cancellationToken);
        }
        catch (Exception ex) when ((ex is AiClientException || ex is HttpRequestException) && !cancellationToken.IsCancellationRequested)
        {
            throw Unavailable(ex);
        }
    }

    public static async Task<IReadOnlyList<AiCatalogueModel>> ListAsync(IAiModelDiscovery discovery, bool forceRefresh, CancellationToken cancellationToken)
    {
        try
        {
            return await discovery.ListAsync(forceRefresh, cancellationToken);
        }
        catch (Exception ex) when ((ex is AiClientException || ex is HttpRequestException) && !cancellationToken.IsCancellationRequested)
        {
            throw Unavailable(ex);
        }
    }

    public static AiConfigRejectedException NotListed(string slug) => new(
        AiAdminProblemCodes.ModelNotInCatalogue,
        "The provider's catalogue does not list this model.",
        [new AiConfigRejection("slug", $"The provider does not list '{slug}'.")]);

    private static AiAdminUnavailableException Unavailable(Exception ex) =>
        new(AiAdminProblemCodes.CatalogueUnavailable, "The provider's model catalogue could not be read.", ex);
}

/// <summary>Use case: the provider's model list, filtered and limited, with the registered slugs marked.</summary>
public sealed class ListAiCatalogueHandler(
    IAiConfigStore store,
    IAiRouteProvider router,
    IAiModelDiscovery discovery,
    ICurrentUser caller)
{
    public async Task<AiCatalogueResponse> HandleAsync(AiCatalogueQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireSuperAdmin();
        var snapshot = await AiAdmin.LoadAsync(store, router, cancellationToken);
        var registered = snapshot.Models.ToDictionary(m => m.Slug, m => m.Id, StringComparer.Ordinal);
        var all = await AiCatalogue.ListAsync(discovery, query.Refresh ?? false, cancellationToken);

        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        var matches = all
            .Where(m => search is null
                || m.Slug.Contains(search, StringComparison.OrdinalIgnoreCase)
                || m.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Where(m => query.Input is null || m.InputModalities.Contains(query.Input, StringComparer.OrdinalIgnoreCase))
            .Where(m => query.Batch switch
            {
                true => m.BatchCapable,
                false => !AiCompatibilityChecker.IsBatchSlug(m.Slug),
                null => true,
            })
            .OrderBy(m => m.Slug, StringComparer.Ordinal)
            .ToList();

        var items = matches
            .Take(query.Take ?? AiAdminRules.DefaultTake)
            .Select(m => new AiCatalogueModelDto(
                m.Slug,
                m.Name,
                AiAdmin.Capabilities(m.ContextLength, m.InputModalities, m.SupportedParameters),
                AiAdmin.Pricing(m.PromptPricePerMillionUsd, m.CompletionPricePerMillionUsd, m.ImagePriceUsd, m.RequestPriceUsd),
                m.BatchCapable,
                AiCompatibilityChecker.IsBatchSlug(m.Slug),
                m.SupportsTemperature,
                registered.TryGetValue(m.Slug, out var id) ? id : null))
            .ToList();
        return new AiCatalogueResponse(matches.Count, items);
    }
}

/// <summary>
/// Use case: run a feature's canary on one model (no fallback; usage recorded as tier Test; the run is stored by the tester).
/// A failed test is a result (<c>passed</c> false), not an error. Audited (<c>ai.model.test</c>). Rate-limited at the endpoint.
/// </summary>
public sealed class RunAiModelTestHandler(
    IAiConfigStore store,
    IAiRouteProvider router,
    IAiModelTester tester,
    IAuditLogWriter auditLog,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AiModelTestRunDto> HandleAsync(RunAiModelTestCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireSuperAdmin();
        var snapshot = await AiAdmin.LoadAsync(store, router, cancellationToken);
        var model = AiAdmin.ModelOf(snapshot, command.ModelId);
        var featureKey = command.Body.FeatureKey;

        var result = await tester.RunAsync(model, featureKey, actor.ActorId, cancellationToken);

        var details = AiAdmin.Details(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["featureKey"] = featureKey,
            ["slug"] = model.Slug,
            ["passed"] = result.Passed,
            ["errorCode"] = result.ErrorCode,
            ["latencyMs"] = result.LatencyMs,
            ["costUsd"] = result.CostUsd,
            ["runId"] = result.RunId,
        });
        await auditLog.WriteAsync(
            new AuditEntry(actor.ActorId, AuditActions.AiModelTested, "AiModel", model.Id.ToString(), actor.Ip, details),
            CancellationToken.None);

        var validUntil = result.CreatedAt + AiAdmin.TestValidity;
        return new AiModelTestRunDto(
            result.RunId ?? Guid.Empty,
            model.Id,
            featureKey,
            result.Passed,
            result.ErrorCode,
            result.ErrorDetail,
            result.LatencyMs,
            result.PromptTokens,
            result.CompletionTokens,
            result.CostUsd,
            result.IngredientAccuracy,
            actor.ActorId,
            result.CreatedAt,
            validUntil,
            result.Passed && validUntil > timeProvider.GetUtcNow());
    }
}

/// <summary>Use case: a model's test history, newest first. 404 unknown model.</summary>
public sealed class ListAiModelTestsHandler(
    IAiConfigStore store,
    IAiRouteProvider router,
    IAiModelTestStore tests,
    ICurrentUser caller,
    TimeProvider timeProvider)
{
    public async Task<AiModelTestRunListResponse> HandleAsync(AiModelTestListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireSuperAdmin();
        var snapshot = await AiAdmin.LoadAsync(store, router, cancellationToken);
        var model = AiAdmin.ModelOf(snapshot, query.ModelId);
        var runs = await tests.ListForModelAsync(model.Id, query.Take ?? AiAdminRules.DefaultTake, cancellationToken);
        var now = timeProvider.GetUtcNow();
        return new AiModelTestRunListResponse([.. runs.Select(r => AiAdmin.ToDto(r, now))]);
    }
}

/// <summary>Use case: usage aggregates for a UTC day range (≤ 400 days; default the last 30), grouped by day, feature or model.</summary>
public sealed class GetAiUsageHandler(IAiUsageReader usage, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<AiUsageReportDto> HandleAsync(AiUsageQueryRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        caller.RequireSuperAdmin();
        var (from, to) = AiAdminRules.Range(request.From, request.To, timeProvider.GetUtcNow());
        var groupBy = request.GroupBy ?? AiUsageGroupBy.Day;
        var report = await usage.GetUsageAsync(
            new AiUsageQuery(StartOf(from), StartOf(to.AddDays(1)), request.Feature, request.Model, groupBy),
            cancellationToken);
        return new AiUsageReportDto(
            from,
            to,
            request.Feature,
            request.Model,
            groupBy,
            [.. report.Rows.Select(AiAdmin.ToDto)],
            AiAdmin.ToDto(report.Totals));
    }

    internal static DateTimeOffset StartOf(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}

/// <summary>Use case: the most recent failed provider calls in a UTC day range (≤ 400 days; default the last 30), newest first.</summary>
public sealed class ListAiUsageErrorsHandler(IAiUsageReader usage, ICurrentUser caller, TimeProvider timeProvider)
{
    public async Task<AiErrorListResponse> HandleAsync(AiUsageErrorsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        caller.RequireSuperAdmin();
        var (from, to) = AiAdminRules.Range(request.From, request.To, timeProvider.GetUtcNow());
        var errors = await usage.GetErrorsAsync(
            GetAiUsageHandler.StartOf(from),
            GetAiUsageHandler.StartOf(to.AddDays(1)),
            request.Feature,
            request.Model,
            request.Take ?? AiAdminRules.DefaultTake,
            cancellationToken);
        return new AiErrorListResponse(
            from,
            to,
            [.. errors.Select(e => new AiErrorEntryDto(e.CreatedAt, e.FeatureKey, e.Tier, e.RequestedModel, e.Outcome, e.HttpStatus, e.LatencyMs, e.Source))]);
    }
}

/// <summary>
/// Use case (a step of the daily job <c>POST /ops/jobs/ai-log-retention</c>, no signed-in caller): delete <c>AiCallLogs</c> rows older than 400 days in bounded batches. Returns the number
/// deleted, or null when no <see cref="IAiCallLogRetention"/> is registered yet (the run is skipped).
/// </summary>
public sealed class PurgeAiCallLogsHandler(TimeProvider timeProvider, IAiCallLogRetention? retention = null)
{
    /// <summary>Rows deleted per statement.</summary>
    public const int BatchSize = 5_000;

    /// <summary>Statements per run (at most 500,000 rows a day).</summary>
    public const int MaxBatchesPerRun = 100;

    /// <summary>The most rows one run deletes; that many means more are probably waiting.</summary>
    public const int MaxRowsPerRun = BatchSize * MaxBatchesPerRun;

    public async Task<int?> HandleAsync(CancellationToken cancellationToken)
    {
        if (retention is null)
        {
            return null;
        }

        var cutoff = timeProvider.GetUtcNow().AddDays(-AiAdminRules.MaxRangeDays);
        var total = 0;
        for (var batch = 0; batch < MaxBatchesPerRun; batch++)
        {
            var deleted = await retention.DeleteOlderThanAsync(cutoff, BatchSize, cancellationToken);
            total += deleted;
            if (deleted < BatchSize)
            {
                break;
            }
        }

        return total;
    }
}

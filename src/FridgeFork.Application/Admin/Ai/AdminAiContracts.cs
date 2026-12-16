using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;

namespace FridgeFork.Application.Admin.Ai;

/// <summary>Stable problem codes of SuperAdmin → AI Management (the <c>code</c> extension of the problem).</summary>
public static class AiAdminProblemCodes
{
    /// <summary>422: a model that is new to the route has no passing test for this feature in the last 7 days.</summary>
    public const string ModelNotTested = "ai-model-not-tested";

    /// <summary>422: the compatibility check found errors (each one is in <c>issues</c>).</summary>
    public const string ModelIncompatible = "ai-model-incompatible";

    /// <summary>422: a model id in the body is not registered.</summary>
    public const string ModelUnknown = "ai-model-unknown";

    /// <summary>422: the provider's catalogue does not list the slug (add or refresh).</summary>
    public const string ModelNotInCatalogue = "ai-model-not-in-catalogue";

    /// <summary>409: the model is assigned to a feature, so it cannot be disabled or removed.</summary>
    public const string ModelInUse = "ai-model-in-use";

    /// <summary>409: a model with this slug is already registered.</summary>
    public const string ModelExists = "ai-model-exists";

    /// <summary>409: the row changed since it was read (stale <c>rowVersion</c>): reload and try again.</summary>
    public const string ConfigChanged = "ai-config-changed";

    /// <summary>503: the AI configuration could not be read or seeded.</summary>
    public const string ConfigUnavailable = "ai-config-unavailable";

    /// <summary>503: the provider's model catalogue could not be read.</summary>
    public const string CatalogueUnavailable = "ai-catalogue-unavailable";
}

/// <summary>The role a model plays on a feature's route.</summary>
public enum AiModelRole
{
    /// <summary>The model of the first attempt.</summary>
    Primary = 0,

    /// <summary>The one-shot fallback model.</summary>
    Fallback = 1,
}

// ---------------------------------------------------------------- Shared DTOs

/// <summary>One compatibility finding (see <c>AiCompatibilityChecker</c>).</summary>
/// <param name="Code">Stable code: <c>feature-unknown</c>, <c>feature-not-built</c>, <c>sync-batch-slug</c>, <c>batch-primary-not-batch-id</c>, <c>batch-primary-not-capable</c>, <c>batch-fallback-batch-slug</c>, <c>image-input-required</c>, <c>structured-outputs-unsupported</c>, <c>context-too-short</c>, <c>model-disabled</c>, <c>same-primary-and-fallback</c>, <c>capabilities-unknown</c>.</param>
/// <param name="Severity"><c>error</c> refuses the assignment (422); <c>warning</c> is shown but does not block.</param>
/// <param name="Message">English explanation for logs and tooltips (the web app translates by <c>code</c>).</param>
/// <param name="Role">The model the finding is about, or null for the whole route.</param>
/// <param name="Slug">That model's slug, or null.</param>
public sealed record AiCompatibilityIssueDto(string Code, AiIssueSeverity Severity, string Message, AiModelRole? Role, string? Slug);

/// <summary>A model on a route, by reference.</summary>
/// <param name="Id">The registered model's id.</param>
/// <param name="Slug">The provider slug, e.g. <c>google/gemma-4-31b-it</c>.</param>
/// <param name="DisplayName">The display name.</param>
/// <param name="Enabled">False when the model is disabled.</param>
public sealed record AiModelRefDto(Guid Id, string Slug, string DisplayName, bool Enabled);

/// <summary>A model's prices (USD). Null when the provider gave none.</summary>
/// <param name="PromptPerMillionUsd">Per million prompt (input) tokens.</param>
/// <param name="CompletionPerMillionUsd">Per million completion (output) tokens.</param>
/// <param name="ImageUsd">Per input image.</param>
/// <param name="RequestUsd">Per request.</param>
public sealed record AiModelPricingDto(decimal? PromptPerMillionUsd, decimal? CompletionPerMillionUsd, decimal? ImageUsd, decimal? RequestUsd);

/// <summary>What the provider reports a model can do. Empty lists mean "unknown" (no rule is enforced on them).</summary>
/// <param name="ContextLength">The context window in tokens, or null when unknown.</param>
/// <param name="InputModalities">E.g. <c>text</c>, <c>image</c>.</param>
/// <param name="SupportedParameters">E.g. <c>temperature</c>, <c>response_format</c>, <c>structured_outputs</c>, <c>reasoning</c>.</param>
/// <param name="AcceptsImages">The input modalities include <c>image</c>.</param>
/// <param name="SupportsStructuredOutputs">The supported parameters include <c>structured_outputs</c> or <c>response_format</c>.</param>
/// <param name="Known">False when the provider reported neither modalities nor parameters (refresh the model).</param>
public sealed record AiModelCapabilitiesDto(
    int? ContextLength,
    IReadOnlyList<string> InputModalities,
    IReadOnlyList<string> SupportedParameters,
    bool AcceptsImages,
    bool SupportsStructuredOutputs,
    bool Known);

/// <summary>Usage totals for a period (test runs included: they cost money too).</summary>
/// <param name="Calls">Provider calls (rows).</param>
/// <param name="Items">Items processed (a batch row counts its items).</param>
/// <param name="PromptTokens">Prompt tokens.</param>
/// <param name="CompletionTokens">Completion tokens.</param>
/// <param name="ReasoningTokens">Reasoning tokens.</param>
/// <param name="CachedTokens">Cached prompt tokens.</param>
/// <param name="CostUsd">Cost in USD (estimated from stored prices where the provider gave none).</param>
/// <param name="Errors">Calls whose outcome is not <c>success</c>.</param>
/// <param name="ErrorRate">Errors ÷ calls (0 without calls).</param>
/// <param name="ErrorsByOutcome">The errors per outcome.</param>
/// <param name="Fallbacks">Calls served on the fallback tier.</param>
/// <param name="FallbackRate">Fallbacks ÷ calls (0 without calls).</param>
/// <param name="P50LatencyMs">Median latency, or null without calls.</param>
/// <param name="P95LatencyMs">95th-percentile latency, or null without calls.</param>
/// <param name="Key">The group: a UTC day <c>yyyy-MM-dd</c>, a feature key, a model slug, <c>yyyy-MM</c> for month-to-date or <c>total</c>.</param>
public sealed record AiUsageRowDto(
    string Key,
    long Calls,
    long Items,
    long PromptTokens,
    long CompletionTokens,
    long ReasoningTokens,
    long CachedTokens,
    decimal CostUsd,
    long Errors,
    double ErrorRate,
    IReadOnlyList<AiOutcomeCountDto> ErrorsByOutcome,
    long Fallbacks,
    double FallbackRate,
    int? P50LatencyMs,
    int? P95LatencyMs);

/// <summary>How many calls ended with one outcome.</summary>
/// <param name="Outcome">The outcome.</param>
/// <param name="Count">The number of calls.</param>
public sealed record AiOutcomeCountDto(AiCallOutcome Outcome, long Count);

/// <summary>One stored model test run (no prompt or response content).</summary>
/// <param name="Id">The run id.</param>
/// <param name="ModelId">The tested model.</param>
/// <param name="FeatureKey">The feature whose canary ran.</param>
/// <param name="Passed">The feature's own schema and validators accepted the answer.</param>
/// <param name="ErrorCode">Why it failed: <c>feature-not-testable</c>, <c>validation-failed</c>, <c>timeout</c>, <c>provider-error</c>, <c>budget-exceeded</c>, <c>ai-unavailable</c>, <c>unsupported-language</c>; null when passed.</param>
/// <param name="ErrorDetail">Plain-text detail (max 500), or null.</param>
/// <param name="LatencyMs">Run time.</param>
/// <param name="PromptTokens">Prompt tokens used.</param>
/// <param name="CompletionTokens">Completion tokens used.</param>
/// <param name="CostUsd">Cost in USD.</param>
/// <param name="IngredientAccuracy">Translation canaries only: advisory share (0–1) of ingredient names that matched the expected names.</param>
/// <param name="ActorId">The SuperAdmin who ran it, or null.</param>
/// <param name="CreatedAt">When it ran (UTC).</param>
/// <param name="ValidUntil">A passing run allows assigning the model to the feature until then (7 days).</param>
/// <param name="CountsForAssignment">Passed and still within the 7 days.</param>
public sealed record AiModelTestRunDto(
    Guid Id,
    Guid ModelId,
    string FeatureKey,
    bool Passed,
    string? ErrorCode,
    string? ErrorDetail,
    int LatencyMs,
    int PromptTokens,
    int CompletionTokens,
    decimal CostUsd,
    double? IngredientAccuracy,
    Guid? ActorId,
    DateTimeOffset CreatedAt,
    DateTimeOffset ValidUntil,
    bool CountsForAssignment);

// ---------------------------------------------------------------- Overview and settings

/// <summary>The global AI settings (the single <c>AiSettings</c> row). Durations are milliseconds.</summary>
/// <param name="AiEnabled">The global kill switch: false stops every AI call (features answer "AI unavailable").</param>
/// <param name="RequestsPerMinute">Provider requests per minute (1–1,000).</param>
/// <param name="MaxRequestsPerDay">Provider requests per UTC day (1–100,000).</param>
/// <param name="MaxRetryAttempts">Default retries per call (1–10).</param>
/// <param name="RetryBaseDelayMs">First retry delay (100–60,000 ms).</param>
/// <param name="MaxRetryDelayMs">Longest retry delay (1,000–600,000 ms, at least the base delay).</param>
/// <param name="AttemptTimeoutMs">Default timeout of one HTTP attempt (5,000–1,800,000 ms).</param>
/// <param name="TotalTimeoutMs">Default timeout of one call with retries (at least the attempt timeout, at most 7,200,000 ms).</param>
/// <param name="Temperature">Default temperature (0–2), sent only to models whose <c>sendsTemperature</c> is true.</param>
/// <param name="MaxOutputTokens">Output-token cap of synchronous calls (256–262,144).</param>
/// <param name="BulkMaxOutputTokens">Output-token cap of batch calls (256–262,144).</param>
/// <param name="StructuredOutputs">Global switch for strict JSON-schema answers (a route can only turn it off).</param>
public sealed record AiSettingsDto(
    bool AiEnabled,
    int RequestsPerMinute,
    int MaxRequestsPerDay,
    int MaxRetryAttempts,
    int RetryBaseDelayMs,
    int MaxRetryDelayMs,
    int AttemptTimeoutMs,
    int TotalTimeoutMs,
    double Temperature,
    int MaxOutputTokens,
    int BulkMaxOutputTokens,
    bool StructuredOutputs);

/// <summary>
/// The new global settings (<c>PUT /api/v1/admin/ai/settings</c>): every field, with the ranges of <see cref="AiSettingsDto"/>.
/// There is no rowVersion: the last write wins.
/// </summary>
public sealed record UpdateAiSettingsRequest(
    [property: System.Text.Json.Serialization.JsonRequired] bool AiEnabled,
    [property: System.Text.Json.Serialization.JsonRequired] int RequestsPerMinute,
    [property: System.Text.Json.Serialization.JsonRequired] int MaxRequestsPerDay,
    [property: System.Text.Json.Serialization.JsonRequired] int MaxRetryAttempts,
    [property: System.Text.Json.Serialization.JsonRequired] int RetryBaseDelayMs,
    [property: System.Text.Json.Serialization.JsonRequired] int MaxRetryDelayMs,
    [property: System.Text.Json.Serialization.JsonRequired] int AttemptTimeoutMs,
    [property: System.Text.Json.Serialization.JsonRequired] int TotalTimeoutMs,
    [property: System.Text.Json.Serialization.JsonRequired] double Temperature,
    [property: System.Text.Json.Serialization.JsonRequired] int MaxOutputTokens,
    [property: System.Text.Json.Serialization.JsonRequired] int BulkMaxOutputTokens,
    [property: System.Text.Json.Serialization.JsonRequired] bool StructuredOutputs);

/// <summary>The landing card of SuperAdmin → AI Management.</summary>
/// <param name="Provider"><c>Ai:Provider</c>: <c>Fake</c> (no real calls), <c>OpenRouter</c> or <c>Gemini</c>.</param>
/// <param name="ApiKeyConfigured">Whether the provider's API key is configured (the key itself is never shown).</param>
/// <param name="RealCalls">True when AI calls reach a real provider.</param>
/// <param name="AiEnabled">The kill switch: false stops every AI call.</param>
/// <param name="Settings">The global settings.</param>
/// <param name="MonthToDate">Usage from the first day of the current UTC month until now (<c>key</c> = <c>yyyy-MM</c>).</param>
/// <param name="FeatureCount">Routable features.</param>
/// <param name="EnabledFeatureCount">Features switched on.</param>
/// <param name="ModelCount">Registered models.</param>
/// <param name="ConfigVersion">Bumped by every configuration write.</param>
/// <param name="SeededAt">When the configuration was seeded (UTC).</param>
/// <param name="UpdatedAt">Last configuration write (UTC).</param>
public sealed record AiOverviewDto(
    string Provider,
    bool ApiKeyConfigured,
    bool RealCalls,
    bool AiEnabled,
    AiSettingsDto Settings,
    AiUsageRowDto MonthToDate,
    int FeatureCount,
    int EnabledFeatureCount,
    int ModelCount,
    long ConfigVersion,
    DateTimeOffset SeededAt,
    DateTimeOffset UpdatedAt);

// ---------------------------------------------------------------- Features

/// <summary>
/// A route's parameters: each override (null = the global setting) next to the effective value the router uses. Durations
/// are milliseconds.
/// </summary>
/// <param name="AttemptTimeoutMs">Override of one HTTP attempt's timeout, or null.</param>
/// <param name="EffectiveAttemptTimeoutMs">The attempt timeout in use.</param>
/// <param name="TotalTimeoutMs">Override of the total timeout, or null. For a user-facing feature it is one budget for primary plus fallback.</param>
/// <param name="EffectiveTotalTimeoutMs">The total timeout in use.</param>
/// <param name="EffectiveCallTimeoutMs">One model call with its retries (user-facing: at most half the total).</param>
/// <param name="MaxRetries">Override of the retries, or null.</param>
/// <param name="EffectiveMaxRetries">The retries in use.</param>
/// <param name="TransientRetries">Override of the transient (408/429/5xx/network) retries, or null (= max retries).</param>
/// <param name="EffectiveTransientRetries">The transient retries in use.</param>
/// <param name="Temperature">Override of the temperature, or null.</param>
/// <param name="EffectiveTemperature">The temperature in use (sent only to models with <c>sendsTemperature</c>).</param>
/// <param name="MaxOutputTokens">Override of the output-token cap, or null.</param>
/// <param name="EffectiveMaxOutputTokens">The output-token cap in use.</param>
/// <param name="StructuredOutputs">The route's switch (it can only turn the global one off).</param>
/// <param name="EffectiveStructuredOutputs">Global switch and route switch.</param>
/// <param name="ImageFirst">Requests with images send the image before the text (vision).</param>
/// <param name="DataCollectionDeny">Providers that keep prompts are refused (<c>data_collection: deny</c>); seeded on for vision.</param>
public sealed record AiFeatureParametersDto(
    int? AttemptTimeoutMs,
    int EffectiveAttemptTimeoutMs,
    int? TotalTimeoutMs,
    int EffectiveTotalTimeoutMs,
    int EffectiveCallTimeoutMs,
    int? MaxRetries,
    int EffectiveMaxRetries,
    int? TransientRetries,
    int EffectiveTransientRetries,
    double? Temperature,
    double EffectiveTemperature,
    int? MaxOutputTokens,
    int EffectiveMaxOutputTokens,
    bool StructuredOutputs,
    bool EffectiveStructuredOutputs,
    bool ImageFirst,
    bool DataCollectionDeny);

/// <summary>A feature's usage in the last 24 hours (test runs included).</summary>
/// <param name="Calls">Provider calls.</param>
/// <param name="Errors">Calls that did not succeed.</param>
/// <param name="ErrorRate">Errors ÷ calls (0 without calls).</param>
/// <param name="Fallbacks">Calls served by the fallback model.</param>
/// <param name="FallbackRate">Fallbacks ÷ calls (0 without calls).</param>
/// <param name="SuccessRate">1 − error rate (1 without calls).</param>
/// <param name="CostUsd">Cost in USD.</param>
/// <param name="P95LatencyMs">95th-percentile latency, or null.</param>
public sealed record AiFeatureUsageSummaryDto(
    long Calls,
    long Errors,
    double ErrorRate,
    long Fallbacks,
    double FallbackRate,
    double SuccessRate,
    decimal CostUsd,
    int? P95LatencyMs);

/// <summary>One routable AI feature and its route.</summary>
/// <param name="Key">The feature key, e.g. <c>translate-user-recipe</c>.</param>
/// <param name="Mode"><c>sync</c> (chat completions) or <c>batch</c> (the provider's batch API).</param>
/// <param name="UserFacing">Runs inside a user's request (the total timeout is one budget for primary plus fallback).</param>
/// <param name="NeedsImage">The model must accept image input.</param>
/// <param name="MinContextLength">The smallest context window the feature needs.</param>
/// <param name="CanBeEnabled">False for a reserved feature that is not built (none today: every listed feature can be switched on).</param>
/// <param name="NotBuilt">The opposite of <c>canBeEnabled</c>: show "not built".</param>
/// <param name="Testable">The feature has a canary, so models can be tested for it.</param>
/// <param name="Enabled">The feature's switch.</param>
/// <param name="Available">Enabled and the global kill switch is off.</param>
/// <param name="Primary">The primary model.</param>
/// <param name="Fallback">The fallback model, or null.</param>
/// <param name="Parameters">Overrides and effective values.</param>
/// <param name="Existing">Seeded from the configuration and not changed since ("existing, not re-tested").</param>
/// <param name="UpdatedAt">Last change (UTC).</param>
/// <param name="UpdatedBy">Who changed it last, or null (the seed).</param>
/// <param name="RowVersion">Send it back with <c>PUT</c> (base64); a stale one answers 409 <c>ai-config-changed</c>.</param>
/// <param name="Last24h">Usage of the last 24 hours.</param>
public sealed record AiFeatureDto(
    string Key,
    AiExecutionMode Mode,
    bool UserFacing,
    bool NeedsImage,
    int MinContextLength,
    bool CanBeEnabled,
    bool NotBuilt,
    bool Testable,
    bool Enabled,
    bool Available,
    AiModelRefDto Primary,
    AiModelRefDto? Fallback,
    AiFeatureParametersDto Parameters,
    bool Existing,
    DateTimeOffset UpdatedAt,
    Guid? UpdatedBy,
    string RowVersion,
    AiFeatureUsageSummaryDto Last24h);

/// <summary>Every routable feature.</summary>
/// <param name="AiEnabled">The global kill switch: false stops every feature.</param>
/// <param name="Items">In catalogue order.</param>
public sealed record AiFeatureListResponse(bool AiEnabled, IReadOnlyList<AiFeatureDto> Items);

/// <summary>Whether a model may be (or stay) assigned to a feature's route under the "test before activation" rule.</summary>
/// <param name="ModelId">The model.</param>
/// <param name="Slug">Its slug.</param>
/// <param name="Role">Its role on the (proposed) route.</param>
/// <param name="NewToRoute">The model is not on the current route in any role.</param>
/// <param name="TestRequired">New to the route: a passing test for this feature within 7 days is needed.</param>
/// <param name="LatestPassing">The newest passing test of the model for the feature within 7 days, or null.</param>
/// <param name="Satisfied">No test is required, or a passing one exists.</param>
public sealed record AiModelTestStatusDto(
    Guid ModelId,
    string Slug,
    AiModelRole Role,
    bool NewToRoute,
    bool TestRequired,
    AiModelTestRunDto? LatestPassing,
    bool Satisfied);

/// <summary>One feature with its compatibility and test status.</summary>
/// <param name="Feature">The feature and its route.</param>
/// <param name="Issues">The compatibility findings of the current route (errors would refuse a save).</param>
/// <param name="PrimaryTest">The primary model's latest passing test for this feature.</param>
/// <param name="FallbackTest">The fallback model's, or null without a fallback.</param>
public sealed record AiFeatureDetailDto(
    AiFeatureDto Feature,
    IReadOnlyList<AiCompatibilityIssueDto> Issues,
    AiModelTestStatusDto PrimaryTest,
    AiModelTestStatusDto? FallbackTest);

/// <summary>
/// A feature's new route (<c>PUT /api/v1/admin/ai/features/{key}</c>). Every field is written as given: null clears an override.
/// Durations are milliseconds.
/// </summary>
/// <param name="Enabled">The feature's switch (a feature that is not built cannot be switched on).</param>
/// <param name="PrimaryModelId">The primary model (registered).</param>
/// <param name="FallbackModelId">The fallback model, different from the primary, or null.</param>
/// <param name="AttemptTimeoutMs">2,000–1,800,000, or null (global). User-facing features: at most 240,000.</param>
/// <param name="TotalTimeoutMs">At least the attempt timeout, at most 7,200,000, or null (global). User-facing features: at most 240,000.</param>
/// <param name="MaxRetries">1–10, or null (global).</param>
/// <param name="TransientRetries">1–10, or null (= max retries).</param>
/// <param name="Temperature">0–2, or null (global).</param>
/// <param name="MaxOutputTokens">256–262,144, or null (global).</param>
/// <param name="StructuredOutputs">The route's switch.</param>
/// <param name="ImageFirst">Requests with images send the image before the text (only matters for vision).</param>
/// <param name="DataCollectionDeny">Refuse providers that keep prompts (<c>data_collection: deny</c>); applies to every request of the route.</param>
/// <param name="RowVersion">The <c>rowVersion</c> read with the feature (base64).</param>
public sealed record UpdateAiFeatureRequest(
    [property: System.Text.Json.Serialization.JsonRequired] bool Enabled,
    [property: System.Text.Json.Serialization.JsonRequired] Guid PrimaryModelId,
    Guid? FallbackModelId,
    int? AttemptTimeoutMs,
    int? TotalTimeoutMs,
    int? MaxRetries,
    int? TransientRetries,
    double? Temperature,
    int? MaxOutputTokens,
    [property: System.Text.Json.Serialization.JsonRequired] bool StructuredOutputs,
    [property: System.Text.Json.Serialization.JsonRequired] bool ImageFirst,
    [property: System.Text.Json.Serialization.JsonRequired] bool DataCollectionDeny,
    string RowVersion);

/// <summary>A route update: the feature from the URL and the body.</summary>
/// <param name="FeatureKey">The feature (route).</param>
/// <param name="Body">The new route.</param>
public sealed record UpdateAiFeatureCommand(string FeatureKey, UpdateAiFeatureRequest Body);

/// <summary>The saved route and the warnings that did not block it.</summary>
/// <param name="Feature">The feature after the save.</param>
/// <param name="Warnings">Compatibility warnings (e.g. <c>capabilities-unknown</c>).</param>
public sealed record UpdateAiFeatureResponse(AiFeatureDto Feature, IReadOnlyList<AiCompatibilityIssueDto> Warnings);

/// <summary>A proposed assignment to dry-run (<c>POST /api/v1/admin/ai/features/{key}/check</c>). Nothing is saved.</summary>
/// <param name="Enabled">The proposed switch.</param>
/// <param name="PrimaryModelId">The proposed primary model.</param>
/// <param name="FallbackModelId">The proposed fallback model, or null.</param>
/// <param name="StructuredOutputs">The proposed route switch, or null to keep the current one.</param>
public sealed record CheckAiFeatureRequest(
    [property: System.Text.Json.Serialization.JsonRequired] bool Enabled,
    [property: System.Text.Json.Serialization.JsonRequired] Guid PrimaryModelId,
    Guid? FallbackModelId,
    bool? StructuredOutputs);

/// <summary>A dry-run: the feature from the URL and the body.</summary>
/// <param name="FeatureKey">The feature (route).</param>
/// <param name="Body">The proposal.</param>
public sealed record CheckAiFeatureCommand(string FeatureKey, CheckAiFeatureRequest Body);

/// <summary>The dry-run result: what a save of this proposal would answer.</summary>
/// <param name="Compatible">No compatibility error.</param>
/// <param name="TestRequirementMet">Every model new to the route has a passing test for the feature within 7 days.</param>
/// <param name="CanSave">Compatible and the test requirement is met.</param>
/// <param name="Issues">Every finding, errors and warnings.</param>
/// <param name="Primary">The proposed primary's test status.</param>
/// <param name="Fallback">The proposed fallback's, or null.</param>
public sealed record CheckAiFeatureResponse(
    bool Compatible,
    bool TestRequirementMet,
    bool CanSave,
    IReadOnlyList<AiCompatibilityIssueDto> Issues,
    AiModelTestStatusDto Primary,
    AiModelTestStatusDto? Fallback);

/// <summary>A feature from the URL.</summary>
/// <param name="FeatureKey">The feature key.</param>
public sealed record AiFeatureKeyQuery(string FeatureKey);

// ---------------------------------------------------------------- Models

/// <summary>Where a model is assigned.</summary>
/// <param name="FeatureKey">The feature.</param>
/// <param name="Role">Primary or fallback.</param>
/// <param name="FeatureEnabled">Whether that feature is switched on.</param>
public sealed record AiModelAssignmentDto(string FeatureKey, AiModelRole Role, bool FeatureEnabled);

/// <summary>A registered model.</summary>
/// <param name="Id">The model id.</param>
/// <param name="Slug">The provider slug (unique).</param>
/// <param name="DisplayName">The display name.</param>
/// <param name="Provider">The provider, e.g. <c>OpenRouter</c>.</param>
/// <param name="Enabled">Disabled models cannot be assigned.</param>
/// <param name="Source"><c>seeded</c> (from the configuration) or <c>added</c> (from the catalogue).</param>
/// <param name="Capabilities">The capability snapshot.</param>
/// <param name="Pricing">The price snapshot.</param>
/// <param name="BatchCapable">The provider lists a <c>:batch</c> id for it.</param>
/// <param name="IsBatchSlug">The slug ends with <c>:batch</c> (batch API only; never a real-time feature).</param>
/// <param name="SendsTemperature">The temperature is sent to this model.</param>
/// <param name="DisableReasoning">Requests ask the model not to reason.</param>
/// <param name="CreatedAt">Registered (UTC).</param>
/// <param name="RefreshedAt">The snapshot was last re-read from the catalogue (UTC), or null.</param>
/// <param name="RowVersion">Send it back with <c>PATCH</c> (base64).</param>
/// <param name="AssignedTo">The routes that use it.</param>
/// <param name="LatestTests">The newest test run per feature, newest first.</param>
public sealed record AiModelDto(
    Guid Id,
    string Slug,
    string DisplayName,
    string Provider,
    bool Enabled,
    AiModelSource Source,
    AiModelCapabilitiesDto Capabilities,
    AiModelPricingDto Pricing,
    bool BatchCapable,
    bool IsBatchSlug,
    bool SendsTemperature,
    bool DisableReasoning,
    DateTimeOffset CreatedAt,
    DateTimeOffset? RefreshedAt,
    string RowVersion,
    IReadOnlyList<AiModelAssignmentDto> AssignedTo,
    IReadOnlyList<AiModelTestRunDto> LatestTests);

/// <summary>The model registry.</summary>
/// <param name="Items">By slug.</param>
public sealed record AiModelListResponse(IReadOnlyList<AiModelDto> Items);

/// <summary>A model to register from the provider's catalogue (<c>POST /api/v1/admin/ai/models</c>).</summary>
/// <param name="Slug">The exact slug the catalogue lists (max 140), e.g. <c>mistralai/mistral-large-3</c>.</param>
/// <param name="DisplayName">Optional name (1–200 chars plain text); default the catalogue's name.</param>
/// <param name="Enabled">Optional; default true.</param>
public sealed record AddAiModelRequest(string Slug, string? DisplayName, bool? Enabled);

/// <summary>
/// A partial model update (<c>PATCH /api/v1/admin/ai/models/{id}</c>). Null leaves a value as it is; at least one value is required.
/// </summary>
/// <param name="Enabled">False disables it (409 <c>ai-model-in-use</c> while assigned).</param>
/// <param name="DisplayName">1–200 chars plain text.</param>
/// <param name="SendsTemperature">Send the temperature to this model.</param>
/// <param name="DisableReasoning">Ask the model not to reason.</param>
/// <param name="RowVersion">The <c>rowVersion</c> read with the model (base64).</param>
public sealed record UpdateAiModelRequest(bool? Enabled, string? DisplayName, bool? SendsTemperature, bool? DisableReasoning, string RowVersion);

/// <summary>A model update: the model from the URL and the body.</summary>
/// <param name="ModelId">The model (route).</param>
/// <param name="Body">The changes.</param>
public sealed record UpdateAiModelCommand(Guid ModelId, UpdateAiModelRequest Body);

/// <summary>A model from the URL (get, delete, refresh).</summary>
/// <param name="ModelId">The model.</param>
public sealed record AiModelIdCommand(Guid ModelId);

/// <summary>A model test to run (<c>POST /api/v1/admin/ai/models/{id}/tests</c>).</summary>
/// <param name="FeatureKey">The feature whose canary runs (a built feature).</param>
public sealed record RunAiModelTestRequest(string FeatureKey);

/// <summary>A test run: the model from the URL and the body.</summary>
/// <param name="ModelId">The model (route).</param>
/// <param name="Body">The feature.</param>
public sealed record RunAiModelTestCommand(Guid ModelId, RunAiModelTestRequest Body);

/// <summary>A model's test history (<c>GET /api/v1/admin/ai/models/{id}/tests</c>).</summary>
/// <param name="ModelId">The model (route).</param>
/// <param name="Take">1–200 (default 50).</param>
public sealed record AiModelTestListQuery(Guid ModelId, int? Take);

/// <summary>A model's test runs.</summary>
/// <param name="Items">Newest first.</param>
public sealed record AiModelTestRunListResponse(IReadOnlyList<AiModelTestRunDto> Items);

// ---------------------------------------------------------------- Catalogue

/// <summary>The provider's model list, filtered (<c>GET /api/v1/admin/ai/catalogue</c>).</summary>
/// <param name="Search">Matches slug or name (case-insensitive, max 100 chars), or null.</param>
/// <param name="Input">Only models that accept this input modality (<c>text</c>, <c>image</c>, <c>file</c>, <c>audio</c>, <c>video</c>), or null.</param>
/// <param name="Batch">True: only batch-capable models; false: only non-<c>:batch</c> slugs; null: all.</param>
/// <param name="Take">1–200 (default 50).</param>
/// <param name="Refresh">True re-reads the provider list instead of the 1-hour cache.</param>
public sealed record AiCatalogueQuery(string? Search, string? Input, bool? Batch, int? Take, bool? Refresh);

/// <summary>One model the provider offers.</summary>
/// <param name="Slug">The provider slug.</param>
/// <param name="Name">The provider's name.</param>
/// <param name="Capabilities">What it can do.</param>
/// <param name="Pricing">Its prices.</param>
/// <param name="BatchCapable">A <c>:batch</c> id exists for it.</param>
/// <param name="IsBatchSlug">The slug ends with <c>:batch</c>.</param>
/// <param name="SupportsTemperature">The supported parameters include <c>temperature</c>.</param>
/// <param name="RegisteredModelId">The registered model with this slug, or null when not registered.</param>
public sealed record AiCatalogueModelDto(
    string Slug,
    string Name,
    AiModelCapabilitiesDto Capabilities,
    AiModelPricingDto Pricing,
    bool BatchCapable,
    bool IsBatchSlug,
    bool SupportsTemperature,
    Guid? RegisteredModelId);

/// <summary>The filtered catalogue.</summary>
/// <param name="Total">Matching models before <c>take</c>.</param>
/// <param name="Items">At most <c>take</c>, by slug.</param>
public sealed record AiCatalogueResponse(int Total, IReadOnlyList<AiCatalogueModelDto> Items);

// ---------------------------------------------------------------- Usage

/// <summary>
/// A usage query (<c>GET /api/v1/admin/ai/usage</c>). Days are UTC and inclusive; the range is at most 400 days. Default: the
/// last 30 days up to today.
/// </summary>
/// <param name="From">First day, or null (30 days before <c>to</c>).</param>
/// <param name="To">Last day, or null (today).</param>
/// <param name="Feature">A feature key, or null.</param>
/// <param name="Model">A requested model slug, or null.</param>
/// <param name="GroupBy"><c>day</c> (default), <c>feature</c> or <c>model</c>.</param>
public sealed record AiUsageQueryRequest(DateOnly? From, DateOnly? To, string? Feature, string? Model, AiUsageGroupBy? GroupBy);

/// <summary>Usage aggregates.</summary>
/// <param name="From">First day (UTC, inclusive).</param>
/// <param name="To">Last day (UTC, inclusive).</param>
/// <param name="Feature">The feature filter, or null.</param>
/// <param name="Model">The model filter, or null.</param>
/// <param name="GroupBy">The grouping.</param>
/// <param name="Rows">One row per group, ordered by key.</param>
/// <param name="Totals">All groups together (<c>key</c> = <c>total</c>).</param>
public sealed record AiUsageReportDto(
    DateOnly From,
    DateOnly To,
    string? Feature,
    string? Model,
    AiUsageGroupBy GroupBy,
    IReadOnlyList<AiUsageRowDto> Rows,
    AiUsageRowDto Totals);

/// <summary>Recent failed calls (<c>GET /api/v1/admin/ai/usage/errors</c>); the same range rules as the usage query.</summary>
/// <param name="From">First day, or null (30 days before <c>to</c>).</param>
/// <param name="To">Last day, or null (today).</param>
/// <param name="Feature">A feature key, or null.</param>
/// <param name="Model">A requested model slug, or null.</param>
/// <param name="Take">1–200 (default 50).</param>
public sealed record AiUsageErrorsQuery(DateOnly? From, DateOnly? To, string? Feature, string? Model, int? Take);

/// <summary>One failed provider call (no content, no user).</summary>
/// <param name="CreatedAt">When (UTC).</param>
/// <param name="FeatureKey">The feature.</param>
/// <param name="Tier"><c>primary</c>, <c>fallback</c> or <c>test</c>.</param>
/// <param name="RequestedModel">The slug that was asked for.</param>
/// <param name="Outcome">How it ended.</param>
/// <param name="HttpStatus">The provider's HTTP status, or null.</param>
/// <param name="LatencyMs">How long it took.</param>
/// <param name="Source"><c>api</c> or <c>importer</c>.</param>
public sealed record AiErrorEntryDto(
    DateTimeOffset CreatedAt,
    string FeatureKey,
    AiCallTier Tier,
    string RequestedModel,
    AiCallOutcome Outcome,
    int? HttpStatus,
    int LatencyMs,
    AiCallSource Source);

/// <summary>Recent failed calls.</summary>
/// <param name="From">First day (UTC, inclusive).</param>
/// <param name="To">Last day (UTC, inclusive).</param>
/// <param name="Items">Newest first.</param>
public sealed record AiErrorListResponse(DateOnly From, DateOnly To, IReadOnlyList<AiErrorEntryDto> Items);

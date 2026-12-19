using FridgeFork.Domain.Ai;

namespace FridgeFork.Application.Translation.Ai.Routing;

public enum AiIssueSeverity
{
    /// <summary>The assignment is refused (HTTP 422 in the admin API).</summary>
    Error = 0,

    /// <summary>Shown to the admin but does not block: the data to decide is missing (for example a seeded model never refreshed).</summary>
    Warning = 1,
}

/// <summary>One compatibility finding. <c>Code</c> is stable (the frontend maps it to a translated message). <c>Role</c> is "primary", "fallback" or null.</summary>
public sealed record AiCompatibilityIssue(string Code, AiIssueSeverity Severity, string Message, string? Role = null, string? Slug = null);

/// <summary>The proposed assignment to check. <c>StructuredOutputs</c> is the route's effective value (global switch and route switch).</summary>
public sealed record AiCompatibilityInput(
    string FeatureKey,
    bool Enabled,
    AiModelConfig Primary,
    AiModelConfig? Fallback,
    bool StructuredOutputs);

/// <summary>Stable issue codes of <see cref="AiCompatibilityChecker"/>.</summary>
public static class AiCompatibilityCodes
{
    public const string FeatureUnknown = "feature-unknown";
    public const string FeatureNotBuilt = "feature-not-built";
    public const string SyncBatchSlug = "sync-batch-slug";
    public const string BatchPrimaryNotBatchId = "batch-primary-not-batch-id";
    public const string BatchPrimaryNotCapable = "batch-primary-not-capable";
    public const string BatchFallbackBatchSlug = "batch-fallback-batch-slug";
    public const string ImageInputRequired = "image-input-required";
    public const string StructuredOutputsUnsupported = "structured-outputs-unsupported";
    public const string ContextTooShort = "context-too-short";
    public const string ModelDisabled = "model-disabled";
    public const string SamePrimaryAndFallback = "same-primary-and-fallback";
    public const string CapabilitiesUnknown = "capabilities-unknown";
    public const string FallbackNotAllowed = "fallback-not-allowed";
}

/// <summary>
/// Pure compatibility rules for assigning models to a feature. Used on every assignment (errors refuse it) and as an admin dry-run.
/// <list type="bullet">
/// <item>A synchronous route never uses a <c>:batch</c> slug (a batch-only model never serves real-time work).</item>
/// <item>A batch route's primary is a <c>:batch</c> id the provider lists (<c>BatchCapable</c>); its fallback is a synchronous model (no <c>:batch</c> slug).</item>
/// <item>Vision needs the <c>image</c> input modality.</item>
/// <item>With structured outputs on, the model must list <c>structured_outputs</c> or <c>response_format</c>.</item>
/// <item>The context length must reach the feature's minimum.</item>
/// <item>Both models are enabled, and the primary differs from the fallback.</item>
/// <item>A feature that is reserved but not built (<c>CanBeEnabled</c> false; none today) cannot be enabled.</item>
/// </list>
/// A capability the provider never reported (empty lists, null context) cannot be judged: it gives a warning, not an error, so
/// seeded "existing" assignments stay valid until the model is refreshed.
/// </summary>
public static class AiCompatibilityChecker
{
    public const string BatchSuffix = ":batch";

    public static IReadOnlyList<AiCompatibilityIssue> Check(AiCompatibilityInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var issues = new List<AiCompatibilityIssue>();
        var feature = AiFeatureCatalog.Find(input.FeatureKey);
        if (feature is null)
        {
            issues.Add(new(AiCompatibilityCodes.FeatureUnknown, AiIssueSeverity.Error, $"'{input.FeatureKey}' is not an AI feature."));
            return issues;
        }

        if (input.Enabled && !feature.CanBeEnabled)
        {
            issues.Add(new(AiCompatibilityCodes.FeatureNotBuilt, AiIssueSeverity.Error, "This feature is not built yet and cannot be enabled."));
        }

        if (input.Fallback is not null && string.Equals(input.Primary.Slug, input.Fallback.Slug, StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new(AiCompatibilityCodes.SamePrimaryAndFallback, AiIssueSeverity.Error, "The fallback model must differ from the primary model.", "fallback", input.Fallback.Slug));
        }

        if (input.Fallback is not null && !feature.FallbackAllowed)
        {
            issues.Add(new(AiCompatibilityCodes.FallbackNotAllowed, AiIssueSeverity.Error, "This feature must not have a fallback model: a second opinion has to stay independent of the model that made the first.", "fallback", input.Fallback.Slug));
        }

        CheckModel(issues, input, feature, input.Primary, "primary");
        if (input.Fallback is not null)
        {
            CheckModel(issues, input, feature, input.Fallback, "fallback");
        }

        return issues;
    }

    /// <summary>True when no issue is an error.</summary>
    public static bool IsCompatible(IReadOnlyList<AiCompatibilityIssue> issues) =>
        issues.All(issue => issue.Severity != AiIssueSeverity.Error);

    public static bool IsBatchSlug(string slug) => slug.EndsWith(BatchSuffix, StringComparison.OrdinalIgnoreCase);

    private static void CheckModel(List<AiCompatibilityIssue> issues, AiCompatibilityInput input, AiFeatureInfo feature, AiModelConfig model, string role)
    {
        void Add(string code, AiIssueSeverity severity, string message) => issues.Add(new(code, severity, message, role, model.Slug));

        if (!model.Enabled)
        {
            Add(AiCompatibilityCodes.ModelDisabled, AiIssueSeverity.Error, "The model is disabled.");
        }

        var isBatchSlug = IsBatchSlug(model.Slug);
        if (feature.Mode == AiExecutionMode.Sync)
        {
            if (isBatchSlug)
            {
                Add(AiCompatibilityCodes.SyncBatchSlug, AiIssueSeverity.Error, "A ':batch' model is batch-only and cannot serve a real-time feature.");
            }
        }
        else if (role == "primary")
        {
            if (!isBatchSlug)
            {
                Add(AiCompatibilityCodes.BatchPrimaryNotBatchId, AiIssueSeverity.Error, "A batch feature's primary model must be a ':batch' model id.");
            }
            else if (!model.BatchCapable)
            {
                Add(AiCompatibilityCodes.BatchPrimaryNotCapable, AiIssueSeverity.Error, "The provider does not list this model for the batch API.");
            }
        }
        else if (isBatchSlug)
        {
            Add(AiCompatibilityCodes.BatchFallbackBatchSlug, AiIssueSeverity.Error, "A batch feature's fallback model runs synchronously, so it cannot be a ':batch' model.");
        }

        if (feature.NeedsImage)
        {
            if (!model.InputModalitiesKnown)
            {
                Add(AiCompatibilityCodes.CapabilitiesUnknown, AiIssueSeverity.Warning, "The model's input modalities are unknown (refresh the model).");
            }
            else if (!model.InputModalities.Contains("image", StringComparer.OrdinalIgnoreCase))
            {
                Add(AiCompatibilityCodes.ImageInputRequired, AiIssueSeverity.Error, "This feature reads photos: the model must accept image input.");
            }
        }

        // The structured-output rule applies to calls through chat completions; the batch endpoint uses the same request body.
        if (input.StructuredOutputs)
        {
            if (!model.SupportedParametersKnown)
            {
                Add(AiCompatibilityCodes.CapabilitiesUnknown, AiIssueSeverity.Warning, "The model's supported parameters are unknown (refresh the model).");
            }
            else if (!model.SupportedParameters.Contains("structured_outputs", StringComparer.OrdinalIgnoreCase)
                     && !model.SupportedParameters.Contains("response_format", StringComparer.OrdinalIgnoreCase))
            {
                Add(AiCompatibilityCodes.StructuredOutputsUnsupported, AiIssueSeverity.Error, "Structured outputs are on, but the model supports neither 'structured_outputs' nor 'response_format'.");
            }
        }

        if (model.ContextLength is { } context && context < feature.MinContextLength)
        {
            Add(AiCompatibilityCodes.ContextTooShort, AiIssueSeverity.Error, $"The model's context ({context}) is below the {feature.MinContextLength} tokens this feature needs.");
        }
    }
}

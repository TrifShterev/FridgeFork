using System.Text.RegularExpressions;
using FluentValidation;
using FridgeFork.Application.Common;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;

namespace FridgeFork.Application.Admin.Ai;

/// <summary>The input rules shared by the AI Management validators (the ranges match <c>AiOptionsValidator</c>).</summary>
public static partial class AiAdminRules
{
    public const int MaxFeatureKeyLength = 64;
    public const int MaxSlugLength = 140;
    public const int MaxDisplayNameLength = 200;
    public const int MaxSearchLength = 100;
    public const int MaxTake = 200;
    public const int DefaultTake = 50;

    /// <summary>The longest usage range, in days (also the call-log retention).</summary>
    public const int MaxRangeDays = 400;

    /// <summary>The default usage range, in days.</summary>
    public const int DefaultRangeDays = 30;

    /// <summary>A user-facing feature runs inside a user's request: its timeouts stay below an ingress limit (about 240 s).</summary>
    public const int MaxUserFacingTimeoutMs = 240_000;

    public const int MinAttemptTimeoutMs = 2_000;
    public const int MaxAttemptTimeoutMs = 1_800_000;
    public const int MaxTotalTimeoutMs = 7_200_000;
    public const int MinRetries = 1;
    public const int MaxRetries = 10;
    public const double MaxTemperature = 2;
    public const int MinOutputTokens = 256;
    public const int MaxOutputTokens = 262_144;

    /// <summary>The input modalities the catalogue filter accepts.</summary>
    public static IReadOnlyList<string> InputModalities { get; } = ["text", "image", "file", "audio", "video"];

    /// <summary>An OpenRouter slug: <c>vendor/model</c>, optionally with a <c>:variant</c> such as <c>:batch</c>.</summary>
    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,59}/[A-Za-z0-9][A-Za-z0-9._:-]{0,79}\z", RegexOptions.CultureInvariant)]
    public static partial Regex SlugPattern();

    /// <summary>A feature key: lower-case letters, digits and hyphens.</summary>
    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,63}\z", RegexOptions.CultureInvariant)]
    public static partial Regex FeatureKeyPattern();

    public static bool IsSlug(string? slug) => slug is not null && slug.Length <= MaxSlugLength && SlugPattern().IsMatch(slug);

    /// <summary>The effective UTC day range of a usage query (defaults: the last 30 days up to today).</summary>
    public static (DateOnly From, DateOnly To) Range(DateOnly? from, DateOnly? to, DateTimeOffset now)
    {
        var last = to ?? DateOnly.FromDateTime(now.UtcDateTime);
        var first = from ?? last.AddDays(-(DefaultRangeDays - 1));
        return (first, last);
    }

    /// <summary>The usage range rule: from ≤ to, at most <see cref="MaxRangeDays"/> days.</summary>
    public static bool IsValidRange(DateOnly? from, DateOnly? to, DateTimeOffset now)
    {
        var (first, last) = Range(from, to, now);
        return first <= last && last.DayNumber - first.DayNumber + 1 <= MaxRangeDays;
    }

    internal static IRuleBuilderOptions<T, string?> FeatureKey<T>(this IRuleBuilder<T, string?> rule) =>
        rule.NotEmpty().MaximumLength(MaxFeatureKeyLength)
            .Must(key => key is null || FeatureKeyPattern().IsMatch(key))
            .WithMessage("'{PropertyName}' must be a feature key (lower-case letters, digits and hyphens).");

    internal static IRuleBuilderOptions<T, string?> RowVersion<T>(this IRuleBuilder<T, string?> rule) =>
        rule.NotEmpty().Must(value => AiRowVersion.TryDecode(value, out _))
            .WithMessage("'{PropertyName}' must be the base64 rowVersion read with the item.");

    internal static IRuleBuilderOptions<T, string?> DisplayName<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(name => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= MaxDisplayNameLength)
            .WithMessage($"'{{PropertyName}}' must be 1–{MaxDisplayNameLength} characters.")
            .PlainTextLine();
}

/// <summary>Rules for <see cref="UpdateAiSettingsRequest"/>.</summary>
public sealed class UpdateAiSettingsRequestValidator : AbstractValidator<UpdateAiSettingsRequest>
{
    public UpdateAiSettingsRequestValidator()
    {
        RuleFor(r => r.RequestsPerMinute).InclusiveBetween(1, 1_000);
        RuleFor(r => r.MaxRequestsPerDay).InclusiveBetween(1, 100_000);
        RuleFor(r => r.MaxRetryAttempts).InclusiveBetween(AiAdminRules.MinRetries, AiAdminRules.MaxRetries);
        RuleFor(r => r.RetryBaseDelayMs).InclusiveBetween(100, 60_000);
        RuleFor(r => r.MaxRetryDelayMs).InclusiveBetween(1_000, 600_000);
        RuleFor(r => r.MaxRetryDelayMs).GreaterThanOrEqualTo(r => r.RetryBaseDelayMs)
            .WithMessage("'maxRetryDelayMs' must be at least 'retryBaseDelayMs'.");
        RuleFor(r => r.AttemptTimeoutMs).InclusiveBetween(5_000, AiAdminRules.MaxAttemptTimeoutMs);
        RuleFor(r => r.TotalTimeoutMs).InclusiveBetween(5_000, AiAdminRules.MaxTotalTimeoutMs);
        RuleFor(r => r.TotalTimeoutMs).GreaterThanOrEqualTo(r => r.AttemptTimeoutMs)
            .WithMessage("'totalTimeoutMs' must be at least 'attemptTimeoutMs'.");
        RuleFor(r => r.Temperature).InclusiveBetween(0, AiAdminRules.MaxTemperature);
        RuleFor(r => r.MaxOutputTokens).InclusiveBetween(AiAdminRules.MinOutputTokens, AiAdminRules.MaxOutputTokens);
        RuleFor(r => r.BulkMaxOutputTokens).InclusiveBetween(AiAdminRules.MinOutputTokens, AiAdminRules.MaxOutputTokens);
    }
}

/// <summary>Rules for <see cref="AiFeatureKeyQuery"/> (an unknown but well-formed key answers 404).</summary>
public sealed class AiFeatureKeyQueryValidator : AbstractValidator<AiFeatureKeyQuery>
{
    public AiFeatureKeyQueryValidator()
    {
        RuleFor(q => q.FeatureKey).FeatureKey();
    }
}

/// <summary>Rules for <see cref="UpdateAiFeatureRequest"/>.</summary>
public sealed class UpdateAiFeatureRequestValidator : AbstractValidator<UpdateAiFeatureRequest>
{
    public UpdateAiFeatureRequestValidator()
    {
        RuleFor(r => r.PrimaryModelId).NotEmpty();
        RuleFor(r => r.FallbackModelId).NotEqual(Guid.Empty).When(r => r.FallbackModelId is not null);
        RuleFor(r => r.FallbackModelId).NotEqual(r => r.PrimaryModelId)
            .WithMessage("'fallbackModelId' must differ from 'primaryModelId'.")
            .When(r => r.FallbackModelId is not null);
        RuleFor(r => r.AttemptTimeoutMs).InclusiveBetween(AiAdminRules.MinAttemptTimeoutMs, AiAdminRules.MaxAttemptTimeoutMs)
            .When(r => r.AttemptTimeoutMs is not null);
        RuleFor(r => r.TotalTimeoutMs).InclusiveBetween(AiAdminRules.MinAttemptTimeoutMs, AiAdminRules.MaxTotalTimeoutMs)
            .When(r => r.TotalTimeoutMs is not null);
        RuleFor(r => r.TotalTimeoutMs).GreaterThanOrEqualTo(r => r.AttemptTimeoutMs)
            .WithMessage("'totalTimeoutMs' must be at least 'attemptTimeoutMs'.")
            .When(r => r.TotalTimeoutMs is not null && r.AttemptTimeoutMs is not null);
        RuleFor(r => r.MaxRetries).InclusiveBetween(AiAdminRules.MinRetries, AiAdminRules.MaxRetries).When(r => r.MaxRetries is not null);
        RuleFor(r => r.TransientRetries).InclusiveBetween(AiAdminRules.MinRetries, AiAdminRules.MaxRetries).When(r => r.TransientRetries is not null);
        RuleFor(r => r.Temperature).InclusiveBetween(0, AiAdminRules.MaxTemperature).When(r => r.Temperature is not null);
        RuleFor(r => r.MaxOutputTokens).InclusiveBetween(AiAdminRules.MinOutputTokens, AiAdminRules.MaxOutputTokens)
            .When(r => r.MaxOutputTokens is not null);
        RuleFor(r => r.RowVersion).RowVersion();
    }
}

/// <summary>Rules for <see cref="UpdateAiFeatureCommand"/> (the body is validated on its own): the user-facing timeout cap.</summary>
public sealed class UpdateAiFeatureCommandValidator : AbstractValidator<UpdateAiFeatureCommand>
{
    public UpdateAiFeatureCommandValidator()
    {
        RuleFor(c => c.FeatureKey).FeatureKey();
        RuleFor(c => c.Body).NotNull();
        RuleFor(c => c.Body.AttemptTimeoutMs).LessThanOrEqualTo(AiAdminRules.MaxUserFacingTimeoutMs)
            .WithMessage($"A user-facing feature's 'attemptTimeoutMs' must be at most {AiAdminRules.MaxUserFacingTimeoutMs}.")
            .OverridePropertyName("attemptTimeoutMs")
            .When(c => c.Body?.AttemptTimeoutMs is not null && AiFeatureCatalog.Find(c.FeatureKey) is { UserFacing: true });
        RuleFor(c => c.Body.TotalTimeoutMs).LessThanOrEqualTo(AiAdminRules.MaxUserFacingTimeoutMs)
            .WithMessage($"A user-facing feature's 'totalTimeoutMs' must be at most {AiAdminRules.MaxUserFacingTimeoutMs}.")
            .OverridePropertyName("totalTimeoutMs")
            .When(c => c.Body?.TotalTimeoutMs is not null && AiFeatureCatalog.Find(c.FeatureKey) is { UserFacing: true });
    }
}

/// <summary>Rules for <see cref="CheckAiFeatureRequest"/>.</summary>
public sealed class CheckAiFeatureRequestValidator : AbstractValidator<CheckAiFeatureRequest>
{
    public CheckAiFeatureRequestValidator()
    {
        RuleFor(r => r.PrimaryModelId).NotEmpty();
        RuleFor(r => r.FallbackModelId).NotEqual(Guid.Empty).When(r => r.FallbackModelId is not null);
    }
}

/// <summary>Rules for <see cref="CheckAiFeatureCommand"/> (the body is validated on its own).</summary>
public sealed class CheckAiFeatureCommandValidator : AbstractValidator<CheckAiFeatureCommand>
{
    public CheckAiFeatureCommandValidator()
    {
        RuleFor(c => c.FeatureKey).FeatureKey();
        RuleFor(c => c.Body).NotNull();
    }
}

/// <summary>Rules for <see cref="AddAiModelRequest"/>.</summary>
public sealed class AddAiModelRequestValidator : AbstractValidator<AddAiModelRequest>
{
    public AddAiModelRequestValidator()
    {
        RuleFor(r => r.Slug).NotEmpty().MaximumLength(AiAdminRules.MaxSlugLength)
            .Must(AiAdminRules.IsSlug).WithMessage("'slug' must be a provider model slug such as 'vendor/model' or 'vendor/model:batch'.");
        RuleFor(r => r.DisplayName).DisplayName().When(r => r.DisplayName is not null);
    }
}

/// <summary>Rules for <see cref="UpdateAiModelRequest"/>.</summary>
public sealed class UpdateAiModelRequestValidator : AbstractValidator<UpdateAiModelRequest>
{
    public UpdateAiModelRequestValidator()
    {
        RuleFor(r => r)
            .Must(r => r.Enabled is not null || r.DisplayName is not null || r.SendsTemperature is not null || r.DisableReasoning is not null)
            .WithMessage("Give at least one of 'enabled', 'displayName', 'sendsTemperature' or 'disableReasoning'.")
            .OverridePropertyName("body");
        RuleFor(r => r.DisplayName).DisplayName().When(r => r.DisplayName is not null);
        RuleFor(r => r.RowVersion).RowVersion();
    }
}

/// <summary>Rules for <see cref="UpdateAiModelCommand"/> (the body is validated on its own).</summary>
public sealed class UpdateAiModelCommandValidator : AbstractValidator<UpdateAiModelCommand>
{
    public UpdateAiModelCommandValidator()
    {
        RuleFor(c => c.ModelId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
    }
}

/// <summary>Rules for <see cref="AiModelIdCommand"/>.</summary>
public sealed class AiModelIdCommandValidator : AbstractValidator<AiModelIdCommand>
{
    public AiModelIdCommandValidator()
    {
        RuleFor(c => c.ModelId).NotEmpty();
    }
}

/// <summary>Rules for <see cref="RunAiModelTestRequest"/>: a known feature that has a canary.</summary>
public sealed class RunAiModelTestRequestValidator : AbstractValidator<RunAiModelTestRequest>
{
    public RunAiModelTestRequestValidator()
    {
        RuleFor(r => r.FeatureKey).FeatureKey();
        RuleFor(r => r.FeatureKey)
            .Must(key => AiFeatureCatalog.Find(key) is { } feature && feature.Canary != AiCanaryKind.None)
            .WithMessage("'featureKey' must be a built AI feature (one that has a test).")
            .When(r => !string.IsNullOrEmpty(r.FeatureKey));
    }
}

/// <summary>Rules for <see cref="RunAiModelTestCommand"/> (the body is validated on its own).</summary>
public sealed class RunAiModelTestCommandValidator : AbstractValidator<RunAiModelTestCommand>
{
    public RunAiModelTestCommandValidator()
    {
        RuleFor(c => c.ModelId).NotEmpty();
        RuleFor(c => c.Body).NotNull();
    }
}

/// <summary>Rules for <see cref="AiModelTestListQuery"/>.</summary>
public sealed class AiModelTestListQueryValidator : AbstractValidator<AiModelTestListQuery>
{
    public AiModelTestListQueryValidator()
    {
        RuleFor(q => q.ModelId).NotEmpty();
        RuleFor(q => q.Take).InclusiveBetween(1, AiAdminRules.MaxTake).When(q => q.Take is not null);
    }
}

/// <summary>Rules for <see cref="AiCatalogueQuery"/>.</summary>
public sealed class AiCatalogueQueryValidator : AbstractValidator<AiCatalogueQuery>
{
    public AiCatalogueQueryValidator()
    {
        RuleFor(q => q.Search).MaximumLength(AiAdminRules.MaxSearchLength).PlainTextLine().When(q => q.Search is not null);
        RuleFor(q => q.Input)
            .Must(input => AiAdminRules.InputModalities.Contains(input!, StringComparer.OrdinalIgnoreCase))
            .WithMessage($"'input' must be one of: {string.Join(", ", AiAdminRules.InputModalities)}.")
            .When(q => q.Input is not null);
        RuleFor(q => q.Take).InclusiveBetween(1, AiAdminRules.MaxTake).When(q => q.Take is not null);
    }
}

/// <summary>Rules for <see cref="AiUsageQueryRequest"/>: from ≤ to, at most 400 days, a known feature, a slug.</summary>
public sealed class AiUsageQueryRequestValidator : AbstractValidator<AiUsageQueryRequest>
{
    public AiUsageQueryRequestValidator(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        RuleFor(q => q)
            .Must(q => AiAdminRules.IsValidRange(q.From, q.To, timeProvider.GetUtcNow()))
            .WithMessage($"'from' must not be after 'to', and the range must be at most {AiAdminRules.MaxRangeDays} days.")
            .OverridePropertyName("from");
        RuleFor(q => q.Feature).Must(AiFeatureKeys.IsKnown).WithMessage("'feature' must be an AI feature key.")
            .When(q => q.Feature is not null);
        RuleFor(q => q.Model).Must(AiAdminRules.IsSlug).WithMessage("'model' must be a model slug.").When(q => q.Model is not null);
        RuleFor(q => q.GroupBy).IsInEnum().When(q => q.GroupBy is not null);
    }
}

/// <summary>Rules for <see cref="AiUsageErrorsQuery"/>: the usage range rules and <c>take</c> 1–200.</summary>
public sealed class AiUsageErrorsQueryValidator : AbstractValidator<AiUsageErrorsQuery>
{
    public AiUsageErrorsQueryValidator(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        RuleFor(q => q)
            .Must(q => AiAdminRules.IsValidRange(q.From, q.To, timeProvider.GetUtcNow()))
            .WithMessage($"'from' must not be after 'to', and the range must be at most {AiAdminRules.MaxRangeDays} days.")
            .OverridePropertyName("from");
        RuleFor(q => q.Feature).Must(AiFeatureKeys.IsKnown).WithMessage("'feature' must be an AI feature key.")
            .When(q => q.Feature is not null);
        RuleFor(q => q.Model).Must(AiAdminRules.IsSlug).WithMessage("'model' must be a model slug.").When(q => q.Model is not null);
        RuleFor(q => q.Take).InclusiveBetween(1, AiAdminRules.MaxTake).When(q => q.Take is not null);
    }
}

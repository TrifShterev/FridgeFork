using FluentValidation;

namespace FridgeFork.Application.Common;

/// <summary>
/// The "cooking time" filter on <c>Recipe.Minutes</c> (total time = prep + cook), shared by suggestions, the admin
/// recipe list, the review queue and bulk approvals.
/// <list type="bullet">
/// <item>Both bounds are optional and <b>inclusive</b>: a recipe matches when <c>Min ≤ Minutes ≤ Max</c>.</item>
/// <item>When at least one bound is set, recipes with <c>Minutes = 0</c> (unknown time) never match.</item>
/// <item>With no bound set, the filter is off and every recipe matches (Minutes = 0 included).</item>
/// </list>
/// Bounds are validated to <see cref="MinBound"/>..<see cref="MaxBound"/> with <c>Min ≤ Max</c> when both are set
/// (<see cref="CookingTimeRules"/>).
/// </summary>
/// <param name="Min">Lower bound in minutes (inclusive), or null.</param>
/// <param name="Max">Upper bound in minutes (inclusive), or null.</param>
public readonly record struct CookingTimeRange(int? Min, int? Max)
{
    /// <summary>Smallest accepted bound (1 minute).</summary>
    public const int MinBound = 1;

    /// <summary>Largest accepted bound (24 hours).</summary>
    public const int MaxBound = 1440;

    /// <summary>True when at least one bound is set.</summary>
    public bool IsSet => Min is not null || Max is not null;

    /// <summary>Whether a recipe taking <paramref name="minutes"/> passes the filter.</summary>
    public bool Includes(int minutes) =>
        !IsSet || (minutes > 0 && (Min is not { } min || minutes >= min) && (Max is not { } max || minutes <= max));
}

/// <summary>FluentValidation rules for a <see cref="CookingTimeRange"/> carried as two optional request fields.</summary>
public static class CookingTimeRules
{
    /// <summary>
    /// Each bound in <see cref="CookingTimeRange.MinBound"/>..<see cref="CookingTimeRange.MaxBound"/> when present;
    /// <c>max ≥ min</c> when both are present (reported on <paramref name="maxName"/>).
    /// </summary>
    public static void ApplyCookingTime<T>(
        this AbstractValidator<T> validator,
        Func<T, int?> min,
        Func<T, int?> max,
        string minName,
        string maxName,
        Func<T, bool>? when = null)
    {
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(min);
        ArgumentNullException.ThrowIfNull(max);
        var active = when ?? (_ => true);

        validator.RuleFor(r => min(r))
            .InclusiveBetween(CookingTimeRange.MinBound, CookingTimeRange.MaxBound)
            .When(r => active(r) && min(r) is not null)
            .OverridePropertyName(minName);
        validator.RuleFor(r => max(r))
            .InclusiveBetween(CookingTimeRange.MinBound, CookingTimeRange.MaxBound)
            .When(r => active(r) && max(r) is not null)
            .OverridePropertyName(maxName);
        validator.RuleFor(r => max(r))
            .GreaterThanOrEqualTo(r => min(r))
            .When(r => active(r) && min(r) is not null && max(r) is not null)
            .OverridePropertyName(maxName);
    }
}

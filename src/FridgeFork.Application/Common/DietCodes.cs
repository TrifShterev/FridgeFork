using FluentValidation;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Common;

/// <summary>
/// The wire codes of <see cref="Diet"/> (camelCase, case-sensitive), shared by every request that carries diets and
/// by the OpenAPI <c>DietCode</c> schema. The one place that maps codes to <see cref="Diet"/> flags and back.
/// </summary>
public static class DietCodes
{
    public const string Vegetarian = "vegetarian";
    public const string Vegan = "vegan";
    public const string GlutenFree = "glutenFree";
    public const string LactoseFree = "lactoseFree";
    public const string Keto = "keto";
    public const string Mediterranean = "mediterranean";
    public const string Pescatarian = "pescatarian";

    private static readonly (string Code, Diet Diet)[] Map =
    [
        (Vegetarian, Diet.Vegetarian),
        (Vegan, Diet.Vegan),
        (GlutenFree, Diet.GlutenFree),
        (LactoseFree, Diet.LactoseFree),
        (Keto, Diet.Keto),
        (Mediterranean, Diet.Mediterranean),
        (Pescatarian, Diet.Pescatarian),
    ];

    /// <summary>Every code, in <see cref="DietRules.All"/> order.</summary>
    public static IReadOnlyList<string> All { get; } = [.. Map.Select(m => m.Code)];

    /// <summary>Maps one code (exact, case-sensitive) to its single diet.</summary>
    public static bool TryParse(string? code, out Diet diet)
    {
        foreach (var (c, d) in Map)
        {
            if (string.Equals(c, code, StringComparison.Ordinal))
            {
                diet = d;
                return true;
            }
        }

        diet = Diet.None;
        return false;
    }

    /// <summary>True when <paramref name="code"/> is a known code (case-sensitive).</summary>
    public static bool IsKnown(string? code) => TryParse(code, out _);

    /// <summary>ORs the diets of <paramref name="codes"/>; null, empty and unknown codes give <see cref="Diet.None"/>.</summary>
    public static Diet ToFlags(IEnumerable<string>? codes)
    {
        var result = Diet.None;
        foreach (var code in codes ?? [])
        {
            if (TryParse(code, out var diet))
            {
                result |= diet;
            }
        }

        return result;
    }

    /// <summary>The codes of the single diets set in <paramref name="diets"/>, in <see cref="All"/> order.</summary>
    public static IReadOnlyList<string> ToCodes(Diet diets) =>
        [.. Map.Where(m => (diets & m.Diet) == m.Diet).Select(m => m.Code)];
}

/// <summary>FluentValidation rules for an optional list of diet codes.</summary>
public static class DietCodeRules
{
    /// <summary>
    /// When present: at most <see cref="DietCodes.All"/>.Count values, each a known code (case-sensitive), no duplicates.
    /// </summary>
    public static void ApplyDietCodes<T>(this AbstractValidator<T> validator, Func<T, IReadOnlyList<string>?> diets, string propertyName)
    {
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(diets);

        validator.RuleFor(r => diets(r)!.Count)
            .LessThanOrEqualTo(DietCodes.All.Count)
            .When(r => diets(r) is not null)
            .OverridePropertyName(propertyName);
        validator.RuleForEach(r => diets(r))
            .Must(DietCodes.IsKnown)
            .WithMessage($"Unknown diet. Allowed: {string.Join(", ", DietCodes.All)}.")
            .When(r => diets(r) is not null)
            .OverridePropertyName(propertyName);
        validator.RuleFor(r => diets(r))
            .Must(list => list!.Distinct(StringComparer.Ordinal).Count() == list!.Count)
            .WithMessage("Each diet may be given only once.")
            .When(r => diets(r) is not null)
            .OverridePropertyName(propertyName);
    }
}

using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Nutrition;

/// <summary>What an Admin accepted for a recipe whose values a plausibility rule flagged.</summary>
/// <param name="Rules"><c>RecipeNutrition.ReviewAcceptedRules</c>: the rules that had fired.</param>
/// <param name="KcalPerServing"><c>RecipeNutrition.ReviewAcceptedKcalPerServing</c>: the energy per serving then (3 decimals).</param>
public sealed record RecipeReviewAcceptance(RecipeReviewRules Rules, decimal KcalPerServing)
{
    /// <summary>The acceptance of the two stored columns, or null when either is null (never accepted, or undone).</summary>
    public static RecipeReviewAcceptance? From(RecipeReviewRules? rules, decimal? kcalPerServing) =>
        rules is { } r && kcalPerServing is { } kcal ? new RecipeReviewAcceptance(r, kcal) : null;
}

/// <summary>
/// When flagged recipe nutrition is shown again because an Admin accepted it (recipe review plan section 3.2). Pure. The
/// only place that decides <c>RecipeNutrition.NeedsReview</c>: the stores (recalculation, accept/undo, import) and the
/// in-memory catalogue index all call <see cref="NeedsReview"/> with the same three inputs, so they always agree.
/// <list type="bullet">
/// <item><b>Needs review</b> = a rule fired <b>and</b> no valid acceptance covers it.</item>
/// <item>An acceptance is <b>valid</b> while every rule that fires now was accepted (fewer is fine) and the energy per
/// serving is within <see cref="KcalTolerance"/> of the accepted value, limits included. A calculator version change alone
/// never cancels it. A lapsed acceptance stays stored and counts again if the values come back into range.</item>
/// <item><see cref="RecipeReviewRules.OutOfRange"/> and results without an energy value (Unavailable) can never be
/// accepted.</item>
/// </list>
/// </summary>
public static class RecipeReviewPolicy
{
    /// <summary>How far the energy per serving may move from the accepted value, as a share of the accepted value (inclusive).</summary>
    public const decimal KcalTolerance = 0.10m;

    /// <summary>
    /// The tolerance for an accepted value of exactly 0 kcal, where a share means nothing: below this the energy still
    /// rounds to 0 kcal (exclusive).
    /// </summary>
    public const decimal ZeroKcalTolerance = 0.5m;

    /// <summary>The stored flag of one rule.</summary>
    public static RecipeReviewRules FlagOf(PlausibilityRule rule) => (RecipeReviewRules)(1 << (int)rule);

    /// <summary>The stored flags of the rules that fired.</summary>
    public static RecipeReviewRules FlagsOf(IEnumerable<PlausibilityIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        return issues.Aggregate(RecipeReviewRules.None, (flags, issue) => flags | FlagOf(issue.Rule));
    }

    /// <summary>The rules in <paramref name="flags"/>, in the order of <see cref="PlausibilityRule"/>.</summary>
    public static IReadOnlyList<PlausibilityRule> RulesIn(RecipeReviewRules flags) =>
        [.. Enum.GetValues<PlausibilityRule>().Where(rule => (flags & FlagOf(rule)) != 0)];

    /// <summary>
    /// The energy per serving the policy compares and <c>ReviewAcceptedKcalPerServing</c> stores: the <b>stored</b>
    /// whole-recipe energy ÷ the row's own <c>BaseServings</c>, 3 decimals. Null without an energy value or servings.
    /// </summary>
    public static decimal? KcalPerServing(decimal? totalKcal, int baseServings) =>
        totalKcal is { } kcal && baseServings > 0
            ? Math.Round(kcal / baseServings, 3, MidpointRounding.AwayFromZero)
            : null;

    /// <summary>True when an Admin may accept a result with these rules and this energy per serving.</summary>
    public static bool CanAccept(RecipeReviewRules fired, decimal? kcalPerServing) =>
        fired != RecipeReviewRules.None && (fired & RecipeReviewRules.OutOfRange) == 0 && kcalPerServing is not null;

    /// <summary>True when <paramref name="acceptance"/> covers the rules that fired and the energy per serving now.</summary>
    public static bool IsAccepted(RecipeReviewRules fired, decimal? kcalPerServing, RecipeReviewAcceptance? acceptance)
    {
        if (acceptance is null || !CanAccept(fired, kcalPerServing) || (fired & ~acceptance.Rules) != 0)
        {
            return false;
        }

        var difference = Math.Abs(kcalPerServing!.Value - acceptance.KcalPerServing);
        return acceptance.KcalPerServing == 0m
            ? difference < ZeroKcalTolerance
            : difference <= acceptance.KcalPerServing * KcalTolerance;
    }

    /// <summary>The value of <c>RecipeNutrition.NeedsReview</c>: a rule fired and no valid acceptance covers it.</summary>
    public static bool NeedsReview(RecipeReviewRules fired, decimal? kcalPerServing, RecipeReviewAcceptance? acceptance) =>
        fired != RecipeReviewRules.None && !IsAccepted(fired, kcalPerServing, acceptance);
}

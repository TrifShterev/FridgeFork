using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Nutrition;

/// <summary>
/// The label rule of the estimated final weight (final-weight plan section 2.5) for <c>Recipe.DishType</c> and
/// <c>ProductNutritionProfile.YieldGroup</c>: a low-confidence AI label counts as no label, so it gives no estimate. Rule
/// and Admin labels, and high-confidence AI labels, count as they are. The calculator, the input hash and the review
/// preview all see only the effective label.
/// </summary>
public static class NutritionLabel
{
    /// <summary><paramref name="label"/>, or null when it is an AI label with low confidence.</summary>
    public static T? Effective<T>(T? label, LabelSource? source, LabelConfidence? confidence)
        where T : struct, Enum =>
        source == LabelSource.Ai && confidence == LabelConfidence.Low ? null : label;
}

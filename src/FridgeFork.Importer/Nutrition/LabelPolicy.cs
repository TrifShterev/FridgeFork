using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Importer.Nutrition;

/// <summary>A dish type or yield group as stored: the label, who set it and how sure it was. All null = no label.</summary>
internal readonly record struct Label<T>(T? Value, LabelSource? Source, LabelConfidence? Confidence)
    where T : struct, Enum
{
    public static Label<T> None => new(null, null, null);

    public static Label<T> Of(T value, LabelSource source, LabelConfidence? confidence) => new(value, source, confidence);
}

/// <summary>Who may overwrite which label (final-weight plan sections 2.4 and 2.6). Pure.</summary>
internal static class LabelPolicy
{
    /// <summary>
    /// The label after a rules run: an Admin label is never touched; a rule result fills an empty label and replaces a Rule or Ai one
    /// (confidence High); a Rule label the rules no longer give is cleared; an Ai label stays when the rules cannot tell.
    /// </summary>
    public static Label<T> AfterRules<T>(Label<T> current, T? ruleValue)
        where T : struct, Enum
    {
        if (current.Source == LabelSource.Admin)
        {
            return current;
        }

        if (ruleValue is { } value)
        {
            return Label<T>.Of(value, LabelSource.Rule, LabelConfidence.High);
        }

        return current.Source == LabelSource.Rule ? Label<T>.None : current;
    }

    /// <summary>The AI only labels what has no label yet.</summary>
    public static bool NeedsAi<T>(Label<T> afterRules)
        where T : struct, Enum => afterRules.Value is null && afterRules.Source != LabelSource.Admin;

    /// <summary>
    /// The label after importing an exported one: an existing Admin label is never overwritten; an incoming Admin label replaces Rule and
    /// Ai ones; an incoming Ai label fills an empty or Ai label; an incoming Rule label fills an empty or Rule label.
    /// </summary>
    public static Label<T> AfterImport<T>(Label<T> current, Label<T> incoming)
        where T : struct, Enum
    {
        if (incoming.Value is null || incoming.Source is null || current.Source == LabelSource.Admin)
        {
            return current;
        }

        if (current.Value is null || incoming.Source == LabelSource.Admin || current.Source == incoming.Source)
        {
            return incoming;
        }

        return current;
    }

    public static LabelConfidence ConfidenceOf(string wire) =>
        string.Equals(wire, "high", StringComparison.OrdinalIgnoreCase) ? LabelConfidence.High : LabelConfidence.Low;
}

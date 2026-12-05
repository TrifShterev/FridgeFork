using FridgeFork.Application.Translation.Validation;

namespace FridgeFork.Application.Translation.ShopHints;

/// <summary>
/// Checks a parsed shop-hint answer against the products that were sent. An entry is accepted only when:
/// <list type="bullet">
/// <item>its key was sent and appears exactly once (keys the model invented are ignored, so ids cannot be made up);</item>
/// <item>the search term is plain text of 1-80 characters (no control or bidi characters, no markup, no link);</item>
/// <item>the confidence is a number from 0 to 1.</item>
/// </list>
/// The typical pack is conservative: "None" (or amount 0) is null, and a pack with an unknown unit, an amount that is not
/// positive or finite, or an amount outside <see cref="ShopHintVocabulary.TryGetBounds"/> becomes null, because a null pack is
/// always safe (the term is still useful and an Admin reviews both). Accepted text is trimmed and whitespace-collapsed.
/// </summary>
public static class ShopHintValidator
{
    public static AiBatchResult<ShopHint> Validate(
        IReadOnlyList<ShopHintProductInput> sources,
        ShopHintOutputPayload output,
        TranslationLanguage target)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(output);

        var failures = new List<AiItemFailure>();
        var accepted = new List<ShopHint>();
        foreach (var (source, item) in AiOutputMatcher.Pair(sources, s => s.Key, output.Products, o => o.Key, target, failures))
        {
            var error = CheckTerm(item.ShopSearchTerm, out var term) ?? CheckConfidence(item.Confidence);
            if (error is null)
            {
                accepted.Add(new ShopHint(source.Key, target, term!, ParsePack(item.PackAmount, item.PackUnit), item.Confidence));
            }
            else
            {
                failures.Add(new AiItemFailure(source.Key, target, AiFailureReason.InvalidOutput, error));
            }
        }

        return new AiBatchResult<ShopHint>(accepted, failures, AiUsage.Zero);
    }

    public static string? CheckTerm(string? value, out string? term)
    {
        term = null;
        var error = PlainTextRules.Check(value, "shopSearchTerm", int.MaxValue, allowEmpty: false, allowNewLines: false); // content check only; length is measured after whitespace collapse below
        if (error is not null)
        {
            return error;
        }

        var normalized = PlainTextRules.NormalizeLine(value);
        if (normalized.Length is 0 or > ShopHintLimits.MaxTermLength)
        {
            return $"shopSearchTerm must be 1-{ShopHintLimits.MaxTermLength} characters.";
        }

        if (normalized.AsSpan().IndexOfAny('<', '>') >= 0 || normalized.Contains("://", StringComparison.Ordinal)
            || normalized.Contains("www.", StringComparison.OrdinalIgnoreCase))
        {
            return "shopSearchTerm must be plain words: no markup or links.";
        }

        term = normalized;
        return null;
    }

    private static string? CheckConfidence(double confidence) =>
        double.IsFinite(confidence) && confidence is >= 0 and <= 1 ? null : "confidence must be a number from 0 to 1.";

    /// <summary>The pack, or null for "no pack", an unknown unit, or an out-of-bounds amount.</summary>
    public static ShopHintPack? ParsePack(double amount, string? unitCode)
    {
        if (!double.IsFinite(amount) || amount <= 0 || !ShopHintVocabulary.TryParsePackUnit(unitCode, out var unit))
        {
            return null;
        }

        if (amount > (double)decimal.MaxValue / 2 || !ShopHintVocabulary.TryGetBounds(unit, out var min, out var max))
        {
            return null;
        }

        var value = Math.Round((decimal)amount, 2, MidpointRounding.AwayFromZero);
        return value >= min && value <= max ? new ShopHintPack(value, unit) : null;
    }
}

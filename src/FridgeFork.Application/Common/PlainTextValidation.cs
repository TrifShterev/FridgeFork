using FluentValidation;

namespace FridgeFork.Application.Common;

/// <summary>
/// Plain-text rules for text people type (AGENTS.md rule 8: stored and rendered as plain text, so markup is harmless).
/// Rejected: control characters (multi-line fields keep <c>\n</c>) and Unicode bidirectional controls, which make the
/// displayed text read differently from what is stored. Uses the built-in regex validator, so the message is
/// localized by FluentValidation (bg, en, fi).
/// </summary>
public static class PlainTextValidation
{
    // C0 and C1 controls except LF (multi-line only), DEL, and the bidi controls LRM, RLM, ALM, LRE..RLO, LRI..PDI.
    // Anchored with \A and \z: `$` would also match before a final "\n", letting "Ana\n" pass as one line.
    private const string SingleLinePattern = @"\A[^\u0000-\u001F\u007F-\u009F؜‎‏‪-‮⁦-⁩]*\z";
    private const string MultiLinePattern = @"\A[^\u0000-\u0009\u000B-\u001F\u007F-\u009F؜‎‏‪-‮⁦-⁩]*\z";

    /// <summary>One line of plain text (titles, names, notes).</summary>
    public static IRuleBuilderOptions<T, string?> PlainTextLine<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Matches(SingleLinePattern);

    /// <summary>Plain text that may contain line feeds (descriptions, steps).</summary>
    public static IRuleBuilderOptions<T, string?> PlainTextBlock<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Matches(MultiLinePattern);
}

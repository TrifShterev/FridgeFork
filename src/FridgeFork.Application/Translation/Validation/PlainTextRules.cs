using System.Text.RegularExpressions;

namespace FridgeFork.Application.Translation.Validation;

/// <summary>
/// Plain-text checks shared by input and output validation. AI and source text is stored and rendered as plain
/// text, so markup is harmless and not filtered. What is rejected: control characters (the only exception is
/// <c>\n</c> in multi-line fields) and Unicode bidirectional controls, which can make displayed text read
/// differently from what is stored.
/// </summary>
public static partial class PlainTextRules
{
    /// <summary>Returns an error message, or null when <paramref name="value"/> is acceptable. Length is measured after trimming.</summary>
    public static string? Check(string? value, string field, int maxLength, bool allowEmpty, bool allowNewLines)
    {
        if (value is null)
        {
            return $"{field} is missing.";
        }

        var trimmed = value.AsSpan().Trim();
        if (trimmed.IsEmpty)
        {
            return allowEmpty ? null : $"{field} is empty.";
        }

        if (trimmed.Length > maxLength)
        {
            return $"{field} is longer than {maxLength} characters.";
        }

        foreach (var c in trimmed)
        {
            if (c == '\n' && allowNewLines)
            {
                continue;
            }

            if (char.IsControl(c))
            {
                return $"{field} contains a control character.";
            }

            if (IsBidirectionalControl(c))
            {
                return $"{field} contains a bidirectional control character.";
            }
        }

        return null;
    }

    /// <summary>Normalises single-line source text: CR, LF and TAB become spaces, runs of spaces collapse, ends are trimmed. Null becomes "".</summary>
    public static string NormalizeLine(string? value) =>
        value is null ? string.Empty : MultipleSpaces().Replace(value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' '), " ").Trim();

    /// <summary>Normalises multi-line source text: CRLF and CR become LF, TAB becomes a space, ends are trimmed. Null becomes "".</summary>
    public static string NormalizeBlock(string? value) =>
        value is null ? string.Empty : value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace('\t', ' ').Trim();

    private static bool IsBidirectionalControl(char c) =>
        c is (>= '‪' and <= '‮') or (>= '⁦' and <= '⁩') or '‎' or '‏' or '؜';

    [GeneratedRegex(" {2,}")]
    private static partial Regex MultipleSpaces();
}

using System.Globalization;
using System.Text;

namespace FridgeFork.Application.Translation.Ai.Routing.Testing;

/// <summary>
/// The advisory "ingredient accuracy" of a translation test: how many of the expected ingredient names the model produced.
/// A name counts 1 when it equals the expected one (case, accents and surrounding whitespace ignored), 0.5 when one contains the
/// other (for example "sunflower oil" for "oil"), and 0 otherwise. Names are compared in order; extra or missing names count as misses.
/// Pure, so it can be tested with fixtures. It never fails a test run by itself.
/// </summary>
public static class AiIngredientAccuracy
{
    public static double Score(IReadOnlyList<string> expected, IReadOnlyList<string> actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        if (expected.Count == 0)
        {
            return 1d;
        }

        var points = 0d;
        for (var i = 0; i < expected.Count && i < actual.Count; i++)
        {
            points += Match(expected[i], actual[i]);
        }

        return Math.Round(points / expected.Count, 3);
    }

    public static double Match(string expected, string actual)
    {
        var left = Normalize(expected);
        var right = Normalize(actual);
        if (left.Length == 0 || right.Length == 0)
        {
            return 0d;
        }

        if (string.Equals(left, right, StringComparison.Ordinal))
        {
            return 1d;
        }

        return left.Contains(right, StringComparison.Ordinal) || right.Contains(left, StringComparison.Ordinal) ? 0.5d : 0d;
    }

    /// <summary>Lower-case, accents removed (so "ö" matches "o"), punctuation turned into single spaces.</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var decomposed = value.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var lastSpace = true;
        foreach (var ch in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(ch))
            {
                builder.Append(ch);
                lastSpace = false;
            }
            else if (!lastSpace)
            {
                builder.Append(' ');
                lastSpace = true;
            }
        }

        return builder.ToString().TrimEnd();
    }
}

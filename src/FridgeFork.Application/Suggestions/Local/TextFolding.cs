using System.Globalization;
using System.Text;

namespace FridgeFork.Application.Suggestions.Local;

/// <summary>
/// Accent- and case-insensitive search keys: lower-case (invariant), diacritics removed (canonical decomposition
/// without non-spacing marks, so "й" folds to "и", "ё" to "е", "ä" to "a"), and every run of non-letter,
/// non-digit characters collapsed to one space. Mirrors the database's <c>CI_AI</c> collation.
/// </summary>
public static class TextFolding
{
    public static string Fold(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var pendingSpace = false;
        foreach (var c in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(c))
            {
                if (pendingSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                pendingSpace = false;
                builder.Append(char.ToLowerInvariant(c));
            }
            else
            {
                pendingSpace = true;
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }
}

using System.Text.RegularExpressions;

namespace FridgeFork.Application.Nutrition;

/// <summary>
/// Whether an ingredient line's note says the line is for frying (the frying-oil rule of <see cref="NutritionCalculator"/>).
/// Case-insensitive. Matches Bulgarian "пърж" anywhere in a word (пържене, пърженето, за пържене, запържете) and
/// "фритюр" (фритюрник), and English words that start with "fry" (fry, frying, fryer, deep-fry, deep frying, pan-fry).
/// Never matches "stir-fry", "stir fry" or "stirfry" (a stir-fry uses a little oil, written with a real amount).
/// </summary>
public static partial class FryingNote
{
    /// <summary>True when <paramref name="note"/> mentions frying.</summary>
    public static bool Mentions(string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
        {
            return false;
        }

        try
        {
            return Pattern().IsMatch(note);
        }
        catch (RegexMatchTimeoutException)
        {
            // Cannot happen with this pattern on a note; never let the pure calculator throw for it.
            return false;
        }
    }

    // "fry" must start a word ("stirfry" therefore never matches) and must not follow "stir" plus spaces or hyphens.
    [GeneratedRegex(@"пърж|фритюр|(?<!\bstir[\s\-]*)\bfry", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex Pattern();
}

using System.Text.RegularExpressions;
using FridgeFork.Application.Recipes;

namespace FridgeFork.Application.Translation.Nutrition;

/// <summary>The servings an English recipe text states outright, and the snippet that said so (for the report).</summary>
public sealed record ExplicitYield(int Servings, string Matched);

/// <summary>
/// Finds an explicit servings count in English recipe text (docs/nutrition-plan.md section 5.6, step 1: deterministic, no AI, wins over
/// both models). Pure and offline; the importer's <c>verify-servings</c> verb runs it over the original title and instructions.
/// <para>
/// <b>Strong forms</b> (one distinct value wins): "Serves 6", "Serves: 6", "Servings: 4", "Makes 8 servings" (also portions, people),
/// "Yield: 12" and "Yield: 12 servings".
/// <b>Weak form</b>, used only when there is no strong match: "6 portions" / "4 servings" in the middle of a sentence.
/// </para>
/// <para>
/// <b>Not a servings count, so ignored:</b> volume and weight yields ("Makes about 1 cup", "Yield: 2 quarts", "Yield: 1 1/2 cups"), piece
/// counts ("Makes 24 cookies", "Yield: 2 loaves"), ranges ("Serves 4-6", "6 to 8 servings": the model decides those), per-serving
/// phrases ("1 serving of", "per serving", "each serving"), fractions, and any value outside 1 to <see cref="ServingsScaler.MaxServings"/>.
/// When two strong matches disagree (or two weak ones), nothing is returned, so the recipe goes to the model instead of being guessed.
/// </para>
/// </summary>
public static partial class ExplicitYieldParser
{
    // A number that is not part of a longer number, a fraction or a decimal.
    // Also not the end of a range ("6 to 8", "6-8", "6 or 8"): the lookbehind rejects a number that follows "<digit> to|or|dash".
    private const string Num = @"(?<![\d/.,])(?<!\d\s*(?:-|–|—|to|or)\s*)(\d{1,2})(?![\d/]|[.,]\d)";

    // After a number: not the start of a range ("4-6", "4 to 6", "4 or 6").
    private const string NotRange = @"(?!\s*(?:-|–|—|to\b|or\b)\s*\d)";

    [GeneratedRegex(@"\b(?:serves\s*:?|servings?\s*:)\s*(?:about\s+|approximately\s+|around\s+)?" + Num + NotRange + @"(?!\s*(?:cups?|ml|oz|g\b|grams?|pieces?))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Serves();

    [GeneratedRegex(@"\bmakes?\s+(?:about\s+|approximately\s+|around\s+|enough\s+for\s+)?" + Num + NotRange + @"\s+(?:servings?|portions?|people|persons|adults)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MakesServings();

    [GeneratedRegex(@"\byields?\s*:?\s*(?:about\s+|approximately\s+|around\s+)?" + Num + NotRange + @"(?:\s+(?:servings?|portions?|people|persons))?(?=\s*(?:[.,;:()\]]|\r|\n|$))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Yield();

    [GeneratedRegex(@"(?<!\b(?:per|each|every)\s)\b" + Num + NotRange + @"\s+(?:portions?|servings?)\b(?!\s+of\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WeakPortions();

    /// <summary>The title first, then every instruction step, joined with line breaks; null parts are skipped.</summary>
    public static ExplicitYield? Find(string? title, IEnumerable<string?>? instructions)
    {
        var text = string.Join('\n', new[] { title }.Concat(instructions ?? []).Where(part => !string.IsNullOrWhiteSpace(part)));
        return Find(text);
    }

    /// <summary>The explicit servings count in <paramref name="text"/>, or null when there is none, it is ambiguous, or it is not a servings count.</summary>
    public static ExplicitYield? Find(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var strong = Collect(text, Serves(), MakesServings(), Yield());
        if (strong.Count > 0)
        {
            return OnlyValue(strong);
        }

        return OnlyValue(Collect(text, WeakPortions()));
    }

    private static List<ExplicitYield> Collect(string text, params Regex[] patterns)
    {
        var found = new List<ExplicitYield>();
        foreach (var pattern in patterns)
        {
            foreach (Match match in pattern.Matches(text))
            {
                if (int.TryParse(match.Groups[1].Value, out var value) && value is >= ServingsScaler.MinServings and <= ServingsScaler.MaxServings)
                {
                    found.Add(new ExplicitYield(value, match.Value.Trim()));
                }
            }
        }

        return found;
    }

    private static ExplicitYield? OnlyValue(List<ExplicitYield> found) =>
        found.Count > 0 && found.All(item => item.Servings == found[0].Servings) ? found[0] : null;
}

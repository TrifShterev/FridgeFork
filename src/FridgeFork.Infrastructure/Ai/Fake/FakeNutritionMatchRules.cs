using FridgeFork.Application.Translation.Nutrition;

namespace FridgeFork.Infrastructure.Ai.Fake;

/// <summary>
/// Deterministic rules for the fake nutrition matcher (tests and CI). It reads only the product's names and the offered candidates and
/// always answers with an offered key or <c>none</c>, like the real validator demands. Scoring: the number of the product's name words
/// (any of its Bulgarian, English and Finnish names and synonyms, lower-cased, at least three letters) that appear as a whole word in the
/// candidate's name; ties prefer a non-dish, then a raw candidate, then the first offered. No overlap means <c>none</c>. Confidence is high
/// only when the best candidate is strictly ahead of the second and the product's English name equals the candidate's name.
/// </summary>
public static class FakeNutritionMatchRules
{
    public static ProductNutritionResultPayload Match(ProductNutritionItemPayload product)
    {
        ArgumentNullException.ThrowIfNull(product);
        var words = Words(new[] { product.Bg, product.En, product.Fi }.Concat(product.Synonyms));

        NutritionCandidatePayload? best = null;
        var bestScore = 0;
        var secondScore = 0;
        foreach (var candidate in product.Candidates)
        {
            var candidateWords = Words([candidate.Name]);
            var score = words.Count(word => candidateWords.Contains(word));
            if (score == 0)
            {
                continue;
            }

            if (best is null || score > bestScore || (score == bestScore && Prefer(candidate, best)))
            {
                secondScore = Math.Max(secondScore, bestScore);
                best = candidate;
                bestScore = score;
            }
            else
            {
                secondScore = Math.Max(secondScore, score);
            }
        }

        if (best is null)
        {
            return new ProductNutritionResultPayload(product.Key, ProductNutritionVocabulary.None, ProductNutritionVocabulary.Raw, ProductNutritionVocabulary.Low, "Fake rules: no candidate shares a name word with the product.");
        }

        var exact = !string.IsNullOrEmpty(product.En) && string.Equals(product.En, best.Name, StringComparison.OrdinalIgnoreCase);
        var confidence = bestScore > secondScore && exact ? ProductNutritionVocabulary.High : ProductNutritionVocabulary.Low;
        var state = string.Equals(best.State, ProductNutritionVocabulary.Cooked, StringComparison.OrdinalIgnoreCase)
            ? ProductNutritionVocabulary.Cooked
            : ProductNutritionVocabulary.Raw;
        return new ProductNutritionResultPayload(product.Key, best.Key, state, confidence, "Fake rules: the candidate name shares " + bestScore + " word(s) with the product.");
    }

    private static bool Prefer(NutritionCandidatePayload candidate, NutritionCandidatePayload current)
    {
        if (candidate.Dish != current.Dish)
        {
            return !candidate.Dish;
        }

        var candidateRaw = string.Equals(candidate.State, ProductNutritionVocabulary.Raw, StringComparison.OrdinalIgnoreCase);
        var currentRaw = string.Equals(current.State, ProductNutritionVocabulary.Raw, StringComparison.OrdinalIgnoreCase);
        return candidateRaw && !currentRaw;
    }

    private static HashSet<string> Words(IEnumerable<string?> texts)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        foreach (var text in texts)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            foreach (var part in text.ToLowerInvariant().Split([' ', ',', ';', '(', ')', '/', '-', '.', ':'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.Length >= 3)
                {
                    words.Add(part);
                }
            }
        }

        return words;
    }
}

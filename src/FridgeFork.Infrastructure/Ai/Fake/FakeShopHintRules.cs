using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.ShopHints;

namespace FridgeFork.Infrastructure.Ai.Fake;

/// <summary>
/// Offline, deterministic shop-hint drafting for the fake client: no randomness, no network. The term is the product's name in
/// the target language (else English, else Bulgarian), lower-cased and cut to the limit. The pack depends on the category only;
/// pantry staples and unknown categories get no pack, so the fake exercises both the pack and the no-pack path. Confidence is a
/// fixed 0.5 (and 0.3 when the target-language name was missing), so a test can tell the two cases apart.
/// </summary>
internal static class FakeShopHintRules
{
    public const string UnknownTarget = "xx";

    public static (string Term, double PackAmount, string PackUnit, double Confidence) Draft(
        TranslationLanguage target,
        string category,
        bool isPantryStaple,
        string bg,
        string en,
        string fi)
    {
        var own = target switch
        {
            TranslationLanguage.Bg => bg,
            TranslationLanguage.Fi => fi,
            _ => en,
        };
        var found = !string.IsNullOrWhiteSpace(own);
        var name = found ? own : !string.IsNullOrWhiteSpace(en) ? en : bg;
        var term = (string.IsNullOrWhiteSpace(name) ? "product" : name.Trim()).ToLowerInvariant();
        if (term.Length > ShopHintLimits.MaxTermLength)
        {
            term = term[..ShopHintLimits.MaxTermLength].TrimEnd();
        }

        var (amount, unit) = isPantryStaple
            ? (0d, ShopHintVocabulary.NoPack)
            : category switch
            {
                "DairyAndEggs" => (1d, "Litre"),
                "Vegetables" => (500d, "Gram"),
                "MeatAndFish" => (400d, "Gram"),
                "Pantry" => (1d, "Kilogram"),
                _ => (0d, ShopHintVocabulary.NoPack),
            };
        return (term, amount, unit, found ? 0.5 : 0.3);
    }
}

using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Allergens;
using FridgeFork.Domain.Catalogue;

namespace FridgeFork.Infrastructure.Ai.Fake;

/// <summary>
/// Deterministic keyword rules for the fake allergen drafter (Bulgarian, English and Finnish keywords, case-insensitive). A "prefix"
/// keyword matches at the start of a word, an "exact" keyword a whole word only. They are plausible, not accurate: tests and CI use them
/// instead of a real model. A product that matches nothing gets no allergens with high confidence; names of products whose recipes vary
/// (pesto, sausage, bread, sauces) get low confidence.
/// </summary>
public static class FakeAllergenRules
{
    private static readonly string[] MilkPrefixes =
    [
        "мляко", "млечн", "сирене", "кашкавал", "сметана", "извара", "йогурт", "кефир", "моцарела", "каймак", "краве масло", "прясно масло", "пармезан", "сметан",
        "milk", "cheese", "cream", "yogurt", "yoghurt", "kefir", "mozzarella", "parmesan", "whey",
        "maito", "juusto", "kerma", "jogurtti", "viili", "rahka",
    ];

    private static readonly string[] MilkExact = ["voi", "butter"];

    // These contain the word "butter" but no dairy.
    private static readonly string[] NotDairyButter = ["PEANUT BUTTER", "NUT BUTTER", "ALMOND BUTTER", "COCOA BUTTER", "SHEA BUTTER", "MAAPÄHKINÄVOI"];

    // A plant "milk" is not milk.
    private static readonly string[] PlantMilkMarkers =
        ["растителн", "соев", "овесен", "бадемов", "кокосов", "оризов", "лешников", "soy", "oat", "almond", "coconut", "rice", "plant", "kaura", "manteli", "kookos", "soija"];

    private static readonly string[] PlantMilkNouns = ["МЛЯКО", "СМЕТАНА", "ЙОГУРТ", "MILK", "CREAM", "YOGURT", "YOGHURT", "MAITO", "KERMA", "JOGURTTI"];

    private static readonly string[] WheatPrefixes =
    [
        "брашно", "хляб", "макарони", "спагети", "фиде", "талиатели", "галета", "грис", "бисквит", "пшенич", "лазаня", "кускус", "булгур", "питка", "тесто", "бира",
        "flour", "bread", "pasta", "noodle", "couscous", "bulgur", "semolina", "biscuit", "breadcrumb", "lasagne", "beer",
        "vehnä", "jauho", "leipä", "makaroni", "spagetti", "nuudeli", "olut",
    ];

    private static readonly string[] WheatExact = ["кори", "bun"];

    private static readonly string[] RyePrefixes = ["ръж", "rye", "ruis"];
    private static readonly string[] BarleyPrefixes = ["ечемик", "barley", "ohra"];
    private static readonly string[] OatsPrefixes = ["овес", "oat", "kaura"];

    private static readonly string[] EggPrefixes = ["яйц", "яйчн", "kananmun", "muna"];
    private static readonly string[] EggExact = ["egg", "eggs", "munat"];

    private static readonly string[] FishPrefixes =
    [
        "риба", "рибн", "сьомга", "треска", "пъстърва", "скумрия", "сардин", "аншоа", "хек", "цаца",
        "salmon", "trout", "mackerel", "sardine", "anchov", "herring", "fish", "haddock",
        "lohi", "turska", "tonnikala", "kala", "silli",
    ];

    private static readonly string[] FishExact = ["тон", "тона", "tuna", "cod"];

    private static readonly string[] CrustaceanPrefixes = ["скарид", "омар", "shrimp", "prawn", "crab", "lobster", "crayfish", "katkarapu", "rapu", "hummeri"];
    private static readonly string[] CrustaceanExact = ["рак", "раци", "рачета"];

    private static readonly string[] MolluscPrefixes =
        ["мидия", "мидии", "калмар", "октопод", "стрида", "стриди", "охлюв", "mussel", "squid", "octopus", "oyster", "clam", "calamari", "simpukka", "mustekala", "kalmari"];

    private static readonly string[] MolluscExact = ["миди"];

    private static readonly string[] PeanutPrefixes = ["фъстък", "фъстъч", "peanut", "maapähkin"];
    private static readonly string[] SoyPrefixes = ["соя", "соев", "тофу", "soy", "tofu", "soija"];
    private static readonly string[] SesamePrefixes = ["сусам", "тахан", "sesame", "tahini", "seesami"];
    private static readonly string[] MustardPrefixes = ["горчиц", "mustard", "sinappi"];
    private static readonly string[] CeleryPrefixes = ["целина", "celery", "selleri"];
    private static readonly string[] LupinPrefixes = ["лупина", "lupin"];

    private static readonly string[] SulphitePrefixes = ["винен оцет", "сушена кайсия", "сушени кайсии", "dried apricot", "kuivattu aprikoosi"];

    // Whole words only: "вино" must not match "грозде" products such as "винен" or "виноград".
    private static readonly string[] SulphiteExact = ["вино", "wine", "viini"];

    private static readonly (Allergen Flag, string[] Keywords)[] NutKeywords =
    [
        (Allergen.Almond, ["бадем", "almond", "manteli"]),
        (Allergen.Hazelnut, ["лешник", "hazelnut", "hasselpähkin"]),
        (Allergen.Cashew, ["кашу", "cashew", "cashew"]),
        (Allergen.Pecan, ["пекан", "pecan", "pekaani"]),
        (Allergen.Pistachio, ["фистъ", "шам фъстък", "pistachio", "pistaasi"]),
        (Allergen.Macadamia, ["макадамия", "macadamia", "macadamia"]),
    ];

    private static readonly string[] BrazilKeywords = ["бразилски орех", "brazil nut", "parapähkin"];
    private static readonly string[] WalnutKeywords = ["орех", "walnut", "saksanpähkin"];
    private static readonly string[] NotWalnut = ["МУСКАТ", "NUTMEG", "MUSKOTTI", "КОКОС", "COCONUT", "KOOKOS", "КЕДРОВ", "PINE NUT", "КЕСТЕН", "CHESTNUT"];

    private static readonly string[] LowConfidenceKeywords =
        ["песто", "pesto", "колбас", "наденица", "sausage", "makkara", "хляб", "bread", "leipä", "сос ", "sauce", "kastike", "подправк", "seasoning", "mix"];

    private static readonly string[] GlutenFree = ["БЕЗГЛУТЕН", "GLUTEN-FREE", "GLUTEN FREE", "GLUTEENITON"];

    /// <summary>The draft for one product, from its Bulgarian name and optional English name.</summary>
    public static ProductAllergenResultPayload Draft(string key, string name, string? englishName)
    {
        var text = (name + " | " + englishName).ToUpperInvariant();
        var found = Allergen.None;

        var plantMilk = ContainsAny(text, PlantMilkMarkers) && ContainsAny(text, PlantMilkNouns);
        var nonDairyButter = ContainsAny(text, NotDairyButter) && !Matches(text, MilkPrefixes, ["voi"]);
        if (!plantMilk && !nonDairyButter && Matches(text, MilkPrefixes, MilkExact))
        {
            found |= Allergen.Milk;
        }

        if (!ContainsAny(text, GlutenFree))
        {
            if (Matches(text, WheatPrefixes, WheatExact))
            {
                found |= Allergen.Wheat;
            }

            if (Matches(text, RyePrefixes, []))
            {
                found |= Allergen.Rye;
            }

            if (Matches(text, BarleyPrefixes, []))
            {
                found |= Allergen.Barley;
            }

            if (Matches(text, OatsPrefixes, []))
            {
                found |= Allergen.Oats;
            }
        }

        AddIf(ref found, Allergen.Eggs, Matches(text, EggPrefixes, EggExact));
        AddIf(ref found, Allergen.Fish, Matches(text, FishPrefixes, FishExact));
        AddIf(ref found, Allergen.Crustaceans, Matches(text, CrustaceanPrefixes, CrustaceanExact));
        AddIf(ref found, Allergen.Molluscs, Matches(text, MolluscPrefixes, MolluscExact));
        AddIf(ref found, Allergen.Peanuts, Matches(text, PeanutPrefixes, []));
        AddIf(ref found, Allergen.Soy, Matches(text, SoyPrefixes, []));
        AddIf(ref found, Allergen.Sesame, Matches(text, SesamePrefixes, []));
        AddIf(ref found, Allergen.Mustard, Matches(text, MustardPrefixes, []));
        AddIf(ref found, Allergen.Celery, Matches(text, CeleryPrefixes, []));
        AddIf(ref found, Allergen.Lupin, Matches(text, LupinPrefixes, []));
        AddIf(ref found, Allergen.Sulphites, Matches(text, SulphitePrefixes, SulphiteExact));

        foreach (var (flag, keywords) in NutKeywords)
        {
            AddIf(ref found, flag, Matches(text, keywords, []));
        }

        if (Matches(text, BrazilKeywords, []))
        {
            found |= Allergen.BrazilNut;
        }
        else if (Matches(text, WalnutKeywords, []) && !ContainsAny(text, NotWalnut))
        {
            found |= Allergen.Walnut;
        }

        found = AllergenRules.Normalize(found);
        var codes = ClassificationVocabulary.AllergenCode.ToCodes(found);
        var confidence = ContainsAny(text, LowConfidenceKeywords) ? ProductAllergenVocabulary.Low : ProductAllergenVocabulary.High;
        var reason = codes.Count == 0
            ? "Fake keyword rules found no Annex II allergen."
            : "Fake keyword rules matched: " + string.Join(", ", codes) + ".";
        return new ProductAllergenResultPayload(key, codes, confidence, reason);
    }

    private static void AddIf(ref Allergen found, Allergen flag, bool condition)
    {
        if (condition)
        {
            found |= flag;
        }
    }

    private static bool Matches(string upperText, string[] prefixes, string[] exact)
    {
        foreach (var keyword in prefixes)
        {
            if (FindWord(upperText, keyword.ToUpperInvariant(), wholeWord: false))
            {
                return true;
            }
        }

        foreach (var keyword in exact)
        {
            if (FindWord(upperText, keyword.ToUpperInvariant(), wholeWord: true))
            {
                return true;
            }
        }

        return false;
    }

    private static bool FindWord(string text, string keyword, bool wholeWord)
    {
        var index = 0;
        while ((index = text.IndexOf(keyword, index, StringComparison.Ordinal)) >= 0)
        {
            var startsWord = index == 0 || !char.IsLetter(text[index - 1]);
            var end = index + keyword.Length;
            var endsWord = end >= text.Length || !char.IsLetter(text[end]);
            if (startsWord && (!wholeWord || endsWord))
            {
                return true;
            }

            index++;
        }

        return false;
    }

    private static bool ContainsAny(string upperText, string[] keywords) =>
        keywords.Any(keyword => upperText.Contains(keyword.ToUpperInvariant(), StringComparison.Ordinal));
}

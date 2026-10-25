using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace FridgeFork.Importer.Parsing;

/// <summary>The normalised form of a source ingredient name.</summary>
/// <param name="Key">Canonical lower-case Bulgarian name: the product's import key and BG name.</param>
/// <param name="Cleaned">The cleaned source spelling, kept as a synonym when it differs from the key.</param>
/// <param name="RejectReason">Why the name cannot become a product, or null when it can.</param>
public sealed record NormalisedIngredientName(string Key, string Cleaned, string? RejectReason)
{
    public bool IsUsable => RejectReason is null;
}

/// <summary>
/// Turns the source's free-text ingredient names (5,295 of them, with typos, Latin look-alike letters,
/// singular/plural variants and pasted sentences) into product keys. Several source names can map to
/// one product; every other spelling becomes a synonym of it. Pure and stateless.
/// </summary>
/// <remarks>
/// Steps: decode HTML, map Latin look-alikes to Cyrillic inside Cyrillic words, lower-case, drop
/// parenthesised text and surrounding punctuation, collapse whitespace, then apply the curated
/// <see cref="Synonyms"/> table. Names longer than <see cref="MaxNameLength"/> or without letters are rejected.
/// </remarks>
public sealed partial class IngredientNameNormaliser
{
    /// <summary>Longest usable product name (the column allows 100).</summary>
    public const int MaxNameLength = 60;

    private static readonly CultureInfo Bulgarian = CultureInfo.GetCultureInfo("bg-BG");

    /// <summary>Latin letters that look like Cyrillic ones, a common defect of scraped Bulgarian text.</summary>
    private static readonly Dictionary<char, char> LookAlikes = new()
    {
        ['a'] = 'а', ['e'] = 'е', ['o'] = 'о', ['p'] = 'р', ['c'] = 'с', ['x'] = 'х', ['y'] = 'у', ['k'] = 'к',
        ['m'] = 'м', ['t'] = 'т', ['h'] = 'н', ['b'] = 'в', ['A'] = 'А', ['E'] = 'Е', ['O'] = 'О', ['P'] = 'Р',
        ['C'] = 'С', ['X'] = 'Х', ['K'] = 'К', ['M'] = 'М', ['T'] = 'Т', ['H'] = 'Н', ['B'] = 'В', ['ĸ'] = 'к',
    };

    /// <summary>
    /// Curated variant → canonical product name. Covers the most used ingredients' singular/plural forms,
    /// word-order variants and frequent typos. Extend it as the map report shows new merge candidates.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Synonyms { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // eggs and dairy
        ["яйце"] = "яйца", ["пресни яйца"] = "яйца", ["цели яйца"] = "яйца",
        ["жълтък"] = "жълтъци", ["яйчни жълтъци"] = "жълтъци", ["яйчен жълтък"] = "жълтъци",
        ["белтък"] = "белтъци", ["яйчни белтъци"] = "белтъци", ["яйчен белтък"] = "белтъци",
        ["краве масло"] = "масло", ["масло краве"] = "масло", ["българско масло"] = "масло",
        ["мляко"] = "прясно мляко", ["пълномаслено прясно мляко"] = "прясно мляко", ["прясно мляко 3%"] = "прясно мляко",
        ["кисело мляко 2%"] = "кисело мляко", ["кисело мляко 3.6%"] = "кисело мляко", ["цедено кисело мляко"] = "цедено мляко",
        ["бяло сирене"] = "сирене", ["краве сирене"] = "сирене", ["бяло саламурено сирене"] = "сирене", ["сирене краве"] = "сирене",
        ["кашкавал краве"] = "кашкавал", ["настърган кашкавал"] = "кашкавал",
        ["сметана за готвене"] = "сметана", ["течна сметана"] = "сметана", ["готварска сметана"] = "сметана",

        // pantry
        ["бяло брашно"] = "брашно", ["брашно тип 500"] = "брашно", ["пшеничено брашно"] = "брашно",
        ["кристална захар"] = "захар", ["бяла захар"] = "захар", ["захар пудра"] = "пудра захар",
        ["готварска сол"] = "сол", ["морска сол"] = "сол",
        ["слънчогледово олио"] = "олио", ["олио слънчогледово"] = "олио", ["растително масло"] = "олио",
        ["маслиново масло"] = "зехтин", ["зехтин екстра върджин"] = "зехтин",
        ["черен пипер на прах"] = "черен пипер", ["млян черен пипер"] = "черен пипер", ["смлян черен пипер"] = "черен пипер",
        ["червен пипер на прах"] = "червен пипер", ["сладък червен пипер"] = "червен пипер",
        ["ванилия на прах"] = "ванилия", ["ванилин"] = "ванилия", ["ванилова захар"] = "ванилия",
        ["бакпулвер за тесто"] = "бакпулвер", ["сода"] = "сода бикарбонат", ["сода за хляб"] = "сода бикарбонат",
        ["прясна мая"] = "мая", ["суха мая"] = "мая", ["мая за хляб"] = "мая",
        ["пюре от домати"] = "доматено пюре",
        ["винен оцет"] = "оцет", ["ябълков оцет"] = "оцет",
        ["пчелен мед"] = "мед", ["какао на прах"] = "какао",
        ["натрошени орехи"] = "орехи", ["орехови ядки"] = "орехи", ["смлени орехи"] = "орехи",
        ["зеленчуков бульон"] = "бульон", ["пилешки бульон"] = "бульон",

        // vegetables and herbs
        ["лукче"] = "лук", ["глава лук"] = "лук", ["кромид лук"] = "лук", ["стар лук"] = "лук", ["глави лук"] = "лук",
        ["кромид"] = "лук",
        ["пресен лук"] = "зелен лук",
        ["скилидки чесън"] = "чесън", ["чесън скилидки"] = "чесън", ["скилидка чесън"] = "чесън",
        ["морков"] = "моркови", ["картоф"] = "картофи", ["домат"] = "домати", ["доматите"] = "домати",
        ["чушка"] = "чушки", ["червена чушка"] = "червени чушки", ["зелена чушка"] = "зелени чушки",
        ["тиквичка"] = "тиквички", ["тиквичи"] = "тиквички", ["патладжан"] = "патладжани",
        ["краставица"] = "краставици", ["лимон"] = "лимони", ["ябълка"] = "ябълки", ["портокал"] = "портокали",
        ["гъба"] = "гъби", ["пресни гъби"] = "гъби",
        ["пресен магданоз"] = "магданоз", ["магданоз връзка"] = "магданоз", ["пресен копър"] = "копър",
        ["праз"] = "праз лук",
        ["сок от лимон"] = "лимонов сок", ["лимонов сок фреш"] = "лимонов сок",

        // meat
        ["свински месо"] = "свинско месо", ["свинско"] = "свинско месо", ["пилешко"] = "пилешко месо",
        ["телешко"] = "телешко месо", ["агнешко"] = "агнешко месо",
        ["смесена кайма"] = "кайма", ["кайма смесена"] = "кайма",

        // English names in the source
        ["eggs"] = "яйца", ["butter"] = "масло", ["fresh milk"] = "прясно мляко", ["powdered sugar"] = "пудра захар",
        ["vanilla"] = "ванилия", ["cocoa"] = "какао", ["biscuits"] = "бисквити", ["sugar"] = "захар", ["flour"] = "брашно",
    };

    public NormalisedIngredientName Normalise(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new NormalisedIngredientName(string.Empty, string.Empty, "empty");
        }

        var text = WebUtility.HtmlDecode(raw).Normalize(NormalizationForm.FormC);
        text = DigitThreeAsZe().Replace(text, "з");
        text = FixLookAlikes(text);
        text = text.ToLower(Bulgarian).Replace('ѝ', 'и');
        text = Parenthesised().Replace(text, " ");
        text = Quotes().Replace(text, " ");
        text = Whitespace().Replace(text, " ").Trim().Trim('.', ',', ';', ':', '-', '*', '!', '?', '[', ']', ' ');
        text = LeadingAmount().Replace(text, string.Empty);
        text = Whitespace().Replace(text, " ").Trim();

        if (text.Length == 0 || !text.Any(char.IsLetter))
        {
            return new NormalisedIngredientName(string.Empty, text, "no letters");
        }

        if (text.Length > MaxNameLength)
        {
            return new NormalisedIngredientName(string.Empty, text[..MaxNameLength], "too long");
        }

        var key = Synonyms.TryGetValue(text, out var canonical) ? canonical : text;
        return new NormalisedIngredientName(key, text, null);
    }

    /// <summary>Replaces Latin look-alikes only inside words that also contain Cyrillic letters.</summary>
    private static string FixLookAlikes(string text) =>
        Word().Replace(text, match =>
        {
            var word = match.Value;
            if (!word.Any(IsCyrillic) || !word.Any(c => LookAlikes.ContainsKey(c)))
            {
                return word;
            }

            var chars = word.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if (LookAlikes.TryGetValue(chars[i], out var cyrillic))
                {
                    chars[i] = cyrillic;
                }
            }

            return new string(chars);
        });

    private static bool IsCyrillic(char c) => c is >= 'Ѐ' and <= 'ӿ';

    [GeneratedRegex(@"\([^()]*\)")]
    private static partial Regex Parenthesised();

    /// <summary>The digit 3 typed for "З" at the start of a Cyrillic word: "3ахар" -> "захар".</summary>
    [GeneratedRegex(@"(?<![\p{L}\d])3(?=\p{IsCyrillic}{2})")]
    private static partial Regex DigitThreeAsZe();

    /// <summary>A number typed into the name field: "5 яйца" -> "яйца".</summary>
    [GeneratedRegex(@"^\d+(?:[.,]\d+)?\s+(?=\p{L})")]
    private static partial Regex LeadingAmount();

    [GeneratedRegex("[\"'„“”«»`]")]
    private static partial Regex Quotes();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex Word();
}

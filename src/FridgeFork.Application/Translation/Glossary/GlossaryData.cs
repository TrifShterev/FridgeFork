using static FridgeFork.Application.Translation.ClassificationVocabulary.ProductCategory;

namespace FridgeFork.Application.Translation.Glossary;

/// <summary>
/// The fixed BG / EN / FI glossary. English is British English; Finnish is standard Finnish (yleiskieli).
/// Verbs are in the imperative as they appear in steps: polite plural (BG), imperative (EN), second-person
/// singular (FI). Changing an entry changes every future translation, so keep it small and precise.
/// </summary>
internal static class GlossaryData
{
    public static IReadOnlyList<GlossaryEntry> Entries { get; } =
    [
        // ------------------------------------------------------------ Units and measures
        Unit("г", "g", "g", "grams"),
        Unit("гр.", "g", "g", "grams"),
        Unit("кг", "kg", "kg"),
        Unit("мл", "ml", "ml"),
        Unit("л", "l", "l", "litres"),
        Unit("с.л.", "tbsp", "rkl", "tablespoon, 15 ml"),
        Unit("ч.л.", "tsp", "tl", "teaspoon, 5 ml"),
        Unit("к.л.", "coffee spoon", "kahvilusikallinen", "about 2.5 ml"),
        Unit("ч.ч.", "cup", "kuppi", "tea cup, about 200 ml"),
        Unit("водна чаша", "glass", "lasillinen", "water glass, about 250 ml"),
        Unit("щипка", "pinch", "ripaus"),
        Unit("на вкус", "to taste", "maun mukaan"),
        Unit("бр.", "pcs", "kpl", "pieces"),
        Unit("скилидка", "clove", "kynsi", "of garlic"),
        Unit("връзка", "bunch", "nippu"),
        Unit("стрък", "sprig", "oksa"),
        Unit("глава", "head", "kerä", "of cabbage or lettuce; 'глава лук' is simply an onion"),
        Unit("филия", "slice", "viipale", "of bread"),
        Unit("резен", "slice", "siivu"),
        Unit("шепа", "handful", "kourallinen"),
        Unit("пакет", "packet", "paketti"),
        Unit("пакетче", "sachet", "pussi"),
        Unit("консерва", "tin", "tölkki"),
        Unit("буркан", "jar", "purkki"),
        Unit("кофичка", "pot", "purkki", "of yoghurt, usually 400 g"),
        Unit("капка", "drop", "tippa"),
        Unit("лист", "leaf", "lehti"),

        // ------------------------------------------------------------ Cooking verbs and phrases
        Verb("нарежете", "chop", "pilko"),
        Verb("нарежете на кубчета", "dice", "kuutioi"),
        Verb("нарежете на ситно", "finely chop", "hienonna"),
        Verb("нарежете на резени", "slice", "viipaloi"),
        Verb("настържете", "grate", "raasta"),
        Verb("обелете", "peel", "kuori"),
        Verb("измийте", "wash", "pese"),
        Verb("запържете", "sauté", "kuullota", "fry briefly in a little fat"),
        Verb("изпържете", "fry", "paista"),
        Verb("задушете", "braise", "hauduta"),
        Verb("сварете", "boil", "keitä"),
        Verb("изпечете", "bake", "paista uunissa"),
        Verb("запечете", "bake until golden", "gratinoi"),
        Verb("изпечете на скара", "grill", "grillaa"),
        Verb("бланширайте", "blanch", "ryöppää"),
        Verb("разбъркайте", "stir", "sekoita"),
        Verb("разбийте", "whisk", "vatkaa"),
        Verb("омесете", "knead", "vaivaa"),
        Verb("овкусете", "season", "mausta"),
        Verb("посолете", "salt", "suolaa"),
        Verb("оваляйте", "coat", "pyöritä"),
        Verb("панирайте", "coat in breadcrumbs", "leivitä"),
        Verb("поръсете", "sprinkle", "ripottele"),
        Verb("залейте", "pour over", "kaada päälle"),
        Verb("прецедете", "strain", "siivilöi"),
        Verb("отцедете", "drain", "valuta"),
        Verb("накиснете", "soak", "liota"),
        Verb("смелете", "mince", "jauha"),
        Verb("пасирайте", "purée", "soseuta"),
        Verb("охладете", "chill", "jäähdytä"),
        Verb("загрейте", "heat", "kuumenna"),
        Verb("намажете", "grease", "voitele"),
        Verb("мариновайте", "marinate", "marinoi"),
        Verb("покрийте", "cover", "peitä"),
        Verb("гарнирайте", "garnish", "koristele"),
        Verb("поднесете", "serve", "tarjoile"),
        Verb("сервирайте", "serve", "tarjoile"),
        Verb("предварително загрята фурна", "preheated oven", "esilämmitetty uuni"),
        Verb("на тих огън", "over a low heat", "miedolla lämmöllä"),
        Verb("на силен огън", "over a high heat", "kovalla lämmöllä"),
        Verb("до готовност", "until cooked", "kypsäksi"),
        Verb("до златисто", "until golden", "kullanruskeaksi"),
        Verb("на водна баня", "in a bain-marie", "vesihauteessa"),

        // ------------------------------------------------------------ Ingredients: pantry staples
        Staple("сол", "salt", "suola"),
        Staple("черен пипер", "black pepper", "mustapippuri"),
        Staple("червен пипер", "paprika", "paprikajauhe", "ground sweet paprika, not a fresh pepper"),
        Staple("захар", "sugar", "sokeri"),
        Staple("брашно", "flour", "vehnäjauho", "plain wheat flour"),
        Staple("олио", "sunflower oil", "auringonkukkaöljy"),
        Staple("слънчогледово масло", "sunflower oil", "auringonkukkaöljy"),
        Staple("зехтин", "olive oil", "oliiviöljy"),
        Staple("маслиново масло", "olive oil", "oliiviöljy"),
        Staple("оцет", "vinegar", "etikka"),
        Staple("вода", "water", "vesi"),
        Staple("дафинов лист", "bay leaf", "laakerinlehti"),
        Staple("кимион", "cumin", "juustokumina", "not caraway"),
        Staple("чубрица", "savory", "kynteli", "dried summer savory"),
        Staple("канела", "cinnamon", "kaneli"),
        Staple("бакпулвер", "baking powder", "leivinjauhe"),
        Staple("сода бикарбонат", "bicarbonate of soda", "ruokasooda"),

        // ------------------------------------------------------------ Ingredients: pantry
        Ingredient("ванилия", "vanilla", "vanilja", Pantry),
        Ingredient("мая", "yeast", "hiiva", Pantry),
        Ingredient("ориз", "rice", "riisi", Pantry),
        Ingredient("макарони", "macaroni", "makaronit", Pantry),
        Ingredient("спагети", "spaghetti", "spagetti", Pantry),
        Ingredient("боб", "dried beans", "kuivatut pavut", Pantry),
        Ingredient("леща", "lentils", "linssit", Pantry),
        Ingredient("нахут", "chickpeas", "kikherneet", Pantry),
        Ingredient("хляб", "bread", "leipä", Pantry),
        Ingredient("галета", "breadcrumbs", "korppujauho", Pantry),
        Ingredient("орехи", "walnuts", "saksanpähkinät", Pantry),
        Ingredient("мед", "honey", "hunaja", Pantry),
        Ingredient("доматено пюре", "tomato purée", "tomaattipyree", Pantry),
        Ingredient("шоколад", "chocolate", "suklaa", Pantry),
        Ingredient("какао", "cocoa powder", "kaakaojauhe", Pantry),
        Ingredient("горчица", "mustard", "sinappi", Pantry),
        Ingredient("майонеза", "mayonnaise", "majoneesi", Pantry),

        // ------------------------------------------------------------ Ingredients: dairy and eggs
        Ingredient("масло", "butter", "voi", DairyAndEggs, "on its own 'масло' means butter"),
        Ingredient("мляко", "milk", "maito", DairyAndEggs),
        Ingredient("прясно мляко", "milk", "maito", DairyAndEggs, "fresh milk"),
        Ingredient("кисело мляко", "yoghurt", "jogurtti", DairyAndEggs, "Bulgarian yoghurt"),
        Ingredient("сирене", "white brine cheese", "fetajuusto", DairyAndEggs, "Bulgarian sirene, similar to feta"),
        Ingredient("кашкавал", "yellow cheese (kashkaval)", "kashkaval-juusto", DairyAndEggs, "semi-hard yellow cheese"),
        Ingredient("извара", "curd cheese", "rahka", DairyAndEggs),
        Ingredient("сметана", "cream", "kerma", DairyAndEggs),
        Ingredient("заквасена сметана", "sour cream", "smetana", DairyAndEggs),
        Ingredient("яйце", "egg", "kananmuna", DairyAndEggs),
        Ingredient("жълтък", "egg yolk", "keltuainen", DairyAndEggs),
        Ingredient("белтък", "egg white", "valkuainen", DairyAndEggs),

        // ------------------------------------------------------------ Ingredients: meat and fish
        Ingredient("пилешко месо", "chicken", "kana", MeatAndFish),
        Ingredient("пилешки гърди", "chicken breast", "broilerin rintafilee", MeatAndFish),
        Ingredient("свинско месо", "pork", "sianliha", MeatAndFish),
        Ingredient("телешко месо", "beef", "naudanliha", MeatAndFish, "usually beef, sometimes veal"),
        Ingredient("агнешко месо", "lamb", "lampaanliha", MeatAndFish),
        Ingredient("кайма", "minced meat", "jauheliha", MeatAndFish),
        Ingredient("наденица", "sausage", "makkara", MeatAndFish),
        Ingredient("бекон", "bacon", "pekoni", MeatAndFish),
        Ingredient("шунка", "ham", "kinkku", MeatAndFish),
        Ingredient("риба", "fish", "kala", MeatAndFish),
        Ingredient("сьомга", "salmon", "lohi", MeatAndFish),
        Ingredient("скумрия", "mackerel", "makrilli", MeatAndFish),

        // ------------------------------------------------------------ Ingredients: vegetables, fruit and herbs
        Ingredient("лук", "onion", "sipuli", Vegetables),
        Ingredient("зелен лук", "spring onion", "kevätsipuli", Vegetables),
        Ingredient("праз", "leek", "purjo", Vegetables),
        Ingredient("чесън", "garlic", "valkosipuli", Vegetables),
        Ingredient("домат", "tomato", "tomaatti", Vegetables),
        Ingredient("краставица", "cucumber", "kurkku", Vegetables),
        Ingredient("чушка", "bell pepper", "paprika", Vegetables, "a fresh sweet pepper"),
        Ingredient("люта чушка", "chilli", "chili", Vegetables),
        Ingredient("картоф", "potato", "peruna", Vegetables),
        Ingredient("морков", "carrot", "porkkana", Vegetables),
        Ingredient("зеле", "cabbage", "kaali", Vegetables),
        Ingredient("тиквичка", "courgette", "kesäkurpitsa", Vegetables),
        Ingredient("патладжан", "aubergine", "munakoiso", Vegetables),
        Ingredient("спанак", "spinach", "pinaatti", Vegetables),
        Ingredient("гъби", "mushrooms", "sienet", Vegetables),
        Ingredient("грах", "peas", "herneet", Vegetables),
        Ingredient("царевица", "sweetcorn", "maissi", Vegetables),
        Ingredient("магданоз", "parsley", "persilja", Vegetables),
        Ingredient("копър", "dill", "tilli", Vegetables),
        Ingredient("босилек", "basil", "basilika", Vegetables),
        Ingredient("джоджен", "mint", "minttu", Vegetables, "spearmint"),
        Ingredient("лимон", "lemon", "sitruuna", Vegetables),
        Ingredient("ябълка", "apple", "omena", Vegetables),
    ];

    private static GlossaryEntry Unit(string bg, string en, string fi, string? note = null) =>
        new(GlossaryKind.Unit, bg, en, fi, note);

    private static GlossaryEntry Verb(string bg, string en, string fi, string? note = null) =>
        new(GlossaryKind.Verb, bg, en, fi, note);

    private static GlossaryEntry Ingredient(string bg, string en, string fi, string category, string? note = null) =>
        new(GlossaryKind.Ingredient, bg, en, fi, note, category);

    private static GlossaryEntry Staple(string bg, string en, string fi, string? note = null) =>
        new(GlossaryKind.Ingredient, bg, en, fi, note, Pantry, IsPantryStaple: true);
}

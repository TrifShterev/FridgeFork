using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Importer.Seeding;

/// <summary>How a seeded recipe's EN/FI translations are reviewed.</summary>
internal enum SeedReview
{
    /// <summary>EN and FI both Reviewed: visible in every language.</summary>
    Visible,

    /// <summary>EN and FI both Draft: waits in the admin review queue.</summary>
    Draft,

    /// <summary>EN Reviewed, FI Draft: visible in BG and EN only.</summary>
    EnOnly,

    /// <summary>FI Reviewed, EN Draft: visible in BG and FI only.</summary>
    FiOnly,
}

/// <summary>Title, description and two steps in one language.</summary>
internal sealed record SeedText(string Title, string Description, string Step1, string Step2);

/// <summary>
/// One seeded recipe. Ingredients use a compact form: <c>key amount unit</c> joined by '|', where amount is '-' for none,
/// and a trailing <c>?</c> marks the line optional (e.g. <c>tomato 300 g|salt - taste|parsley 1 bunch ?</c>).
/// </summary>
internal sealed record SeedRecipe(
    string Slug,
    Course Course,
    string Cuisine,
    int Minutes,
    int Servings,
    Difficulty Difficulty,
    SeedReview Review,
    string Ingredients,
    SeedText Bg,
    SeedText En,
    SeedText Fi,
    ContentSource Source = ContentSource.Kaggle,
    string? SourceUrl = null);

/// <summary>One seeded product: key (the ExternalId suffix), category, pantry flag and BG/EN/FI names with synonyms.</summary>
internal sealed record SeedProduct(
    string Key,
    ProductCategory Category,
    bool IsStaple,
    (string Name, string[] Synonyms) Bg,
    (string Name, string[] Synonyms) En,
    (string Name, string[] Synonyms) Fi);

/// <summary>
/// Original test content for the e2e profile: short recipes written for FridgeFork tests, not taken from any source.
/// Reference fridge for the guaranteed Bulgarian menu: egg, tomato, cucumber, potato, onion, sirene, milk
/// (plus pantry staples salt, black-pepper, sunflower-oil, olive-oil, water, sugar, flour).
/// </summary>
internal static class E2eSeedData
{
    private const ProductCategory D = ProductCategory.DairyAndEggs;
    private const ProductCategory V = ProductCategory.Vegetables;
    private const ProductCategory M = ProductCategory.MeatAndFish;
    private const ProductCategory P = ProductCategory.Pantry;

    private static SeedProduct Pr(string key, ProductCategory category, bool staple, string bg, string en, string fi)
    {
        static (string, string[]) Split(string value)
        {
            var parts = value.Split(';', 2);
            return (parts[0], parts.Length > 1 ? parts[1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : []);
        }

        return new SeedProduct(key, category, staple, Split(bg), Split(en), Split(fi));
    }

    public static IReadOnlyList<SeedProduct> Products { get; } =
    [
        Pr("egg", D, false, "Яйца;яйце", "Egg;eggs", "Kananmuna;kananmunat,muna"),
        Pr("milk", D, false, "Мляко;прясно мляко", "Milk;whole milk", "Maito;täysmaito"),
        Pr("sirene", D, false, "Сирене;бяло сирене,саламурено сирене", "White brine cheese;feta,sirene,white cheese", "Valkoinen suolaliemijuusto;feta,sireeni"),
        Pr("yoghurt", D, false, "Кисело мляко;йогурт", "Yoghurt;yogurt", "Jogurtti"),
        Pr("butter", D, false, "Масло;краве масло", "Butter", "Voi"),
        Pr("mozzarella", D, false, "Моцарела", "Mozzarella", "Mozzarella"),
        Pr("parmesan", D, false, "Пармезан", "Parmesan;parmigiano", "Parmesaani"),
        Pr("creme-fraiche", D, false, "Крем фреш", "Crème fraîche;creme fraiche,sour cream", "Ranskankerma;creme fraiche"),
        Pr("tomato", V, false, "Домати;домат", "Tomato;tomatoes", "Tomaatti;tomaatit"),
        Pr("cucumber", V, false, "Краставици;краставица", "Cucumber", "Kurkku"),
        Pr("potato", V, false, "Картофи;картоф", "Potato;potatoes", "Peruna;perunat"),
        Pr("onion", V, false, "Лук;кромид лук,червен лук", "Onion;onions", "Sipuli"),
        Pr("garlic", V, false, "Чесън;чесно", "Garlic", "Valkosipuli"),
        Pr("pepper", V, false, "Чушки;чушка,зелена чушка", "Bell pepper;pepper,capsicum", "Paprika;paprikat"),
        Pr("carrot", V, false, "Моркови;морков", "Carrot", "Porkkana"),
        Pr("zucchini", V, false, "Тиквички;тиквичка", "Zucchini;courgette", "Kesäkurpitsa"),
        Pr("mushroom", V, false, "Гъби;гъба,шампиони", "Mushrooms;champignons", "Sieni;herkkusieni"),
        Pr("spinach", V, false, "Спанак", "Spinach", "Pinaatti"),
        Pr("lemon", V, false, "Лимон;лимони", "Lemon", "Sitruuna"),
        Pr("apple", V, false, "Ябълки;ябълка", "Apple;apples", "Omena"),
        Pr("basil", V, false, "Босилек", "Basil", "Basilika"),
        Pr("parsley", V, false, "Магданоз", "Parsley", "Persilja"),
        Pr("dill", V, false, "Копър", "Dill", "Tilli"),
        Pr("olive", V, false, "Маслини;зелени маслини,черни маслини", "Olives;olive", "Oliivit;oliivi"),
        Pr("chicken", M, false, "Пилешки гърди;пилешко филе,пилешко месо", "Chicken breast;chicken", "Broilerin rintafilee;kana"),
        Pr("mince", M, false, "Кайма", "Minced meat;ground beef,mince", "Jauheliha"),
        Pr("salmon", M, false, "Сьомга", "Salmon", "Lohi"),
        Pr("salt", P, true, "Сол", "Salt", "Suola"),
        Pr("black-pepper", P, true, "Черен пипер;пипер", "Black pepper", "Mustapippuri"),
        Pr("sunflower-oil", P, true, "Слънчогледово олио;олио", "Sunflower oil;vegetable oil,oil", "Auringonkukkaöljy;ruokaöljy"),
        Pr("olive-oil", P, true, "Зехтин;маслиново масло", "Olive oil", "Oliiviöljy"),
        Pr("water", P, true, "Вода", "Water", "Vesi"),
        Pr("sugar", P, true, "Захар", "Sugar", "Sokeri"),
        Pr("flour", P, true, "Брашно", "Flour;wheat flour", "Jauho;vehnäjauho"),
        Pr("paprika", P, false, "Червен пипер;мляна чушка", "Paprika;sweet paprika,red pepper powder", "Paprikajauhe"),
        Pr("rice", P, false, "Ориз", "Rice", "Riisi"),
        Pr("spaghetti", P, false, "Спагети;паста", "Spaghetti;pasta", "Spagetti;pasta"),
        Pr("bread", P, false, "Хляб;филии", "Bread", "Leipä"),
        Pr("honey", P, false, "Мед", "Honey", "Hunaja"),
        Pr("walnut", P, false, "Орехи;орех", "Walnuts;walnut", "Saksanpähkinät;saksanpähkinä"),
        Pr("oats", P, false, "Овесени ядки", "Rolled oats;oats,porridge oats", "Kaurahiutaleet"),
        Pr("cinnamon", P, false, "Канела", "Cinnamon", "Kaneli"),
        Pr("hazelnut", P, false, "Лешници;лешник", "Hazelnuts;hazelnut", "Hasselpähkinät;hasselpähkinä"),
    ];

    // Three Bulgarian recipes (one per course) stand in for the gotvach.bg import: visible in the app, never indexable.
    // Everything else in the seed stands in for the Kaggle import (the SeedRecipe default).
    private const ContentSource GotvachSource = ContentSource.Gotvach;

    private const ProductDietTraits None = ProductDietTraits.None;
    private const ProductDietTraits Dairy = ProductDietTraits.Dairy | ProductDietTraits.Lactose;
    private const ProductDietTraits Carb = ProductDietTraits.HighCarb;
    private const ProductDietTraits Wheat = ProductDietTraits.Gluten | ProductDietTraits.HighCarb;

    /// <summary>
    /// Diet traits of every seeded product, written by hand so the E2E database has real diet codes without any AI call
    /// (the real importer asks the classifier; see <c>DietStages</c>). Same vocabulary and same conventions as the
    /// classifier prompt: root vegetables, fruit, sugar, grains and legumes are HighCarb; parmesan keeps Dairy but
    /// not Lactose (aged); honey is an animal by-product. A seeded product missing here fails the seed loudly.
    /// </summary>
    public static IReadOnlyDictionary<string, ProductDietTraits> ProductTraits { get; } = new Dictionary<string, ProductDietTraits>(StringComparer.Ordinal)
    {
        ["egg"] = ProductDietTraits.Egg,
        ["milk"] = Dairy,
        ["sirene"] = Dairy,
        ["yoghurt"] = Dairy,
        ["butter"] = Dairy,
        ["mozzarella"] = Dairy,
        ["parmesan"] = ProductDietTraits.Dairy,
        ["creme-fraiche"] = Dairy,
        ["tomato"] = None,
        ["cucumber"] = None,
        ["potato"] = Carb,
        ["onion"] = None,
        ["garlic"] = None,
        ["pepper"] = None,
        ["carrot"] = Carb,
        ["zucchini"] = None,
        ["mushroom"] = None,
        ["spinach"] = None,
        ["lemon"] = None,
        ["apple"] = Carb,
        ["basil"] = None,
        ["parsley"] = None,
        ["dill"] = None,
        ["olive"] = None,
        ["chicken"] = ProductDietTraits.Meat,
        ["mince"] = ProductDietTraits.Meat,
        ["salmon"] = ProductDietTraits.Fish,
        ["salt"] = None,
        ["black-pepper"] = None,
        ["sunflower-oil"] = None,
        ["olive-oil"] = None,
        ["water"] = None,
        ["sugar"] = Carb,
        ["flour"] = Wheat,
        ["paprika"] = None,
        ["rice"] = Carb,
        ["spaghetti"] = Wheat,
        ["bread"] = Wheat,
        ["honey"] = ProductDietTraits.AnimalByproduct | ProductDietTraits.HighCarb,
        ["walnut"] = None,
        ["oats"] = Wheat,
        ["cinnamon"] = None,
        ["hazelnut"] = None,
    };

    /// <summary>Seeded allergen state of one product: Confirmed (reviewed) or Suggested with the AI's confidence and reason.</summary>
    internal sealed record SeedAllergen(Allergen Allergens, bool Confirmed, string? Confidence = null, string? Reason = null);

    /// <summary>
    /// Allergens of the seeded products for the allergen-labelling E2E tests. Products not listed stay Unclassified.
    /// Recipe "baked-apples" (apple, walnut, honey, cinnamon) has every product Confirmed = complete; every other seeded
    /// recipe has at least one unconfirmed product = incomplete. "oats" is Suggested with low confidence.
    /// </summary>
    public static IReadOnlyDictionary<string, SeedAllergen> ProductAllergens { get; } = new Dictionary<string, SeedAllergen>(StringComparer.Ordinal)
    {
        ["milk"] = new(Allergen.Milk, true),
        ["flour"] = new(Allergen.Gluten | Allergen.Wheat, true),
        ["hazelnut"] = new(Allergen.Nuts | Allergen.Hazelnut, true),
        ["walnut"] = new(Allergen.Nuts | Allergen.Walnut, true),
        ["apple"] = new(Allergen.None, true),
        ["honey"] = new(Allergen.None, true),
        ["cinnamon"] = new(Allergen.None, true),
        ["oats"] = new(Allergen.Gluten | Allergen.Oats, false, "low", "Oats are often cross-contaminated with wheat; the generic product is not guaranteed gluten-free."),
    };

    /// <summary>Cuisines whose seeded recipes are flagged Mediterranean (the classifier's judgement, fixed for the seed).</summary>
    public static bool IsMediterranean(string cuisine) => cuisine is "greek" or "italian";

    private static SeedText T(string title, string description, string step1, string step2) => new(title, description, step1, step2);

    private const Difficulty Easy = Difficulty.Easy;
    private const Difficulty Med = Difficulty.Medium;
    private const SeedReview Vis = SeedReview.Visible;

    public static IReadOnlyList<SeedRecipe> Recipes { get; } =
    [
        // ---------------------------------------------------------------- Bulgarian (all visible: the guaranteed menu)
        new("shopska-salad", Course.Starter, "bulgarian", 15, 2, Easy, Vis,
            "tomato 300 g|cucumber 200 g|onion 50 g|sirene 100 g|sunflower-oil 2 tbsp|salt - taste|parsley 1 bunch ?",
            T("Шопска салата", "Свежа салата със сирене, тест рецепта.", "Нарежете доматите, краставиците и лука на едро и ги разбъркайте с олиото и солта.", "Настържете сиренето отгоре и поднесете веднага."),
            T("Shopska salad", "A fresh salad topped with white cheese (test recipe).", "Chop the tomatoes, cucumbers and onion coarsely and toss with the oil and salt.", "Grate the cheese on top and serve at once."),
            T("Shopska-salaatti", "Tuore salaatti suolaliemijuuston kera (testiresepti).", "Pilko tomaatit, kurkut ja sipuli karkeasti ja sekoita öljyn ja suolan kanssa.", "Raasta juusto päälle ja tarjoa heti.")),
        new("tarator", Course.Starter, "bulgarian", 10, 2, Easy, Vis,
            "yoghurt 400 g|cucumber 200 g|garlic 1 clove|water 100 ml|sunflower-oil 1 tbsp|salt - taste|walnut 50 g ?|dill 1 bunch ?",
            T("Таратор", "Студена супа от кисело мляко и краставици, тест рецепта.", "Нарежете краставиците на дребно и смачкайте чесъна със солта.", "Смесете с киселото мляко, водата и олиото и охладете."),
            T("Tarator", "A cold yoghurt and cucumber soup (test recipe).", "Dice the cucumbers and crush the garlic with the salt.", "Stir in the yoghurt, water and oil, then chill."),
            T("Tarator", "Kylmä jogurtti-kurkkukeitto (testiresepti).", "Kuutioi kurkut ja murskaa valkosipuli suolan kanssa.", "Sekoita joukkoon jogurtti, vesi ja öljy ja jäähdytä.")),
        new("roasted-pepper-salad", Course.Starter, "bulgarian", 30, 3, Easy, Vis,
            "pepper 3 pc|garlic 2 clove|sunflower-oil 2 tbsp|salt - taste|parsley 1 bunch ?",
            T("Салата от печени чушки", "Печени чушки с чесън, тест рецепта.", "Изпечете чушките, обелете ги и ги нарежете на ленти.", "Подправете с чесън, олио и сол."),
            T("Roasted pepper salad", "Roasted peppers with garlic (test recipe).", "Roast the peppers, peel them and cut into strips.", "Dress with garlic, oil and salt."),
            T("Paahdettu paprikasalaatti", "Paahdettuja paprikoita valkosipulilla (testiresepti).", "Paahda paprikat, kuori ne ja leikkaa suikaleiksi.", "Mausta valkosipulilla, öljyllä ja suolalla."),
            GotvachSource, "https://recepti.gotvach.bg/r-900001"),
        new("potatoes-eggs-cheese", Course.Main, "bulgarian", 40, 3, Easy, Vis,
            "potato 500 g|egg 3 pc|sirene 100 g|onion 1 pc|sunflower-oil 2 tbsp|salt - taste|black-pepper - taste",
            T("Картофи с яйца и сирене", "Печени картофи с яйца и сирене, тест рецепта.", "Нарежете картофите и лука и ги задушете в олиото до омекване.", "Добавете сиренето и яйцата, подправете и печете до сгъстяване."),
            T("Potatoes with eggs and cheese", "Pan-baked potatoes with eggs and white cheese (test recipe).", "Slice the potatoes and onion and soften them in the oil.", "Add the cheese and eggs, season and cook until set."),
            T("Perunat, munat ja juusto", "Pannulla kypsytetyt perunat munien ja juuston kera (testiresepti).", "Viipaloi perunat ja sipuli ja pehmennä ne öljyssä.", "Lisää juusto ja munat, mausta ja kypsennä kunnes seos hyytyy.")),
        new("chicken-with-rice", Course.Main, "bulgarian", 45, 3, Easy, Vis,
            "chicken 400 g|rice 200 g|onion 1 pc|carrot 1 pc|water 500 ml|sunflower-oil 2 tbsp|paprika 1 tsp|salt - taste",
            T("Пиле с ориз", "Ориз, печен със зеленчуци и пилешко, тест рецепта.", "Запържете пилето, лука и морковите в олиото с червения пипер.", "Добавете ориза и водата и гответе под похлупак до омекване."),
            T("Chicken with rice", "Rice baked with vegetables and chicken (test recipe).", "Fry the chicken, onion and carrots in the oil with the paprika.", "Add the rice and water and cook covered until tender."),
            T("Kana ja riisi", "Kasvisten ja kanan kanssa kypsytetty riisi (testiresepti).", "Paista kana, sipuli ja porkkanat öljyssä paprikajauheen kanssa.", "Lisää riisi ja vesi ja kypsennä kannen alla kunnes riisi on pehmeää.")),
        new("stuffed-peppers", Course.Main, "bulgarian", 60, 4, Med, Vis,
            "pepper 4 pc|mince 300 g|rice 100 g|onion 1 pc|paprika 1 tsp|sunflower-oil 2 tbsp|salt - taste",
            T("Пълнени чушки", "Чушки с плънка от кайма и ориз, тест рецепта.", "Запържете лука с каймата, добавете ориза и червения пипер.", "Напълнете чушките, наредете ги в тава с малко вода и печете."),
            T("Stuffed peppers", "Peppers filled with mince and rice (test recipe).", "Fry the onion with the mince, then stir in the rice and paprika.", "Fill the peppers, set them in a tray with a little water and bake."),
            T("Täytetyt paprikat", "Jauhelihalla ja riisillä täytetyt paprikat (testiresepti).", "Paista sipuli jauhelihan kanssa ja lisää riisi ja paprikajauhe.", "Täytä paprikat, aseta vuokaan hieman vettä ja kypsennä uunissa."),
            GotvachSource, "https://recepti.gotvach.bg/r-900002"),
        new("sweet-pancakes", Course.Dessert, "bulgarian", 25, 4, Easy, Vis,
            "egg 2 pc|milk 300 ml|flour 150 g|sugar 2 tbsp|sunflower-oil 1 tbsp|salt 1 pinch|honey 2 tbsp ?",
            T("Сладки палачинки", "Тънки палачинки със захар или мед, тест рецепта.", "Разбийте яйцата с млякото, брашното, захарта и щипка сол до гладка смес.", "Пържете тънки палачинки в леко намазнен тиган."),
            T("Sweet pancakes", "Thin pancakes with sugar or honey (test recipe).", "Whisk the eggs with the milk, flour, sugar and a pinch of salt until smooth.", "Fry thin pancakes in a lightly oiled pan."),
            T("Makeat pannukakut", "Ohuet pannukakut sokerilla tai hunajalla (testiresepti).", "Vatkaa munat maidon, jauhojen, sokerin ja suolan kanssa sileäksi.", "Paista ohuet pannukakut kevyesti öljytyllä pannulla.")),
        new("baked-apples", Course.Dessert, "bulgarian", 35, 4, Easy, Vis,
            "apple 4 pc|walnut 50 g|honey 2 tbsp|cinnamon 1 tsp",
            T("Печени ябълки", "Ябълки с орехи и мед, тест рецепта.", "Издълбайте ябълките и ги напълнете с орехи, мед и канела.", "Печете във фурна, докато омекнат."),
            T("Baked apples", "Apples with walnuts and honey (test recipe).", "Core the apples and fill them with walnuts, honey and cinnamon.", "Bake in the oven until soft."),
            T("Uunissa paistetut omenat", "Omenat saksanpähkinöiden ja hunajan kera (testiresepti).", "Poista omenoiden siemenkodat ja täytä ne pähkinöillä, hunajalla ja kanelilla.", "Paista uunissa pehmeiksi."),
            GotvachSource, "https://recepti.gotvach.bg/r-900003"),
        new("baked-paprika-potatoes", Course.Side, "bulgarian", 45, 4, Easy, Vis,
            "potato 600 g|sunflower-oil 2 tbsp|paprika 1 tsp|salt - taste",
            T("Печени картофи с червен пипер", "Хрупкави картофи от фурната, тест рецепта.", "Нарежете картофите на парчета и ги овалете в олио, червен пипер и сол.", "Печете до златисто."),
            T("Paprika baked potatoes", "Crisp oven potatoes (test recipe).", "Cut the potatoes into wedges and toss them in oil, paprika and salt.", "Bake until golden."),
            T("Paprikaperunat uunissa", "Rapeat uuniperunat (testiresepti).", "Leikkaa perunat lohkoiksi ja kieritä öljyssä, paprikajauheessa ja suolassa.", "Paista kullanruskeiksi.")),

        // ---------------------------------------------------------------- Greek
        new("greek-salad", Course.Starter, "greek", 15, 2, Easy, Vis,
            "tomato 300 g|cucumber 200 g|onion 1 pc|olive 50 g|sirene 100 g|olive-oil 3 tbsp|salt - taste",
            T("Гръцка салата", "Салата със сирене и маслини, тест рецепта.", "Нарежете зеленчуците на едро и добавете маслините.", "Сложете сиренето отгоре и полейте със зехтин."),
            T("Greek salad", "Salad with white cheese and olives (test recipe).", "Cut the vegetables into chunks and add the olives.", "Place the cheese on top and drizzle with olive oil."),
            T("Kreikkalainen salaatti", "Salaatti juustolla ja oliiveilla (testiresepti).", "Pilko kasvikset isoiksi paloiksi ja lisää oliivit.", "Aseta juusto päälle ja valuta päälle oliiviöljyä.")),
        new("zucchini-fritters", Course.Starter, "greek", 25, 3, Easy, Vis,
            "zucchini 300 g|egg 1 pc|flour 50 g|sirene 100 g|sunflower-oil 2 tbsp|salt - taste|dill 1 bunch ?",
            T("Кюфтенца от тиквички", "Хрупкави кюфтенца със сирене, тест рецепта.", "Настържете тиквичките, изцедете ги и ги смесете с яйцето, брашното и сиренето.", "Пържете лъжици от сместа от двете страни."),
            T("Zucchini fritters", "Crisp fritters with cheese (test recipe).", "Grate the zucchini, squeeze it dry and mix with the egg, flour and cheese.", "Fry spoonfuls of the batter on both sides."),
            T("Kesäkurpitsapihvit", "Rapeat pihvit juuston kera (testiresepti).", "Raasta kesäkurpitsa, purista kuivaksi ja sekoita munan, jauhojen ja juuston kanssa.", "Paista lusikallisia taikinaa molemmin puolin.")),
        new("spinach-cheese-bake", Course.Main, "greek", 50, 4, Med, Vis,
            "spinach 400 g|sirene 200 g|egg 2 pc|onion 1 pc|olive-oil 2 tbsp|flour 100 g|salt - taste|black-pepper - taste",
            T("Запеканка със спанак и сирене", "Спанак със сирене на фурна, тест рецепта.", "Задушете лука и спанака в зехтина и ги смесете със сиренето и яйцата.", "Добавете брашното, подправете и печете до златисто."),
            T("Spinach and cheese bake", "Spinach and cheese baked in the oven (test recipe).", "Soften the onion and spinach in the olive oil and mix with the cheese and eggs.", "Stir in the flour, season and bake until golden."),
            T("Pinaatti-juustovuoka", "Uunissa kypsytetty pinaatti ja juusto (testiresepti).", "Pehmennä sipuli ja pinaatti oliiviöljyssä ja sekoita juuston ja munien kanssa.", "Lisää jauhot, mausta ja paista kullanruskeaksi.")),
        new("lemon-chicken", Course.Main, "greek", 55, 3, Easy, Vis,
            "chicken 500 g|lemon 1 pc|olive-oil 3 tbsp|garlic 2 clove|potato 400 g|salt - taste|black-pepper - taste",
            T("Пиле с лимон", "Печено пиле с картофи и лимон, тест рецепта.", "Маринайте пилето с лимонов сок, чесън и зехтин.", "Печете с картофите, докато всичко порозовее."),
            T("Lemon chicken", "Roast chicken with potatoes and lemon (test recipe).", "Marinate the chicken in lemon juice, garlic and olive oil.", "Roast with the potatoes until golden."),
            T("Sitruunakana", "Uunikana perunoiden ja sitruunan kera (testiresepti).", "Marinoi kana sitruunamehussa, valkosipulissa ja oliiviöljyssä.", "Paista perunoiden kanssa kullanruskeaksi.")),
        new("honey-yoghurt-walnuts", Course.Dessert, "greek", 5, 2, Easy, Vis,
            "yoghurt 400 g|honey 2 tbsp|walnut 50 g",
            T("Кисело мляко с мед и орехи", "Бърз десерт, тест рецепта.", "Разделете киселото мляко в купички.", "Полейте с мед и поръсете с натрошени орехи."),
            T("Yoghurt with honey and walnuts", "A quick dessert (test recipe).", "Divide the yoghurt between bowls.", "Drizzle with honey and sprinkle with crushed walnuts."),
            T("Jogurtti, hunaja ja saksanpähkinät", "Nopea jälkiruoka (testiresepti).", "Jaa jogurtti kulhoihin.", "Valuta päälle hunajaa ja ripottele murskattuja pähkinöitä.")),
        new("tzatziki", Course.Side, "greek", 10, 4, Easy, Vis,
            "yoghurt 300 g|cucumber 150 g|garlic 1 clove|olive-oil 1 tbsp|salt - taste|dill 1 bunch ?",
            T("Дзадзики", "Хладен дип от кисело мляко, тест рецепта.", "Настържете краставицата и я изцедете.", "Смесете с киселото мляко, чесъна, зехтина и солта."),
            T("Tzatziki", "A cool yoghurt dip (test recipe).", "Grate the cucumber and squeeze out the liquid.", "Mix with the yoghurt, garlic, olive oil and salt."),
            T("Tzatziki", "Viilentävä jogurttikastike (testiresepti).", "Raasta kurkku ja purista nesteet pois.", "Sekoita jogurtin, valkosipulin, oliiviöljyn ja suolan kanssa.")),

        // ---------------------------------------------------------------- Italian
        new("caprese", Course.Starter, "italian", 10, 2, Easy, Vis,
            "tomato 300 g|mozzarella 150 g|basil 5 sprig|olive-oil 2 tbsp|salt - taste|black-pepper - taste",
            T("Капрезе", "Домати с моцарела и босилек, тест рецепта.", "Нарежете доматите и моцарелата на кръгчета.", "Наредете ги с босилека и полейте със зехтин."),
            T("Caprese", "Tomatoes with mozzarella and basil (test recipe).", "Slice the tomatoes and mozzarella into rounds.", "Layer them with basil and drizzle with olive oil."),
            T("Caprese", "Tomaattia, mozzarellaa ja basilikaa (testiresepti).", "Viipaloi tomaatit ja mozzarella kiekoiksi.", "Asettele kerroksittain basilikan kanssa ja valuta päälle oliiviöljyä.")),
        new("bruschetta", Course.Starter, "italian", 15, 4, Easy, Vis,
            "bread 4 slice|tomato 250 g|garlic 1 clove|basil 3 sprig|olive-oil 2 tbsp|salt - taste",
            T("Брускета", "Препечен хляб с домати, тест рецепта.", "Препечете филиите и ги натрийте с чесън.", "Покрийте с нарязани домати, босилек и зехтин."),
            T("Bruschetta", "Toasted bread with tomatoes (test recipe).", "Toast the bread slices and rub them with garlic.", "Top with chopped tomatoes, basil and olive oil."),
            T("Bruschetta", "Paahdettua leipää tomaateilla (testiresepti).", "Paahda leipäviipaleet ja hiero ne valkosipulilla.", "Lisää päälle pilkotut tomaatit, basilika ja oliiviöljy.")),
        new("vegetable-soup", Course.Starter, "italian", 35, 4, Easy, Vis,
            "carrot 1 pc|potato 200 g|zucchini 200 g|tomato 200 g|onion 1 pc|olive-oil 2 tbsp|water 1 l|salt - taste|spaghetti 50 g ?",
            T("Зеленчукова супа", "Лека супа от сезонни зеленчуци, тест рецепта.", "Запържете лука и добавете нарязаните зеленчуци.", "Залейте с водата и варете, докато омекнат."),
            T("Vegetable soup", "A light soup of seasonal vegetables (test recipe).", "Soften the onion and add the chopped vegetables.", "Add the water and simmer until tender."),
            T("Kasviskeitto", "Kevyt keitto kauden kasviksista (testiresepti).", "Pehmennä sipuli ja lisää pilkotut kasvikset.", "Lisää vesi ja hauduta kunnes kasvikset ovat pehmeitä.")),
        new("spaghetti-tomato", Course.Main, "italian", 25, 2, Easy, Vis,
            "spaghetti 250 g|tomato 400 g|garlic 2 clove|olive-oil 3 tbsp|salt - taste|basil 3 sprig ?|parmesan 50 g ?",
            T("Спагети с доматен сос", "Класически сос от пресни домати, тест рецепта.", "Сварете спагетите. Задушете чесъна и доматите в зехтина.", "Смесете със спагетите и поднесете."),
            T("Spaghetti with tomato sauce", "A classic fresh tomato sauce (test recipe).", "Boil the spaghetti. Simmer the garlic and tomatoes in the olive oil.", "Toss with the spaghetti and serve."),
            T("Spagetti tomaattikastikkeella", "Klassinen tuore tomaattikastike (testiresepti).", "Keitä spagetti. Hauduta valkosipuli ja tomaatit oliiviöljyssä.", "Sekoita spagettiin ja tarjoile.")),
        new("spaghetti-egg-parmesan", Course.Main, "italian", 20, 2, Med, Vis,
            "spaghetti 250 g|egg 3 pc|parmesan 50 g|black-pepper - taste|salt - taste",
            T("Спагети с яйце и пармезан", "Кремообразни спагети без сметана, тест рецепта.", "Сварете спагетите и разбийте яйцата с пармезана.", "Смесете от огъня с горещите спагети и черния пипер."),
            T("Spaghetti with egg and parmesan", "Creamy spaghetti without cream (test recipe).", "Boil the spaghetti and whisk the eggs with the parmesan.", "Toss off the heat with the hot spaghetti and black pepper."),
            T("Spagetti, muna ja parmesaani", "Kermainen spagetti ilman kermaa (testiresepti).", "Keitä spagetti ja vatkaa munat parmesaanin kanssa.", "Sekoita liedeltä pois otettuun kuumaan spagettiin ja mustapippuriin.")),
        new("roasted-vegetables", Course.Side, "italian", 40, 3, Easy, Vis,
            "zucchini 300 g|pepper 2 pc|tomato 200 g|olive-oil 3 tbsp|garlic 2 clove|salt - taste",
            T("Печени зеленчуци", "Зеленчуци от фурната, тест рецепта.", "Нарежете зеленчуците и ги разбъркайте със зехтина и чесъна.", "Печете, докато се зачервят."),
            T("Roasted vegetables", "Oven vegetables (test recipe).", "Cut the vegetables and toss them with olive oil and garlic.", "Roast until lightly browned."),
            T("Uunikasvikset", "Uunissa kypsytetyt kasvikset (testiresepti).", "Pilko kasvikset ja sekoita oliiviöljyn ja valkosipulin kanssa.", "Paista kunnes kasvikset saavat väriä.")),
        new("mushroom-risotto", Course.Main, "italian", 40, 3, Med, SeedReview.Draft,
            "rice 250 g|mushroom 250 g|onion 1 pc|butter 50 g|parmesan 50 g|water 800 ml|salt - taste",
            T("Ризото с гъби", "Ризото с гъби и пармезан, тест рецепта.", "Запържете лука и гъбите в маслото, добавете ориза.", "Доливайте топла вода по малко и разбърквайте, накрая добавете пармезана."),
            T("Mushroom risotto", "Risotto with mushrooms and parmesan (test recipe).", "Fry the onion and mushrooms in the butter, then add the rice.", "Add hot water a little at a time, stirring, and finish with the parmesan."),
            T("Sienirisotto", "Risotto sienillä ja parmesaanilla (testiresepti).", "Paista sipuli ja sienet voissa ja lisää riisi.", "Lisää kuumaa vettä vähän kerrallaan sekoittaen ja viimeistele parmesaanilla.")),
        new("chicken-mozzarella-tomato", Course.Main, "italian", 45, 3, Easy, SeedReview.Draft,
            "chicken 400 g|tomato 300 g|mozzarella 150 g|olive-oil 2 tbsp|salt - taste",
            T("Пиле с моцарела и домати", "Печено пиле под сирене, тест рецепта.", "Запечете пилето с доматите в зехтина.", "Покрийте с моцарела и печете до разтопяване."),
            T("Chicken with mozzarella and tomato", "Baked chicken under melted cheese (test recipe).", "Bake the chicken with the tomatoes in olive oil.", "Top with mozzarella and bake until melted."),
            T("Kana, mozzarella ja tomaatti", "Uunikana sulatetun juuston alla (testiresepti).", "Paista kana tomaattien kanssa oliiviöljyssä.", "Lisää päälle mozzarella ja paista kunnes se sulaa.")),
        new("lemon-cake", Course.Dessert, "italian", 55, 8, Med, SeedReview.Draft,
            "egg 3 pc|sugar 150 g|flour 200 g|butter 100 g|lemon 1 pc|milk 100 ml",
            T("Лимонов кекс", "Лек кекс с лимонова коричка, тест рецепта.", "Разбийте яйцата със захарта и маслото, добавете лимоновата кора и млякото.", "Прибавете брашното и печете до златисто."),
            T("Lemon cake", "A light cake with lemon zest (test recipe).", "Beat the eggs with the sugar and butter, then add lemon zest and milk.", "Fold in the flour and bake until golden."),
            T("Sitruunakakku", "Kevyt kakku sitruunankuorella (testiresepti).", "Vatkaa munat sokerin ja voin kanssa ja lisää sitruunankuori ja maito.", "Sekoita joukkoon jauhot ja paista kullanruskeaksi.")),

        // ---------------------------------------------------------------- Finnish
        new("salmon-soup", Course.Main, "finnish", 35, 4, Easy, Vis,
            "salmon 300 g|potato 400 g|carrot 1 pc|onion 1 pc|butter 50 g|milk 300 ml|dill 1 bunch|water 600 ml|salt - taste|black-pepper - taste",
            T("Супа от сьомга", "Кремообразна рибена супа, тест рецепта.", "Сварете картофите, морковите и лука във водата.", "Добавете сьомгата, млякото и копъра и сварете за няколко минути."),
            T("Salmon soup", "A creamy fish soup (test recipe).", "Boil the potatoes, carrot and onion in the water.", "Add the salmon, milk and dill and simmer for a few minutes."),
            T("Lohikeitto", "Kermainen kalakeitto (testiresepti).", "Keitä perunat, porkkana ja sipuli vedessä.", "Lisää lohi, maito ja tilli ja hauduta muutama minuutti.")),
        new("oven-pancake", Course.Dessert, "finnish", 45, 6, Easy, Vis,
            "egg 3 pc|milk 500 ml|flour 150 g|sugar 2 tbsp|butter 50 g|salt 1 pinch",
            T("Фурнена палачинка", "Голяма палачинка от фурната, тест рецепта.", "Разбийте яйцата с млякото, брашното, захарта и солта.", "Излейте в тава с разтопено масло и печете."),
            T("Oven pancake", "A large pancake from the oven (test recipe).", "Whisk the eggs with the milk, flour, sugar and salt.", "Pour into a tray with melted butter and bake."),
            T("Uunipannukakku", "Iso pannukakku uunista (testiresepti).", "Vatkaa munat maidon, jauhojen, sokerin ja suolan kanssa.", "Kaada voideltuun vuokaan sulatetun voin kanssa ja paista.")),
        new("apple-porridge", Course.Dessert, "finnish", 15, 2, Easy, Vis,
            "oats 100 g|milk 400 ml|apple 1 pc|cinnamon 1 tsp|honey 1 tbsp ?|salt 1 pinch",
            T("Овесена каша с ябълка", "Топла каша с канела, тест рецепта.", "Сварете овесените ядки в млякото със щипка сол.", "Добавете настърганата ябълка и канелата."),
            T("Apple porridge", "Warm porridge with cinnamon (test recipe).", "Cook the oats in the milk with a pinch of salt.", "Stir in the grated apple and cinnamon."),
            T("Omenapuuro", "Lämmin puuro kanelilla (testiresepti).", "Keitä kaurahiutaleet maidossa ja suolassa.", "Lisää raastettu omena ja kaneli.")),
        new("buttered-potatoes", Course.Side, "finnish", 25, 4, Easy, Vis,
            "potato 600 g|butter 50 g|dill 1 bunch|salt - taste",
            T("Картофи с масло и копър", "Малки картофи с масло, тест рецепта.", "Сварете картофите в подсолена вода.", "Разбъркайте ги с маслото и копъра."),
            T("Buttered potatoes with dill", "Boiled potatoes with butter (test recipe).", "Boil the potatoes in salted water.", "Toss them with the butter and dill."),
            T("Voiperunat ja tilli", "Keitetyt perunat voilla (testiresepti).", "Keitä perunat suolalla maustetussa vedessä.", "Sekoita voin ja tillin kanssa.")),
        new("egg-butter-toast", Course.Starter, "finnish", 15, 2, Easy, SeedReview.FiOnly,
            "egg 4 pc|butter 50 g|bread 4 slice|salt - taste|dill 1 bunch ?",
            T("Тост с яйце и масло", "Варени яйца с масло върху хляб, тест рецепта.", "Сварете и накълцайте яйцата.", "Смесете с маслото и намажете върху хляба."),
            T("Egg butter toast", "Boiled eggs and butter on bread (test recipe).", "Boil and chop the eggs.", "Mix with the butter and spread on the bread."),
            T("Munavoileipä", "Keitettyä munaa ja voita leivällä (testiresepti).", "Keitä ja hienonna munat.", "Sekoita voin kanssa ja levitä leivälle.")),
        new("carrot-casserole", Course.Side, "finnish", 60, 4, Med, SeedReview.Draft,
            "carrot 500 g|rice 100 g|milk 400 ml|butter 50 g|egg 1 pc|salt - taste",
            T("Запеканка с моркови", "Сладка запеканка с ориз, тест рецепта.", "Сварете оризовата каша в млякото и добавете настърганите моркови.", "Смесете с яйцето и маслото и печете."),
            T("Carrot casserole", "A sweet casserole with rice (test recipe).", "Cook the rice in the milk and add the grated carrots.", "Mix with the egg and butter and bake."),
            T("Porkkanalaatikko", "Makea laatikko riisillä (testiresepti).", "Keitä riisi maidossa ja lisää raastetut porkkanat.", "Sekoita munan ja voin kanssa ja paista.")),
        new("meatballs", Course.Main, "finnish", 40, 4, Easy, SeedReview.Draft,
            "mince 400 g|onion 1 pc|egg 1 pc|milk 100 ml|oats 50 g|butter 50 g|salt - taste|black-pepper - taste",
            T("Кюфтета", "Нежни кюфтета с овесени ядки, тест рецепта.", "Накиснете овесените ядки в млякото и ги смесете с каймата, лука и яйцето.", "Оформете топчета и ги запържете в маслото."),
            T("Meatballs", "Tender meatballs with oats (test recipe).", "Soak the oats in the milk and mix with the mince, onion and egg.", "Shape into balls and fry in the butter."),
            T("Lihapullat", "Mehevät lihapullat kaurahiutaleilla (testiresepti).", "Liota kaurahiutaleet maidossa ja sekoita jauhelihan, sipulin ja munan kanssa.", "Pyöritä pullat ja paista voissa.")),
        new("cucumber-dill-salad", Course.Starter, "finnish", 10, 3, Easy, Vis,
            "cucumber 300 g|dill 1 bunch|sugar 1 tsp|water 100 ml|salt - taste|onion 1 pc ?",
            T("Салата от краставици с копър", "Мариновани краставици, тест рецепта.", "Нарежете краставиците на тънко.", "Залейте със захар, сол, вода и копър и оставете да поомекнат."),
            T("Cucumber and dill salad", "Lightly pickled cucumbers (test recipe).", "Slice the cucumbers thinly.", "Cover with sugar, salt, water and dill and let soften."),
            T("Kurkkusalaatti ja tilli", "Kevyesti marinoitu kurkku (testiresepti).", "Viipaloi kurkut ohuiksi.", "Lisää sokeri, suola, vesi ja tilli ja anna vetäytyä.")),

        // ---------------------------------------------------------------- French
        new("herb-omelette", Course.Starter, "french", 10, 2, Easy, Vis,
            "egg 4 pc|butter 50 g|parsley 1 bunch|salt - taste|black-pepper - taste",
            T("Омлет с билки", "Нежен омлет с магданоз, тест рецепта.", "Разбийте яйцата с магданоза, солта и черния пипер.", "Изпържете на умерен огън в маслото."),
            T("Herb omelette", "A soft omelette with parsley (test recipe).", "Beat the eggs with the parsley, salt and black pepper.", "Cook gently in the butter."),
            T("Yrttiomletti", "Pehmeä omletti persiljalla (testiresepti).", "Vatkaa munat persiljan, suolan ja mustapippurin kanssa.", "Paista miedolla lämmöllä voissa.")),
        new("onion-soup", Course.Starter, "french", 50, 4, Med, Vis,
            "onion 4 pc|butter 50 g|bread 4 slice|parmesan 50 g|water 1 l|flour 20 g|salt - taste|black-pepper - taste",
            T("Френска лучена супа", "Карамелизиран лук със сирене, тест рецепта.", "Карамелизирайте лука в маслото, поръсете с брашно и залейте с водата.", "Сервирайте с препечен хляб и пармезан."),
            T("French onion soup", "Caramelised onions with cheese (test recipe).", "Caramelise the onions in the butter, sprinkle with flour and add the water.", "Serve with toasted bread and parmesan."),
            T("Ranskalainen sipulikeitto", "Karamellisoitua sipulia juuston kera (testiresepti).", "Karamellisoi sipulit voissa, ripottele jauhot ja lisää vesi.", "Tarjoile paahdetun leivän ja parmesaanin kanssa.")),
        new("ratatouille", Course.Main, "french", 50, 4, Easy, Vis,
            "zucchini 300 g|tomato 300 g|pepper 2 pc|onion 1 pc|garlic 2 clove|olive-oil 3 tbsp|salt - taste|basil 3 sprig ?",
            T("Рататуй", "Тушени провансалски зеленчуци, тест рецепта.", "Запържете лука и чесъна и добавете нарязаните зеленчуци.", "Гответе на слаб огън, докато омекнат."),
            T("Ratatouille", "Stewed Provencal vegetables (test recipe).", "Soften the onion and garlic and add the chopped vegetables.", "Cook on low heat until tender."),
            T("Ratatouille", "Haudutettuja provencelaisia kasviksia (testiresepti).", "Pehmennä sipuli ja valkosipuli ja lisää pilkotut kasvikset.", "Kypsennä miedolla lämmöllä pehmeäksi.")),
        new("chicken-cream-mushrooms", Course.Main, "french", 35, 3, Easy, SeedReview.Draft,
            "chicken 400 g|mushroom 200 g|creme-fraiche 150 g|onion 1 pc|butter 50 g|salt - taste|black-pepper - taste",
            T("Пиле с гъби и крем", "Пиле в кремообразен сос, тест рецепта.", "Запържете пилето, лука и гъбите в маслото.", "Добавете крем фреша и оставете да поври."),
            T("Chicken with mushrooms and cream", "Chicken in a creamy sauce (test recipe).", "Fry the chicken, onion and mushrooms in the butter.", "Add the creme fraiche and simmer."),
            T("Kana-sienikastike", "Kana kermaisessa kastikkeessa (testiresepti).", "Paista kana, sipuli ja sienet voissa.", "Lisää ranskankerma ja hauduta.")),
        new("crepes", Course.Dessert, "french", 25, 4, Easy, Vis,
            "egg 2 pc|milk 300 ml|flour 150 g|butter 50 g|sugar 1 tbsp|salt 1 pinch",
            T("Креп", "Тънки френски палачинки, тест рецепта.", "Разбийте яйцата с млякото, брашното и разтопеното масло.", "Пържете тънки крепове и поръсете със захар."),
            T("Crepes", "Thin French pancakes (test recipe).", "Whisk the eggs with the milk, flour and melted butter.", "Fry thin crepes and sprinkle with sugar."),
            T("Ohukaiset", "Ohuet ranskalaiset letut (testiresepti).", "Vatkaa munat maidon, jauhojen ja sulatetun voin kanssa.", "Paista ohuet letut ja ripottele päälle sokeria.")),
        new("apple-clafoutis", Course.Dessert, "french", 50, 6, Med, SeedReview.Draft,
            "apple 3 pc|egg 3 pc|milk 250 ml|flour 100 g|sugar 100 g|butter 50 g",
            T("Клафути с ябълки", "Френски десерт с ябълки, тест рецепта.", "Наредете ябълките в намазнена форма.", "Залейте със смес от яйца, мляко, брашно и захар и печете."),
            T("Apple clafoutis", "A French apple dessert (test recipe).", "Arrange the apples in a buttered dish.", "Pour over a batter of eggs, milk, flour and sugar and bake."),
            T("Omenaclafoutis", "Ranskalainen omenajälkiruoka (testiresepti).", "Asettele omenat voideltuun vuokaan.", "Kaada päälle muna-maito-jauho-sokeritaikina ja paista.")),
        new("potato-gratin", Course.Side, "french", 60, 4, Med, SeedReview.EnOnly,
            "potato 700 g|creme-fraiche 200 g|garlic 1 clove|parmesan 50 g|butter 50 g|salt - taste|black-pepper - taste",
            T("Картофен гратен", "Картофи на фурна със сметана, тест рецепта.", "Нарежете картофите на тънки кръгчета и ги наредете в намазнена форма.", "Залейте с крем фреш и чесън, поръсете с пармезан и печете."),
            T("Potato gratin", "Potatoes baked in cream (test recipe).", "Slice the potatoes thinly and layer them in a buttered dish.", "Pour over creme fraiche and garlic, top with parmesan and bake."),
            T("Perunagratiini", "Kermassa kypsytetyt perunat (testiresepti).", "Viipaloi perunat ohuiksi ja asettele voideltuun vuokaan.", "Kaada päälle ranskankerma ja valkosipuli, ripottele parmesaani ja paista.")),
        new("lemon-salmon", Course.Main, "french", 25, 2, Easy, SeedReview.EnOnly,
            "salmon 400 g|lemon 1 pc|butter 50 g|parsley 1 bunch|salt - taste",
            T("Сьомга с лимон", "Сьомга на тиган с лимоново масло, тест рецепта.", "Изпържете сьомгата в маслото от двете страни.", "Полейте с лимонов сок и поръсете с магданоз."),
            T("Lemon salmon", "Pan-fried salmon with lemon butter (test recipe).", "Fry the salmon in the butter on both sides.", "Squeeze over lemon juice and sprinkle with parsley."),
            T("Sitruunalohi", "Pannulla paistettu lohi sitruunavoilla (testiresepti).", "Paista lohta voissa molemmin puolin.", "Purista päälle sitruunamehua ja ripottele persiljaa.")),
    ];
}

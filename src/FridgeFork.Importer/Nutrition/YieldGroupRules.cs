using System.Text.RegularExpressions;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Importer.Nutrition;

/// <summary>What the yield-group rules see of one product.</summary>
internal sealed record YieldGroupRuleInput(
    string? BgName,
    string? EnName,
    ProductCategory Category,
    string? FoodName = null,
    decimal? DefaultAmountGrams = null,
    decimal? PortionGramsPerServing = null);

/// <summary>The group (null = the rules cannot place the product) and the name of the rule that decided.</summary>
internal sealed record YieldRuleResult(YieldGroup? Group, string Rule);

/// <summary>
/// The deterministic product yield groups (final-weight plan section 2.6): name keywords (Bulgarian and English), the product category,
/// the meat signals set for the per-serving portions, and the matched food's name as a last resort. Pure.
/// </summary>
internal static class YieldGroupRules
{
    /// <summary>The default amount (g) the processed and cured meats carry.</summary>
    public const decimal ProcessedMeatDefaultGrams = 80m;

    private static readonly decimal[] FreshMeatPortions = [175m, 180m, 200m];

    // Stock concentrates are not liquids.
    private static readonly Regex StockWord = Rx(@"бульон|отвара|\bbroth\b|\bstock\b|\bbouillon\b");
    private static readonly Regex Concentrate = Rx(@"кубче|кубчета|на прах|на гранули|концентрат|паста|\bcubes?\b|powder|granules|concentrate|\bbase\b|\bpaste\b");

    // Processed or ready products: never lose or take up water in the estimate. Checked before everything that shares a word with them.
    private static readonly Regex Processed = Rx(
        @"\bсос\b|сосове|\bпюре|\bоцет|\bолио\b|зехтин|\bмасло\b|\bмас\b|мазнина|\bлой\b|брашно|нишесте|грис|захар(?!(ен|на) (грах|царевица))|сироп|на прах|прах за|екстракт|есенция|консерв|туршия|кисел[аио]?\b|кисели|маринован|\bсок\b|\bкора\b|корички|чипс|крема?\b|сладко\b|конфитюр|мармалад|\bжеле\b|семе|семена|подправк|панировка|галета|хляб|питка|багета|бисквит|бишкот|тесто|точени кори|кори за (баница|баклава|щрудел)|сладолед|локум|шоколад|какао|ванил|кафе\b|\bчай\b|\bмед\b|меласа|мляко|сметана|сирене|кашкавал|моцарела|извара|маскарпоне|майонеза|горчица(?! лист)|кетчуп|лютеница|розова вода|цветна вода|кокосова вода|\bмая\b|\bсол\b|(?<!(зелен |пресен |лют |тайландски |печен ))пипер(?!к)|паприка|карамфил|канела|кимион|куркума|къри\b|бахар|анасон|шафран|чили на" +
        @"|\bsauce\b|puree|purée|vinegar|\boil\b|\bbutter\b(?! lettuce)|\bghee\b|\blard\b|shortening|margarine|\bsuet\b|\bfat\b|\bflour\b|starch|semolina|cornmeal|polenta|\bsugar\b(?!\s*snap)|syrup|molasses|\bnectar\b|powder|extract|essence|canned|tinned|pickled|sauerkraut|\bjuice\b|\bzest\b|\bpeel\b|chips|crisps|\bjam\b|jelly|preserves?\b|\bseeds?\b|seasoning|\bspices?\b|breadcrumbs|\bpanko\b|\bbread\b|baguette|\bpita\b|tortilla|biscuit|cookie|biscotti|\bcake\b|\bdough\b|pastry|\bfilo\b|phyllo|ice cream|turkish delight|chocolate|cocoa|vanilla|coffee|espresso|\btea\b|\bhoney\b|\bmilk\b|buttermilk|\bcream\b|cheese|yog[h]?urt|mozzarella|parmesan|ricotta|mascarpone|cr[eè]me|mayonnaise|mustard(?! greens?)|ketchup|rose water|coconut water|flower water|blossom water|\byeast\b|\bsalt\b(?!\s*pork)|black pepper|white pepper|cayenne|peppercorn|paprika|pepper flakes|ground pepper|lemon pepper|cinnamon|cumin|turmeric|curry|allspice|\banise\b|saffron|nutmeg|\bcloves?\b" +
        @"|\bwrappers?\b|опаковка за|кормичка|replacer|substitute|заместител|egg wash|замазка|caviar|\broe\b(?! meat| deer)|хайвер|gnocchi|ньоки|\bfries\b|tater tots|hash browns?|noisettes|замразени картофки|пържени картофи|potato rolls?\b|\bbran\b|трици|cereal|cracker|зърнени|закуски|\bstarter\b|закваска|квас|trahana|трахана|spread\b|намазка|ferment|ферментирал|liqueur|ликьор|compote|компот|limoncello|лимонтузу|campari|\bcider\b|сайдер|juniper|хвойн|grape leaves|лозови листа|lime lea|кафир|\bsalsa\b|салца|concentrate|концентрат|kimchi|кимчи|brandy|bitters|vodka|\bgin\b|whisk(e)?y|\brum\b|applejack|cura[cç]ao|бренди|ликьор|водка|уиски|sorbet|сорбе|gelato|pudding(?!.*black)|topping|gelatin|dressing|vinaigrette|aioli|дресинг|винегрет|glaze|relish|chutney|pesto|песто|skewers?|шишчета|roasting|roaster|peeler|basket|decorat|украса|chil[ei] (red )?flakes?|red chil[ei] flakes?|chili crisp|chipotle|чипотле|adobo|crushed tomato|peeled tomato|stewed tomato|fire-roasted|diced tomatoes (with|and)|corn flakes|grits|candy corn|taco shell|\broll\b|muesli|мюсли|\bink\b|\bsoup\b|\bсупа\b|granul|russian salad|руска салата|zabaglione|fruit leather|soda\b|elixir");

    // Meals cooked into porridge (cornmeal, polenta, semolina, grits). Wheat flour and starch are not meals.
    private static readonly Regex MealWords = Rx(@"\bгрис\b|качамак|kachamak|царевичен грис|царевично брашно|царевичен шрот|\bполента\b|\bsemolina\b|\bcorn ?meal\b|maize meal|\bpolenta\b|\bgrits\b");

    // Ready, cooked, canned or made-up products that only name a meal. The ready and cooked words mirror the Cooked pattern below.
    private static readonly Regex NotMeal = Rx(@"\bcooked\b|pre-?cooked|\bprepared\b|\bready\b|готов|готвен|сварен|\bварен|консерв|canned|tinned|\bboiled\b|bread|хляб|pasta|паста|макарон|спагети|noodle|gnocchi|ньоки|pudding|пудинг|halva|халва|\bcake\b|muffin|cracker|chips|чипс|tortilla|\bmix\b|\btube\b|\bsauce\b|\bсос\b|\bmasa\b|фиде|vermicelli");

    private static readonly Regex Paste = Rx(@"доматена паста|паста от|(къри|мисо|тахан|бадемова|фъстъчена|шоколадова|захарна|чили|харис|маслинова|боб[еа]на|сусамова|аншоа) паста|\bpaste\b");
    private static readonly Regex Dried = Rx(@"сушен|изсушен|\bсух(и|а)?\b|стафид|\bdried\b|\bdry\b|sun-dried|raisin");
    private static readonly Regex Cooked = Rx(@"сварен|варен[аи]?\b|консерв|готв?ен|\bcooked\b|canned|tinned|\bboiled\b|refried|\bbaked beans\b");

    private static readonly Regex Liquid = Rx(
        @"\bвода\b|бульон|отвара|\bвино\b|\bвина\b|\bбира\b|шампанско|просеко|стаут|\bшери\b|мирин|\bсаке\b|вермут|марсала|портвайн|\bлед\b|кубче лед" +
        @"|\bwater\b|\bbroth\b|\bstock\b|\bbouillon\b|\bwine\b|\bbeer\b|\bale\b|champagne|prosecco|\bstout\b|\blager\b|madeira|chardonnay|merlot|cabernet|riesling|pinot|sherry|\bmirin\b|\bsake\b|vermouth|marsala|\bice\b|ice cube");

    private static readonly Regex EggNoodles = Rx(@"юфка|яйчн[аи] (паста|нудли|кори|спагети|макарони|талиатели)|egg noodle|egg pasta|egg tagliatelle|egg fettuccine");
    private static readonly Regex PastaWords = Rx(@"макарон|(?<!тиква )спагети|\bпаста\b|фиде|лазаня|талиатели|феттучини|фетучини|лингуини|\bпене\b|фузили|ригатони|орзо|нудли|\bкритараки|spaghetti(?! squash)|macaroni|\bpasta\b|noodle|penne|fusilli|lasagn[ae]|linguine|fettu[c]?cine|tagliatelle|rigatoni|farfalle|\borzo\b|vermicelli|pappardelle|bucatini|\budon\b|\bsoba\b|\bramen\b");
    private static readonly Regex RiceWords = Rx(@"\bориз\b|ориз арборио|\brice\b(?!\s*(paper|vermicelli|noodle))|\barborio\b|\bbasmati\b");
    private static readonly Regex RiceNoodles = Rx(@"оризови (спагети|нудли|макарони|фиде)|rice (noodle|vermicelli)|bean (thread )?noodles?|нудли от боб");
    private static readonly Regex GreenBeans = Rx(@"зелен (боб|фасул)|стручков|green beans?|string beans?|french beans?|snap beans?|runner beans?|haricots? verts?|bean sprouts?|бобови кълнове|wax beans?|long beans?|sea beans?|edamame|едамаме|восъчен боб|дълги боб");
    private static readonly Regex BeanWords = Rx(@"\bбоб\b|фасул|нахут|\bbeans?\b|chickpeas?|garbanzo");
    private static readonly Regex LentilWords = Rx(@"леща|lentil");
    private static readonly Regex DryPeaWords = Rx(@"сух грах|грах лющен|лющен грах|split peas?|dried peas?|dry peas?");
    private static readonly Regex BarleyWords = Rx(@"ечемик|\bbarley\b");
    private static readonly Regex BuckwheatWords = Rx(@"елда|buckwheat|\bkasha\b");
    private static readonly Regex MilletWords = Rx(@"\bпросо\b|millet");
    private static readonly Regex QuinoaWords = Rx(@"киноа|quinoa");
    private static readonly Regex OatWords = Rx(@"овесен|\boats?\b|oatmeal|oat flakes|rolled oats");
    private static readonly Regex WheatWords = Rx(@"булгур|ку[с]?-?кус|\bжито\b|пшеница|bulgur|cous ?cous|wheat ?berr|\bfarro\b|\bspelt\b|freekeh");

    private static readonly Regex EggWords = Rx(@"\bяйц[ае]\b|жълтъ|белтъ|\beggs?\b|egg yolks?|egg whites?");

    private static readonly Regex Mushroom = Rx(@"гъб[аи]\b|\bгъби\b|печурк|манатарк|кладниц|mushroom|shiitake|porcini|chanterelle|portobello|cremini|champignon");
    private static readonly Regex FishSauceLike = Rx(@"рибен сос|fish sauce|oyster sauce");
    private static readonly Regex FishWords = Rx(
        @"\bриб[аи]\b|рибн|сьомга|пъстърва|шаран|скумрия|\bцаца\b|треска|ципура|лаврак|риба тон|\bтон\b|скарид|\bмид[аи]\b|калмар|сепия|октопод|\bрак(ов|а|ообразни)?\b|раци|омар|морски дарове|аншоа|хамсия|\bсом\b|щука|херинга|сардин|паламуд|попче|сафрид|костур" +
        @"|\bfish\b|\bbass\b|salmon|trout|\bcarp\b|mackerel|\bcod\b|\btuna\b|sea ?bass|\bbream\b|shrimps?|prawns?|mussels?|\bclams?\b|squid|calamari|octopus|\bcrab|lobster|scallops?|oysters?|anchov|halibut|tilapia|snapper|swordfish|sardine|herring|seafood|haddock|\bsole\b|monkfish|mahi|pollock|\bhake\b|catfish|pangasius|пангасиус|cockle|fluke|\bskate\b|barramundi|lingcod|cuttlefish|corvina|\bsmelts?\b|boquer|mentaiko|dorade|branzin|\bpike\b|grouper|\bconch\b|tarama|flounder|branzino|crayfish|crawfish|surimi");

    private static readonly Regex Minced = Rx(@"кайма|мляно месо|кюфт|кебапч|\bminced?\b|meatballs?|kebapche|ground (beef|pork|turkey|chicken|lamb|veal|meat|venison|chuck|sirloin|round|bison)|hamburger|burger pat");
    private static readonly Regex ProcessedMeatWords = Rx(
        @"наденица|луканка|суджук|салам|шунка|бекон|кренвирш|пастърма|филе елена|колбас|карначе|прошуто|панчета|чоризо|сланина|пушен|деликатес|мортадела|дебърцини" +
        @"|sausage|salami|bacon|\bham\b|prosciutto|pancetta|chorizo|wiener|frankfurter|hot ?dogs?|pastrami|pepperoni|mortadella|guanciale|\bspeck\b|jerky|\bdeli\b|bresaola|coppa|capicola|soppressata|bratwurst|kielbasa|bologna|corned|salt pork|fatback|smoked (pork|neck|turkey|chicken|duck|beef|meat)|cured meat|lukanka|sujuk|pastirma|capocollo|salumi|morcilla|charcuterie|terrine");
    private static readonly Regex Offal = Rx(@"дроб|дробч|бъбре|\bезик|\bсърц|шкембе|чревц|дреболи|воденичк|мозък|giblets|\blivers?\b|kidneys?|\btongue\b|\bhearts?\b|tripe|gizzards?|sweetbread|\boffal\b|\bbrains?\b");
    private static readonly Regex NotOffal = Rx(@"артишок|палм|марул|artichoke|\bpalm\b|romaine|lettuce|celery");
    private static readonly Regex Poultry = Rx(@"пиле|пилеш|кокош|петел|пуйк|пуеш|патиц|патеш|гъск|гъш|пъдпъдъ|фазан|chicken|turkey|\bduck|goose|\bhens?\b|poultry|quail|pheasant|poussin|rooster|capon");
    private static readonly Regex RedMeat = Rx(
        @"свинск|свине|телеш|говежд|агнеш|агне\b|ярешк|яре\b|овнешк|овче месо|еленск|сърнешк|глиган|заеш|заек|прасе|\bмесо\b|джолан|\bврат\b|плешка|\bбут\b|ребра|ребърца|котлет|пържол|бонфиле|шол" +
        @"|\bpork\b|\bbeef\b|\bveal\b|\blamb\b|mutton|\bgoat\b|venison|\bboar\b|rabbit|\bsteaks?\b|\bribs?\b|\bchops?\b|brisket|sirloin|tenderloin|\bshanks?\b|mignon|tri-tip|strip (roast|steak)|oxtail|\bmeat\b|\bbison\b|\bpig\b");

    private static readonly Regex Potato = Rx(@"картоф|батат|potato|\byams?\b");
    private static readonly Regex FruitVegetable = Rx(@"домат|чушк|чушле|пиперк|камби|капия|патладжан|тиквич|\bтикв[аи]\b|краставиц|\bбамя|халапеньо|tomato|bell pepper|sweet pepper|(green|red|yellow|orange|roasted|hot|chil[il]|poblano|serrano|jalape[nñ]o|thai) (pepper|chil[ei])|jalape[nñ]o|poblano|serrano|^\s*chil[ei]e?s?\s*$|capsicum|pimient|eggplant|aubergine|zucchini|courgette|squash|pumpkin|cucumber|\bokra\b|tomatillo|чили\b");
    private static readonly Regex Herb = Rx(@"магданоз|копър\b|босилек|мента|джоджен|чубрица|мащерка|розмарин|кориандър|градински чай|салвия|риган|майорана|див лук|лимонова трева|естрагон|хрян|джинджифил|дафинов|билки|подправ|parsley|\bdill\b|basil|\bmint\b|thyme|rosemary|coriander|cilantro|\bsage\b|oregano|marjoram|tarragon|bay lea|chives?|lemon ?grass|horseradish|ginger|\bherbs?\b|wasabi|sorrel|девесил|angelica|кервел|chervil|розови листа|petals|епазоте|epazote|лавандула|lavender");
    private static readonly Regex Vegetable = Rx(
        @"\bлук\b|лук[а-я]*\b|кромид|чес[ъ]?н|морков|зеле\b|зелка|брюкселско|спанак|броколи|карфиол|салата|марул|целина|кервиз|\bпраз\b|репичк|цвекло|аспержи|зелен (боб|фасул)|\bграх\b|царевиц|артишок|ряпа|пащърнак|коприва|лапад|киселец|фенел|резене|рукола|кейл|манголд|радикио|кълнове|зеленчуц|алабаш|гулия|самардала|лобода|тученица|мизуна" +
        @"|onion|garlic|shallot|scallion|carrot|cabbage|spinach|broccoli|cauliflower|lettuce|celery|celeriac|\bleeks?\b|radish|beet|asparagus|\bpeas?\b|\bcorn\b|sweetcorn|artichoke|turnip|parsnip|\bkale\b|chard|arugula|rocket|fennel|sprouts?|endive|radicchio|watercress|\bgreens\b|bok choy|pak choi|rutabaga|swede|kohlrabi|vegetables?|\bbeans?\b|romaine|escarole|collards?|jicama|samardala|lambsquarters|mizuna|purslane|bamboo|rampions?|\bramps?\b");
    private static readonly Regex Fruit = Rx(
        @"ябълк|круш|банан|ягод|малин|боровинк|къпин|череш|вишн|прасков|кайси|слив|грозде|портокал|мандарин|лимон|лайм|грейпфрут|киви|манго|ананас|диня|пъпеш|смокин|\bнар\b|дюл[яи]|ревен|папая|нектарин|касис|френско грозде|плод" +
        @"|apples?\b|pears?\b|banana|strawberr|raspberr|blueberr|blackberr|cherr(y|ies)|peach|apricot|plums?\b|grapes?\b|orange|lemon|\blime|grapefruit|\bkiwi|mango|pineapple|watermelon|melon|\bfigs?\b|pomegranate|quince|cranberr|rhubarb|currant|nectarine|berr(y|ies)|fruit|clementine|tangerine|persimmon|papaya|passion fruit|guava|lychee|cantaloupe|канталуп|kumquat|кумкват");
    private static readonly Regex Unchanged = Rx(@"маслин|авокадо|орех|бадем|лешник|фъстък|фъстъци|кашу|кестен|ядки|фурми|кокос|olives?\b|avocado|\bnuts?\b|walnut|almond|hazelnut|pecan|pistachio|peanut|cashew|chestnut|\bdates?\b|coconut|tofu|тофу|capers?|каперси");

    public static YieldRuleResult Classify(YieldGroupRuleInput input)
    {
        var bg = Normalize(input.BgName);
        var en = Normalize(input.EnName);
        var result = FromName((bg + " \n " + en).Trim(), input);
        if (result.Group is not null)
        {
            return result;
        }

        // The matched food's name, only when the product's own names say nothing.
        var food = Normalize(input.FoodName);
        if (food.Length > 0 && input.Category is not (ProductCategory.Pantry or ProductCategory.DairyAndEggs))
        {
            var byFood = FromName(food, input with { DefaultAmountGrams = null, PortionGramsPerServing = null });
            if (byFood.Group is not null and not YieldGroup.NoChange)
            {
                return byFood with { Rule = "food:" + byFood.Rule };
            }
        }

        if (input.Category == ProductCategory.MeatAndFish && input.PortionGramsPerServing is { } portion && FreshMeatPortions.Contains(portion))
        {
            return new(YieldGroup.RedMeat, "fresh-meat-portion");
        }

        return input.Category is ProductCategory.Pantry or ProductCategory.DairyAndEggs
            ? new(YieldGroup.NoChange, "category-default")
            : new(null, "unresolved");
    }

    private static YieldRuleResult FromName(string name, YieldGroupRuleInput input)
    {
        if (name.Length == 0)
        {
            return new(null, "unresolved");
        }

        var category = input.Category;
        bool Is(Regex rx) => rx.IsMatch(name);
        static YieldRuleResult R(YieldGroup group, string rule) => new(group, rule);

        if (Is(StockWord) && Is(Concentrate))
        {
            return R(YieldGroup.NoChange, "stock-concentrate");
        }

        if (Is(Paste))
        {
            return R(YieldGroup.NoChange, "paste");
        }

        // "black pepper" and friends are spices; the word "pepper" alone too.
        if (name.Split('\n').All(n => n.Trim() is "pepper" or "пипер" or "" or "peppers"))
        {
            return R(YieldGroup.NoChange, "pepper-spice");
        }

        // Before the "processed" words, which list the meals next to the flours.
        if (Is(MealWords) && !Is(NotMeal))
        {
            return R(YieldGroup.Meal, "meal");
        }

        // Dry starches before the generic "processed" words would catch "wild rice seeds" and the like. Flours and sauces stay processed.
        if (!Is(Processed))
        {
            if (Is(EggNoodles))
            {
                return R(YieldGroup.EggPasta, "egg-noodles");
            }

            if (Is(RiceNoodles))
            {
                return R(YieldGroup.Pasta, "rice-noodles");
            }
        }

        if (Is(Processed))
        {
            return R(YieldGroup.NoChange, "processed");
        }

        if (Is(Liquid))
        {
            return R(YieldGroup.CookingLiquid, "liquid");
        }

        if (!Is(Mushroom) && !Is(Poultry) && (!Is(FishWords) || Is(PastaWords)))
        {
            var starch = Starch(name);
            if (starch is not null)
            {
                return starch;
            }
        }

        if (Is(EggWords) && !name.Contains("eggplant", StringComparison.Ordinal))
        {
            return R(YieldGroup.Eggs, "eggs");
        }

        if (Is(Mushroom))
        {
            return Is(Dried) ? R(YieldGroup.NoChange, "dried") : R(YieldGroup.Mushrooms, "mushroom");
        }

        // A vegetable or fruit ("beefsteak tomato", "lamb's lettuce", "romaine hearts") is never meat.
        if (category != ProductCategory.Vegetables && !FishSauceLike.IsMatch(name))
        {
            if (Is(Minced) && category != ProductCategory.DairyAndEggs)
            {
                return R(YieldGroup.MincedMeat, "minced");
            }

            if (category is ProductCategory.MeatAndFish or ProductCategory.Pantry
                && input.DefaultAmountGrams == ProcessedMeatDefaultGrams && !Is(FishWords) && !Is(FruitVegetable))
            {
                return R(YieldGroup.ProcessedMeat, "processed-meat-default-amount");
            }

            if (Is(FishWords) && !Is(PastaWords))
            {
                return R(YieldGroup.Fish, "fish");
            }

            if (Is(ProcessedMeatWords))
            {
                return R(YieldGroup.ProcessedMeat, "processed-meat");
            }

            if (Is(Offal) && !Is(NotOffal))
            {
                return R(YieldGroup.Offal, "offal");
            }

            if (Is(Poultry))
            {
                return R(YieldGroup.Poultry, "poultry");
            }

            if (Is(RedMeat))
            {
                return R(YieldGroup.RedMeat, "red-meat");
            }
        }

        if (category == ProductCategory.MeatAndFish)
        {
            return new(null, "unresolved");
        }

        if (Is(Herb))
        {
            return R(YieldGroup.NoChange, "herb");
        }

        if (Is(Unchanged))
        {
            return R(YieldGroup.NoChange, "olives-nuts");
        }

        var isPotato = Is(Potato);
        var isFruitVegetable = Is(FruitVegetable);
        var isVegetable = Is(Vegetable);
        var isFruit = Is(Fruit);
        if ((isPotato || isFruitVegetable || isVegetable || isFruit) && Is(Dried))
        {
            return R(YieldGroup.NoChange, "dried");
        }

        if (isPotato)
        {
            return R(YieldGroup.Potatoes, "potato");
        }

        if (isFruitVegetable)
        {
            return R(YieldGroup.FruitVegetables, "fruit-vegetable");
        }

        if (isVegetable)
        {
            return R(YieldGroup.Vegetables, "vegetable");
        }

        if (isFruit)
        {
            return R(YieldGroup.Fruit, "fruit");
        }

        return new(null, "unresolved");
    }

    private static YieldRuleResult? Starch(string name)
    {
        static YieldRuleResult R(YieldGroup group, string rule) => new(group, rule);
        var cooked = Cooked.IsMatch(name);
        if (GreenBeans.IsMatch(name))
        {
            return R(YieldGroup.Vegetables, "green-beans");
        }

        YieldGroup? dry =
            DryPeaWords.IsMatch(name) ? YieldGroup.DryPeas
            : LentilWords.IsMatch(name) ? YieldGroup.DryLentils
            : BeanWords.IsMatch(name) ? YieldGroup.DryBeans
            : PastaWords.IsMatch(name) ? YieldGroup.Pasta
            : RiceWords.IsMatch(name) ? YieldGroup.Rice
            : BarleyWords.IsMatch(name) ? YieldGroup.Barley
            : BuckwheatWords.IsMatch(name) ? YieldGroup.Buckwheat
            : MilletWords.IsMatch(name) ? YieldGroup.Millet
            : QuinoaWords.IsMatch(name) ? YieldGroup.Quinoa
            : OatWords.IsMatch(name) ? YieldGroup.Oats
            : WheatWords.IsMatch(name) ? YieldGroup.WheatGrain
            : null;
        if (dry is null)
        {
            return null;
        }

        return cooked ? R(YieldGroup.NoChange, "cooked-or-canned-starch") : R(dry.Value, "dry-starch");
    }

    private static string Normalize(string? name) => (name ?? string.Empty).Trim().ToLowerInvariant();

    private static Regex Rx(string pattern) => new(pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);
}

using System.Globalization;
using System.Text.RegularExpressions;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Importer.Nutrition;

/// <summary>What the dish-type rules see of one recipe. <c>Steps</c> are in order; pass the Bulgarian and the English texts.</summary>
internal sealed record DishTypeRuleInput(
    Course? Course,
    string? SourceCategory,
    string? TitleBg,
    string? TitleEn,
    IReadOnlyList<string> StepsBg,
    IReadOnlyList<string> StepsEn,
    IReadOnlyList<string> Ingredients,
    IReadOnlyCollection<YieldGroup> Groups);

/// <summary>The dish type (null = unsure, the AI decides) and the name of the rule that fired.</summary>
internal sealed record DishRuleResult(DishType? DishType, string Rule);

/// <summary>
/// The deterministic dish types (final-weight plan section 2.4): course, then title and source-category keywords, then the cooking method
/// from the steps (the sentence with the longest stated time wins; without times the last cooking sentence). A baked-goods type needs a
/// dough ingredient, and Boil needs a drain word plus something that is drained. <c>Ingredients</c> are the product names (Bulgarian and
/// English), <c>Groups</c> their effective yield groups. Pure.
/// </summary>
internal static class DishTypeRules
{
    private static readonly Regex NoBake = Rx(@"без печене|без фурна|no[- ]bake|\braw\b");
    private static readonly Regex DryStarchSalad = Rx(@"макарон|\bпаста\b|паста[- ]?салата|спагети|ориз|булгур|киноа|кус ?-?кус|леща|\bpasta\b|macaroni|noodle|spaghetti|penne|orzo|fusilli|farfalle|\brice\b|bulgur|quinoa|cous ?cous|lentil|farro|barley|tabb?ou?leh|табуле|wheat ?berr");

    // Titles that name a dish served in its sauce (no estimate). Soy sauce is a seasoning.
    private static readonly Regex InSauce = Rx(@"\b(в|във|с|със) (?:(?!соев)[\w-]+ ){0,4}сос(че)?\b|\b(in|with) (?:(?!soy\b)[\w'’-]+ ){0,4}sauce\b");
    private static readonly Regex PastaOrRice = Rx(@"макарон|спагети|\bпаста\b|талиатели|фетучини|феттучини|лингуини|\bпене\b|фузили|ригатони|лазаня|нудли|юфка|ньоки|орзо|ориз|ризото|pasta|spaghetti|macaroni|noodle|penne|linguine|fettu[c]?cine|tagliatelle|rigatoni|lasagn|gnocchi|\borzo\b|\brice\b|risotto");
    private static readonly Regex NotServedInSauce = Rx(@"мусака|огретен|запеканк|пастицио|moussaka|gratin|casserole|pastitsio|хот ?дог|hot ?dog|сандвич|бургер|тако\b|бутер|руло");

    // A fondue is melted cheese or chocolate; what is steamed in it is the dippers.
    private static readonly Regex Fondue = Rx(@"фондю|fondue");

    private static readonly Regex Dashi = Rx(@"\bdashi\b|\bдаши\b");

    // Pickles: their liquid is part of the product. "кисело мляко" (yogurt) is not one.
    private static readonly Regex Pickle = Rx(@"(?<!сладко-)\bкисели\b|\bкисел[ао] (краставич|краставиц|зеле)|туршия|\bмаринован\w*|^((quick|easy|homemade|spicy|sweet)[- ])*pickled\b|\bpickles$");

    private static readonly Regex Dough = Rx(
        @"брашно|грис|тесто|точени кори|(фини|готови|тънки) кори|кори (за|от) (баница|баклава|щрудел|пай|тарт)|^кори$|\bфило\b|бисквит|бишкот|крекер|\bблат|(основа|блат) за пица|пица (основа|блат)|смес за (кекс|палачинки|мъфини|хляб|гофрети)" +
        @"|flour|semolina|cornmeal|masa harina|dough|pastry|phyllo|\bfilo\b|(pie|tart|pizza|crumb|chocolate|graham) crust|\bcrusts?$|(pie|tart) shells?|biscuits?\b|crackers?\b|cookies?\b|wafers?\b|lady ?fingers|savoiardi|(pizza|cake) base|(cake|muffin|pancake|waffle|baking|cornbread|biscuit|bread) mix|bisquick");

    private static readonly HashSet<DishType> DoughTypes =
    [
        DishType.Bread, DishType.Cake, DishType.YeastCake, DishType.Biscuits, DishType.FlakyPastry, DishType.FilledPastry, DishType.Tart,
        DishType.Cheesecake, DishType.Pizza, DishType.Pancakes, DishType.Waffles, DishType.Doughnuts,
    ];

    /// <summary>Line groups that are drained after boiling (pasta, rice, dry pulses, potatoes, vegetables, eggs, meat).</summary>
    private static readonly HashSet<YieldGroup> DrainedGroups =
    [
        YieldGroup.Pasta, YieldGroup.EggPasta, YieldGroup.Rice, YieldGroup.DryBeans, YieldGroup.DryLentils, YieldGroup.DryPeas,
        YieldGroup.Potatoes, YieldGroup.Vegetables, YieldGroup.Eggs, YieldGroup.RedMeat, YieldGroup.Poultry, YieldGroup.MincedMeat,
        YieldGroup.ProcessedMeat, YieldGroup.Offal,
    ];

    // ---------------------------------------------------------------- Bulgarian titles: the first pattern that matches wins.

    private static readonly (Regex Pattern, DishType? Type, string Rule)[] BulgarianWhole =
    [
        (Rx(@"без печене|без фурна"), DishType.NoCook, "title-no-bake"),
        (Rx(@"мляко с ориз|сутляш|оризов пудинг"), DishType.RicePudding, "title-rice-pudding"),
        (Rx(@"^сладко от"), DishType.Jam, "title-jam"),
        (Rx(@"^грис\b|мляко с грис"), DishType.SemolinaPudding, "title-semolina"),
    ];

    // Matched against the head of the title (before "с", "със", "в", "за", "от", "на", "по", "без").
    private static readonly (Regex Pattern, DishType? Type, string Rule)[] BulgarianHead =
    [
        (Rx(@"таратор|гаспачо|студена (крем[- ]?)?супа"), DishType.NoCook, "title-cold-soup"),
        (Rx(@"супа|чорба|\bборш\b|бульон\b"), DishType.Soup, "title-soup"),
        (Rx(@"салата"), DishType.NoCook, "title-salad"),
        (Rx(@"чийзкейк"), DishType.Cheesecake, "title-cheesecake"),
        (Rx(@"\bконфитюр\b|\bмармалад\b"), DishType.Jam, "title-jam"),
        (Rx(@"дроб[- ]сарма"), DishType.Oven, "title-liver-rice"),
        (Rx(@"сарми|сармички"), DishType.StuffedLeaves, "title-sarmi"),
        (Rx(@"пълнен[аи] (чушк|пиперк|камби|тиквичк|тиква|патладжан|домат|гъби|картоф|лук)|(чушки|пиперки|тиквички|патладжани|домати) пълнени"), DishType.StuffedVegetables, "title-stuffed-vegetables"),
        (Rx(@"чушки бюрек"), DishType.PanFry, "title-chushki-burek"),
        (Rx(@"^(\w+ )?(пица|пици)\b"), DishType.Pizza, "title-pizza"),
        (Rx(@"палачинк|катми|блинчета"), DishType.Pancakes, "title-pancakes"),
        (Rx(@"гофрет"), DishType.Waffles, "title-waffles"),
        (Rx(@"понич|донът|мекици|чурос"), DishType.Doughnuts, "title-doughnuts"),
        (Rx(@"овчарски пай"), DishType.Oven, "title-shepherds-pie"),
        (Rx(@"козунак|козуначен|кифл|щолен"), DishType.YeastCake, "title-yeast-cake"),
        (Rx(@"милфьой|бутерк"), DishType.FlakyPastry, "title-flaky-pastry"),
        (Rx(@"баниц|зелник|тиквеник|щрудел|бюрек"), DishType.FilledPastry, "title-filled-pastry"),
        (Rx(@"тирамису|панакота|\bмус\b|сладолед|сорбе|парфе|семифредо|\bжеле\b|бисквитена торта"), DishType.NoCook, "title-chilled-dessert"),
        (Rx(@"крем карамел|крем брюле|пудинг|яйчен крем|малеби"), DishType.MilkPudding, "title-milk-pudding"),
        (Rx(@"\bтарт\b|тарталет|\bпай\b|пирог|\bкиш\b"), DishType.Tart, "title-tart"),
        (Rx(@"торта|\bкекс|мъфин|къпкейк|брауни|сладкиш"), DishType.Cake, "title-cake"),
        (Rx(@"бисквит|курабии|курабийк|меденк|масленк|^(\w+ )?сладки\b(?! картоф)|\bсабле\b|макаронс|френски макарон|бретонск\w* галет|\bsabl[eé]s?\b|shortbread|\bcookies?\b|\bmacarons?\b|biscotti|jammers|snickerdoodle"), DishType.Biscuits, "title-biscuits"),
        (Rx(@"яхния|кавърма|чомлек|\bрагу\b|гулаш|фрикасе"), DishType.Stew, "title-stew"),
        (Rx(@"\bсос(ове)?\b|дресинг|салца|салса|майонеза|\bпесто\b|винегрет|марината|заливка"), DishType.Sauce, "title-sauce"),
        (Rx(@"коктейл|смути|шейк|лимонада|айрян|фрапе|сангрия|\bсок\b|\bчай\b|разядка|\bдип\b|хумус|глазура"), DishType.NoCook, "title-drink-or-dip"),
        (Rx(@"^(\w+ )?(хляб|питк[аи]|фокача|погач[аи]|багет|франзел|чабата|пърленк|гевре)"), DishType.Bread, "title-bread"),
        (Rx(@"гъмбо|\bgumbo\b"), DishType.Stew, "title-gumbo"),
        (Rx(@"\bрамен\b|\bфо\b|минестроне|консоме|буябес"), DishType.Soup, "title-soup-by-name"),
        (Rx(@"страчатела|stracciatella"), DishType.Soup, "title-stracciatella"),
    ];

    // ---------------------------------------------------------------- English titles: the head noun (rightmost match before "with", "in", ...) wins.

    private static readonly (Regex Pattern, DishType? Type, string Rule)[] English =
    [
        (Rx(@"\b(gazpacho)\b"), DishType.NoCook, "title-cold-soup"),
        (Rx(@"\b(soups?|chowder|bisque|broth|consomm[eé])\b"), DishType.Soup, "title-soup"),
        (Rx(@"\b(ramen|pho|minestrone|bouillabaisse)\b"), DishType.Soup, "title-soup-by-name"),
        (Rx(@"\bstracciatella\b"), DishType.Soup, "title-stracciatella"),
        (Rx(@"\bgumbo\b"), DishType.Stew, "title-gumbo"),
        (Rx(@"\b(stews?|goulash|rag(out|[uù]))\b|\b(chili|curry|curries)$"), DishType.Stew, "title-stew"),
        (Rx(@"\b(salads?|slaw|coleslaw|tabb?oul[ei]h)\b"), DishType.NoCook, "title-salad"),
        (Rx(@"\b(dips?|hummus|guacamole|spread|tapenade|tzatziki)\b"), DishType.NoCook, "title-dip"),
        (Rx(@"\b(sauce|dressing|vinaigrette|salsa|gravy|marinade|mayonnaise|aioli|pesto|chutney|relish|syrup|glaze)s?$"), DishType.Sauce, "title-sauce"),
        (Rx(@"\b(smoothies?|cocktails?|punch|margaritas?|martinis?|lemonade|sangria|spritz(er)?|julep|mojitos?|daiquiris?|shakes?|milkshakes?|juice|iced tea|coolers?|fizz|frapp[eé])$"), DishType.NoCook, "title-drink"),
        (Rx(@"\b(butter|frosting|rub|seasoning|spice (mix|blend)|curry paste)$"), DishType.NoCook, "title-condiment"),
        (Rx(@"\b(ice cream|sorbet|sherbet|granita|parfaits?|mousse|semifreddo|tiramisu|panna cotta|trifle|popsicles?|icebox cake)\b"), DishType.NoCook, "title-chilled-dessert"),
        (Rx(@"\bcheesecakes?\b"), DishType.Cheesecake, "title-cheesecake"),
        (Rx(@"\b(pancakes?|cr[eê]pes?|blini|blintzes)\b"), DishType.Pancakes, "title-pancakes"),
        (Rx(@"\bwaffles?\b"), DishType.Waffles, "title-waffles"),
        (Rx(@"\b(doughnuts?|donuts?|beignets?|churros)\b"), DishType.Doughnuts, "title-doughnuts"),
        (Rx(@"\b(crab|fish|salmon|cod|tuna|shrimp|potato|rice|corn|quinoa|polenta|bean|lentil|zucchini|crab-?meat) cakes?\b"), null, "title-savoury-cake"),
        (Rx(@"\b(cakes?|cupcakes?|muffins?|brownies?|blondies?|torte|g[aâ]teau|gingerbread|(banana|zucchini|pumpkin) bread)\b"), DishType.Cake, "title-cake"),
        (Rx(@"\b(cookies?|biscotti|shortbread|macarons?|macaroons?|sabl[eé]s?|jammers|snickerdoodles?)\b"), DishType.Biscuits, "title-biscuits"),
        (Rx(@"\b(breton(ne)?s? galettes?|galettes? breton(ne)?s?|(sabl[eé]|shortbread) galettes?)\b"), DishType.Biscuits, "title-biscuits"),
        (Rx(@"\b(shepherd'?s|cottage|tamale) pie\b"), DishType.Oven, "title-savoury-pie"),
        (Rx(@"\b(pot ?pies?|strudels?|turnovers?|spanakopita|b[oö]rek|empanadas?|hand pies?|hand-pies?|samosas?)\b"), DishType.FilledPastry, "title-filled-pastry"),
        (Rx(@"\b(pies?|tarts?|tartlets?|galettes?|crostata|cobbler|crumble|quiches?)\b"), DishType.Tart, "title-tart"),
        (Rx(@"\bpizzas?\b"), DishType.Pizza, "title-pizza"),
        (Rx(@"\brice pudding\b"), DishType.RicePudding, "title-rice-pudding"),
        (Rx(@"\bsemolina pudding\b"), DishType.SemolinaPudding, "title-semolina"),
        (Rx(@"\b((?<!black |yorkshire )pudding|custards?|flan|cr[eè]me br[uû]l[eé]e|cr[eè]me caramel|pots de cr[eè]me|clafoutis)\b"), DishType.MilkPudding, "title-milk-pudding"),
        (Rx(@"\b(jam|preserves|marmalade|jelly)$"), DishType.Jam, "title-jam"),
        (Rx(@"\b(dolmas?|dolmades|stuffed (grape|vine|cabbage) (leaves|rolls)|cabbage rolls)\b"), DishType.StuffedLeaves, "title-stuffed-leaves"),
        (Rx(@"\bstuffed (\w+ )?(peppers?|tomatoes|zucchini|courgettes|eggplants?|aubergines?|squash|mushrooms|onions|chil[ei]s|poblanos?)\b"), DishType.StuffedVegetables, "title-stuffed-vegetables"),
        (Rx(@"\bmeat ?loaf\b"), DishType.Oven, "title-meatloaf"),
        (Rx(@"\b(bread|loaf|focaccia|baguettes?|bagels?|naan|flatbreads?|pita|ciabatta|challah|brioche|dinner rolls|biscuits|scones)\b"), DishType.Bread, "title-bread"),
        // Heads that say nothing about the method but must stop an earlier word ("Chicken Salad Sandwich").
        (Rx(@"\b(sandwiches|sandwich|burgers?|tacos?|wraps?|toasts?)\b"), null, "title-other-head"),
    ];

    private static readonly Regex EnglishHeadCut = Rx(@"\s(with|in|on|over|for|from)\s|,|\(|\s[-–—]\s");
    private static readonly Regex BulgarianHeadCut = Rx(@"\s(с|със|в|във|за|от|на|по|без)\s|,|\(|\s[-–—]\s");

    // ---------------------------------------------------------------- source categories (gotvach.bg)

    private static readonly Dictionary<string, DishType> Categories = BuildCategories();

    /// <summary>Categories that are never decided by their steps: a porridge, a meringue or a syrup dessert would get a wrong method.</summary>
    private static readonly HashSet<string> LeaveToAi = Set("Качамак; Попара; Целувки; Целувчена Торта; Баклава; Сиропирани Сладкиши; Сиропирани Сладки; Кадаиф; Толумбички; Суфле; Халва; Туршии и зимнина");

    /// <summary>Types that need heat: without any heat in the steps the dessert is a chilled one.</summary>
    private static readonly HashSet<DishType> HeatTypes = [DishType.MilkPudding, DishType.Cake, DishType.Cheesecake, DishType.Tart];

    // ---------------------------------------------------------------- cooking methods

    private static readonly (DishType Method, Regex Pattern)[] Methods =
    [
        (DishType.DeepFry, Rx(@"фритюр|дълбока мазнина|\b(много|обилна|обилно|силно сгорещена) мазнина|обилно олио|много олио|deep[- ]?fr(y|ied|ier|yer)|(inch(es)?|cm) of (\w+ )?oil")),
        (DishType.Grill, Rx(@"\bскара\b|барбекю|\bгрил|\bgrill(ed|ing|s)?\b(?! cheese)|barbecue")),
        (DishType.Steam, Rx(@"на пара\b|\bпарен\b|\bпарн[оаи]\b|\bsteamed\b|\bsteamers?\b|(?<!\b(the|let|let it|will|than|or|release|of|some|any|allow|allow to|begins? to|starts? to|excess|with|from|creates?) )\bsteam\b(?!\s*(to\b|escape|vent|release|rise|hole|dissipat|vigorously|and bubble|comes|out\b|off\b|dry\b))")),
        (DishType.Braise, Rx(@"задуш(?![^.]{0,30}на пара)|\bbrais(e|ed|ing)\b|covered[^.]{0,30}simmer|simmer[^.]{0,30}covered")),
        (DishType.Oven, Rx(@"фурна|\bпеч[еа](те|м|ш)?\b|\bпекат\b|\bпечен(а|о|и|ия|ата|ото|ите)?\b|\b(из|за|о|до|при)пи?ч(а|ам|ат|ане)\b|\b(из|за|о|до|при)печ\w*|\boven\b|\bbak(e|ed|es|ing)\b(?! (soda|powder))|\broast(ed|ing|s)?\b|\bbroil")),
        (DishType.PanFry, Rx(@"пърж|saut[eé]|pan[- ]?fr|\bfry(ing)?\b|\bfried\b|\bsear(ed|ing)?\b|stir[- ]?fr|\bgriddle")),
        (DishType.Boil, Rx(@"\b(с|на|за|по|из|от|у|раз|при)?вар(и|ете|им|ят|ен|ени|ена|ено|ява|явате|яваме|ят се)\b|\bкипн|\bкипи\b|\bзаври|\bвъзври|\bbo[i]l(ed|ing|s)?\b|\bsimmer(ed|ing|s)?\b|\bpoach|\bblanch")),
    ];

    private static readonly Regex Drain = Rx(@"отцед|отцеж|изцед|изцеж|\bdrain(ed|ing|s)?\b|\bstrain (the )?(pasta|spaghetti|noodles)");

    // "на пара" in these sentences is melting over a water bath or a side that is served along, not the dish's method.
    private static readonly Regex NotSteaming = Rx(@"разтоп|водна баня|\bmelt|double boiler|water bath|bain[- ]marie|(serve|сервир|поднес|if you (wish|like)|you can|ако искате|можете)[^.]*(на пара|steam)");
    // A warning about escaping or released steam is not a method. Cut out of the sentence before the steam match, so a real
    // "steam 10 minutes" next to it still counts.
    private static readonly Regex SteamWarning = Rx(
        @"\bsteam\b (will |may |can |might |could |should |is |to )?(be )?(escap|releas|vent|billow|burst|come[s]? out|rush)\w*" +
        @"|\b(releas\w*|let(ting)?( out)?|escap\w*|vent\w*|allow(ing)?|(careful|caution|beware|wary|watch out|look out|mind|avoid)\w*( (of|with|for))?) (the |any |some |all (the )?|excess )?(hot )?steam\b( (out|off|escape))?" +
        @"|(изпуск|изпусн|освобожд|освобод|излиз|излез|отделя)\w* (на )?(горещата )?пара(та)?\b" +
        @"|\bпара(та)? (ще |може да )?(излез|излиз|изля)\w*" +
        @"|(внимавайте|внимание|внимателно|пазете се)( \w+)? (с|със|от|за) (горещата )?пара(та)?\b");

    private static readonly Regex Pressure = Rx(@"instant ?pot|инстант ?пот|pressure[- ]?cook|под налягане");
    private static readonly Regex OtherHeat = Rx(@"готв|загре|нагре|сгорещ|котлон|огън|\bтиган|тенджера|микровълн|разтоп|запич|\bcook|\bheat|microwave|\bmelt|\btoast|stove|skillet|\bpot\b|\bpan\b|flame|torch");
    private static readonly Regex Time = Rx(
        @"(?<n>\d+(?:[.,]\d+)?)(?:\s*(?:-|–|to|до)\s*(?<to>\d+(?:[.,]\d+)?))?\s*-?\s*(?<u>минути|минута|мин\b|minutes?|mins?\b|часа|час\b|hours?\b|hrs?\b)");
    private static readonly Regex HalfHour = Rx(@"половин час|half an hour");
    private static readonly Regex OneHour = Rx(@"\b(един|около) час\b|\b(an|one) hour\b");
    private static readonly Regex Sentence = Rx(@"(?<=[.!?;])\s+|\n+");

    public static DishRuleResult Classify(DishTypeRuleInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Course == Course.Drink)
        {
            return new(DishType.NoCook, "course-drink");
        }

        var bg = Normalize(input.TitleBg);
        var en = Normalize(input.TitleEn);
        if (bg.Length == 0 && en.Length == 0)
        {
            return new(null, "no-title");
        }

        var category = (input.SourceCategory ?? string.Empty).Trim();
        var title = FromBulgarianTitle(bg) ?? FromEnglishTitle(en);

        // "Stracciatella" is also a cheese and an ice cream: the soup has broth or water.
        if (title?.Rule == "title-stracciatella" && !input.Groups.Contains(YieldGroup.CookingLiquid))
        {
            title = null;
        }

        var sentences = Sentences(input);
        var pressure = Pressure.IsMatch(bg + " | " + en) || input.StepsBg.Concat(input.StepsEn).Any(s => Pressure.IsMatch(Normalize(s)));
        var hits = Hits(sentences, pressure);
        if (title is { DishType: { } fromTitle })
        {
            if (fromTitle == DishType.NoCook && title.Rule == "title-salad" && DryStarchSalad.IsMatch(bg + " | " + en))
            {
                return new(null, "salad-dry-starch");
            }

            return Checked(Heated(title, sentences), input, sentences, hits, category);
        }

        var noBake = NoBake.IsMatch(bg);
        if (noBake)
        {
            return new(DishType.NoCook, "title-no-bake");
        }

        var head = Head(bg.Length > 0 ? bg : en, bg.Length > 0 ? BulgarianHeadCut : EnglishHeadCut);
        if ((Pickle.IsMatch(head) || (en.Length > 0 && Pickle.IsMatch(Head(en, EnglishHeadCut))))
            && input.Course != Course.Main && !hits.Any(h => h.Method is DishType.Oven or DishType.Grill or DishType.PanFry or DishType.DeepFry))
        {
            return new(DishType.NoCook, "title-pickle");
        }

        var titles = bg + " | " + en;
        if (Dashi.IsMatch(titles) && title is null)
        {
            return new(DishType.Soup, "title-dashi");
        }

        // A main dish in its sauce; pasta and rice are drained and the sauce goes on top.
        if (input.Course == Course.Main && title is null && InSauce.IsMatch(titles) && !PastaOrRice.IsMatch(titles) && !NotServedInSauce.IsMatch(titles + " | " + category.ToLowerInvariant())
            && !input.Groups.Contains(YieldGroup.Pasta) && !input.Groups.Contains(YieldGroup.EggPasta))
        {
            return new(DishType.Stew, "title-in-sauce");
        }

        if (LeaveToAi.Contains(category))
        {
            return new(null, "category-unsure");
        }

        if (Categories.TryGetValue(category, out var fromCategory))
        {
            if (fromCategory == DishType.NoCook && DryStarchSalad.IsMatch(bg + " | " + en + " | " + category.ToLowerInvariant()))
            {
                return new(null, "salad-dry-starch");
            }

            return Checked(Heated(new(fromCategory, "category"), sentences), input, sentences, hits, category);
        }

        return Checked(FromSteps(sentences, hits), input, sentences, hits, category);
    }

    /// <summary>The two conditions on a result: baked goods need dough (else the method rules), Boil needs something drained.</summary>
    private static DishRuleResult Checked(DishRuleResult result, DishTypeRuleInput input, List<string> sentences, List<Hit> hits, string category)
    {
        if (result.DishType is { } type && DoughTypes.Contains(type))
        {
            // A "pie" of pasta is a pasta bake, even with flour in its sauce.
            var pastaBake = type == DishType.Tart && (input.Groups.Contains(YieldGroup.Pasta) || input.Groups.Contains(YieldGroup.EggPasta));
            if (!pastaBake && input.Ingredients.Any(i => Dough.IsMatch(Normalize(i))))
            {
                return result;
            }

            if (type == DishType.Tart && hits.Any(h => h.Method == DishType.Oven))
            {
                return new(DishType.Oven, pastaBake ? "pasta-bake" : "no-dough-oven");
            }

            var fallback = FromSteps(sentences, hits);
            result = fallback with { Rule = "no-dough:" + fallback.Rule };
        }

        if (result.DishType == DishType.Steam && Fondue.IsMatch(Normalize(input.TitleBg) + " | " + Normalize(input.TitleEn)))
        {
            return new(null, "fondue");
        }

        if (result.DishType == DishType.Boil)
        {
            if (!sentences.Any(Drain.IsMatch))
            {
                return new(null, "boil-not-drained");
            }

            if (!input.Groups.Any(DrainedGroups.Contains))
            {
                return new(null, "boil-nothing-to-drain");
            }
        }

        return result;
    }

    private static List<Hit> Hits(List<string> sentences, bool pressure)
    {
        var hits = new List<Hit>();
        for (var index = 0; index < sentences.Count; index++)
        {
            var sentence = sentences[index];
            var minutes = Minutes(sentence);
            foreach (var (method, pattern) in Methods)
            {
                var text = method == DishType.Steam ? SteamWarning.Replace(sentence, " ") : sentence;
                if (pattern.IsMatch(text) && !(method == DishType.Steam && (pressure || NotSteaming.IsMatch(sentence))))
                {
                    hits.Add(new(method, minutes, index));
                }
            }
        }

        return hits;
    }

    private static DishRuleResult Heated(DishRuleResult result, List<string> sentences)
    {
        if (result.DishType is { } type && HeatTypes.Contains(type) && sentences.Count > 0
            && !sentences.Any(s => Methods.Any(m => m.Pattern.IsMatch(s)) || OtherHeat.IsMatch(s)))
        {
            return new(DishType.NoCook, result.Rule + "+no-heat");
        }

        return result;
    }

    private static DishRuleResult? FromBulgarianTitle(string title)
    {
        if (title.Length == 0)
        {
            return null;
        }

        foreach (var (pattern, type, rule) in BulgarianWhole)
        {
            if (pattern.IsMatch(title))
            {
                return new(type, rule);
            }
        }

        var head = Head(title, BulgarianHeadCut);
        foreach (var (pattern, type, rule) in BulgarianHead)
        {
            if (pattern.IsMatch(head))
            {
                return new(type, rule);
            }
        }

        return null;
    }

    private static DishRuleResult? FromEnglishTitle(string title)
    {
        if (title.Length == 0)
        {
            return null;
        }

        var head = Head(title, EnglishHeadCut).TrimEnd(' ', '.', '!', '?', '"', '\'', '*', ':');
        DishRuleResult? best = null;
        var bestEnd = -1;
        var bestStart = int.MaxValue;
        foreach (var (pattern, type, rule) in English)
        {
            foreach (Match match in pattern.Matches(head))
            {
                var end = match.Index + match.Length;

                // The rightmost word is the head noun; of two matches ending there, the longer one ("rice pudding" over "pudding").
                if (end > bestEnd || (end == bestEnd && match.Index < bestStart))
                {
                    (best, bestEnd, bestStart) = (new(type, rule), end, match.Index);
                }
            }
        }

        // "Satay and Peanut Sauce" is a dish with its sauce, not a sauce.
        if (best is { DishType: DishType.Sauce } && (head.Contains(" and ", StringComparison.Ordinal) || head.Contains('&')))
        {
            return new(null, "title-dish-and-sauce");
        }

        return best;
    }

    private static DishRuleResult FromSteps(List<string> sentences, List<Hit> hits)
    {
        if (sentences.Count == 0)
        {
            return new(null, "no-steps");
        }

        if (hits.Count == 0)
        {
            var heat = sentences.Any(s => Methods.Any(m => m.Pattern.IsMatch(s)) || OtherHeat.IsMatch(s));
            return heat ? new(null, "heat-without-method") : new(DishType.NoCook, "steps-no-cooking");
        }

        var longest = hits.Max(h => h.Minutes);
        DishType chosen;
        string how;
        if (longest > 0)
        {
            var top = hits.Where(h => h.Minutes == longest).Select(h => h.Method).Distinct().ToList();
            if (top.Count > 1)
            {
                // "Запържете и задушете 20 минути": the frying is the short start of the braise, stew or boil.
                top.Remove(DishType.PanFry);
            }

            if (top.Count != 1)
            {
                return new(null, "steps-conflict");
            }

            (chosen, how) = (top[0], "steps-longest-time");
        }
        else
        {
            (chosen, how) = (hits.First(h => h.Sentence == hits[^1].Sentence).Method, "steps-last-method");
        }

        return new(chosen, how);
    }

    private sealed record Hit(DishType Method, int Minutes, int Sentence);

    private static List<string> Sentences(DishTypeRuleInput input)
    {
        // One language is enough: two would count every method twice. Bulgarian first (the source of the Bulgarian catalogue).
        var steps = input.StepsBg.Any(s => !string.IsNullOrWhiteSpace(s)) && !string.IsNullOrWhiteSpace(input.TitleBg) && input.SourceCategory != "Kaggle"
            ? input.StepsBg
            : input.StepsEn.Any(s => !string.IsNullOrWhiteSpace(s)) ? input.StepsEn : input.StepsBg;
        return steps.SelectMany(s => Sentence.Split(Normalize(s))).Where(s => s.Length > 0).ToList();
    }

    private static int Minutes(string sentence)
    {
        var best = 0;
        foreach (Match match in Time.Matches(sentence))
        {
            var text = match.Groups["to"].Success ? match.Groups["to"].Value : match.Groups["n"].Value;
            var value = decimal.Parse(text.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture);
            var unit = match.Groups["u"].Value;
            var minutes = unit.StartsWith('ч') || unit.StartsWith('h') ? value * 60 : value;
            best = Math.Max(best, (int)Math.Min(minutes, 2880));
        }

        if (HalfHour.IsMatch(sentence))
        {
            best = Math.Max(best, 30);
        }
        else if (OneHour.IsMatch(sentence))
        {
            best = Math.Max(best, 60);
        }

        return best;
    }

    private static string Head(string title, Regex cut)
    {
        var match = cut.Match(title);
        return match.Success && match.Index > 0 ? title[..match.Index] : title;
    }

    private static string Normalize(string? text) => (text ?? string.Empty).Trim().ToLowerInvariant();

    private static HashSet<string> Set(string names) => names.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, DishType> BuildCategories()
    {
        var map = new Dictionary<string, DishType>(StringComparer.OrdinalIgnoreCase);
        void Add(DishType type, string names)
        {
            foreach (var name in Set(names))
            {
                map.Add(name, type);
            }
        }

        Add(DishType.Soup, "Крем Супи; Чорби и супи; Пилешка Супа; Зеленчукова Супа; Гъбена Супа; Рибена Чорба; Боб Чорба; Спаначена Супа; Агнешка Супа; Супа от Леща; Тиквена Супа; Супа Топчета; Свинска Супа; Доматена Супа; Картофена Супа; Шкембе Чорба; Телешка Супа; Макаронена Супа; Оризова Супа; Млечна Супа; Супа от Коприва; Курбан Чорба; Пуешка Супа; Патешка Супа; Борш; Супа от Тиквички; Чеснова Супа; Лучена Супа; Сиренява Супа; Заешка Супа; Зелева Чорба; Бульони");
        Add(DishType.Stew, "Яхния; Манджи; Чомлек; Фрикасе; Чили; Кебап");
        Add(DishType.Sauce, "Песто; Сосове; Сос за Спагети; Сос за Месо; Сос за Пица; Сос за Риба; Доматен Сос; Сос за Зеленчуци; Дресинг; Салца; Домашна Майонеза; Сиропи; Лютеница");
        Add(DishType.NoCook, "Салати; Зеленчукова Салата; Картофена Салата; Зелена Салата; Салати с Домати; Рибна Салата; Зелева Салата; Бобена Салата; Макаронена Салата; Оризова Салата; Витаминозна Салата; Плодова Салата; Гръцка Салата; Морковена Салата; Руска Салата; Яйчена Салата; Млечна Салата; Салата Цезар; Овчарска Салата; Шопска Салата; Студени супи; Гаспачо; Таратор; Разядки; Хумус; Дипове; Гуакамоле; Тирамису; Панакота; Мусове; Сладолед; Млечен Сладолед; Плодов Сладолед; Йогурт Сладолед; Семифредо; Нуга Сладолед; Парфе; Сорбе; Желета; Желирани Сладкиши; Бисквитена Торта; Бишкотена Торта; Сладък Салам; Трайфъл; Напитки; Коктейли; Сангрия; Лимонада; Студен Чай; Детокс");
        Add(DishType.Oven, "Мусака; Огретен; Запеканки; Макарони на Фурна; Печено Пиле; Печено Свинско; Печено Агнешко; Печено Телешко; Печена Патица; Печена Пуйка; Печен Заек; Печена Риба; Печени Картофи; Тиквички на Фурна; Печени Ябълки; Печени Чушки; Пастицио; Кашкавал на Фурна; Печено Сирене; Печено Прасенце; Лазаня; Овчарски Пай; Дроб Сарма");
        Add(DishType.PanFry, "Пържено Свинско; Пържено Пиле; Пържено Агнешко; Пържена Риба; Пържени Тиквички; Пържени Чушки; Пържени Филийки; Бъркани Яйца; Яйца на Очи; Омлет; Миш Маш; Чушки Бюрек");
        Add(DishType.DeepFry, "Пържени Картофи");
        Add(DishType.Boil, "Свинско Варено; Телешко Варено; Пилешко Варено; Агнешко Варено");
        Add(DishType.Pizza, "Пица; Мини Пици; Затворена Пица; Турска Пица; Пиде");
        Add(DishType.Biscuits, "Бисквити; Сладки и Бисквити; Курабийки; Меденки; Масленки; Напукани Сладки; Кантучини; Крекери; Соленки");
        Add(DishType.Cake, "Кекс; Мъфини; Солени Мъфини; Солен Кекс; Брауни; Морковена Торта; Орехова Торта; Шоколадова Торта; Медена Торта; Бадемова Торта; Кокосова Торта; Лешникова Торта; Сметанова Торта; Реване");
        Add(DishType.FlakyPastry, "Торта Наполеон; Милфьой; Бутерки; Бутер Тесто; Бутер Сладкиши");
        Add(DishType.FilledPastry, "Баница; Банички; Вита Баница; Сладка Баница; Баница на Тиган; Млечна Баница; Тиквеник; Зелник; Щрудел; Бюрек; Родопски Клин; Бохча; Лучник; Рибник; Пълнена Питка; Пълнени Хлебчета");
        Add(DishType.Tart, "Тарт; Тарталети; Пай; Солен Пай; Крамбъл; Пирог");
        Add(DishType.Cheesecake, "Чийзкейк");
        Add(DishType.Bread, "Хляб; Фокача; Питки; Погачи; Малки Питки; Арабски Питки; Плосък Хляб; Хлебчета; Франзели; Чабата; Багети; Гевреци; Пърленки; Содена Питка; Хляб в Хлебопекарна; Тутманик; Гризини");
        Add(DishType.YeastCake, "Козунак; Козуначен Сладкиш; Кифлички; Щолен; Сладък Хляб; Бриош");
        Add(DishType.Pancakes, "Палачинки; Солени Палачинки; Американски Палачинки; Протеинови Палачинки; Ябълкови Палачинки; Палачинкова Торта; Катми; Блини; Марудници");
        Add(DishType.Waffles, "Гофрети");
        Add(DishType.Doughnuts, "Понички; Мекици; Бухти; Тиганици; Чурос");
        Add(DishType.StuffedVegetables, "Пълнени Чушки; Пълнени Патладжани; Пълнени Тиквички; Пълнени Гъби; Пълнени Картофи; Пълнени Домати; Пълнен Лук; Пълнена Тиква");
        Add(DishType.StuffedLeaves, "Сарми");
        Add(DishType.MilkPudding, "Крем Карамел; Крем Брюле; Яйчен Крем; Ванилов Крем; Шоколадов Крем; Кремове; Плодов Крем; Пудинг; Малеби; Клафути; Кисел");
        Add(DishType.RicePudding, "Сутляш");
        Add(DishType.Jam, "Сладка; Мармалад");
        return map;
    }

    private static Regex Rx(string pattern) => new(pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant);
}

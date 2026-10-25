using System.Globalization;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Importer.Mapping;

/// <summary>What kind of content a source category holds.</summary>
public enum CategoryKind
{
    /// <summary>A dish with a menu course.</summary>
    Dish,

    /// <summary>A dish whose course the category does not tell (left to the classifier).</summary>
    UnknownDish,

    /// <summary>Drinks: no course; not usable in menus.</summary>
    Drink,

    /// <summary>Preserves, pickles, jams and homemade condiments: no course.</summary>
    Preserve,

    /// <summary>Not food: cosmetics, compresses, remedies, egg dyeing. Never imported.</summary>
    NonFood,
}

/// <summary>The course a source category maps to, and what kind of content it is.</summary>
public sealed record CategoryMapping(Course? Course, CategoryKind Kind);

/// <summary>
/// Maps the source's 476 fine-grained categories ("Пилешко месо", "Мъфини", "Крем Супи") to a menu course.
/// Order: explicit non-dish lists, then exact-name overrides, then keyword stems; anything else is
/// <see cref="CategoryKind.UnknownDish"/> with no course, for the AI classifier. Pure and stateless.
/// The proposed map with counts is printed in db/inventory/map-report.md for review.
/// </summary>
public sealed class CategoryCourseMap
{
    private static readonly CultureInfo Bulgarian = CultureInfo.GetCultureInfo("bg-BG");

    private static readonly HashSet<string> NonFood = Set(
        "маски за коса", "маски за лице", "компреси", "тинктури", "отвари", "извлек", "рецепти за здраве",
        "великденски яйца");

    private static readonly HashSet<string> Drinks = Set(
        "алкохол", "безалкохолни коктейли", "горещ шоколад", "кафе", "коктейли", "ликьор", "лимонада", "напитки",
        "пунш", "ракия", "сангрия", "смути", "студен чай", "топли напитки", "фрапе", "чай", "шейк", "шотове",
        "домашно вино", "течен шоколад", "компот", "сиропи", "домашно мляко", "детокс", "запарки");

    private static readonly HashSet<string> Preserves = Set(
        "буркани", "туршии и зимнина", "конфитюр", "мармалад", "сладка", "лютеница", "царска туршия", "домашен кетчуп",
        "домашен оцет", "мариновани гъби", "мариновани маслини", "гъби в масло", "пестил", "рачел");

    /// <summary>Exact names whose keywords would mislead ("Крем Супи" is soup, "Мусака" is not mousse).</summary>
    private static readonly Dictionary<string, Course?> Overrides = new(StringComparer.Ordinal)
    {
        ["крем супи"] = Course.Starter,
        ["антипасти"] = Course.Starter,
        ["хумус"] = Course.Starter,
        ["парти кюфтенца"] = Course.Starter,
        ["щолен"] = Course.Dessert,
        ["мусака"] = Course.Main,
        ["пастицио"] = Course.Main,
        ["тортия"] = Course.Main,
        ["тортили"] = Course.Main,
        ["тортелини"] = Course.Main,
        ["солена торта"] = Course.Starter,
        ["солен кекс"] = Course.Starter,
        ["солени мъфини"] = Course.Starter,
        ["солени палачинки"] = Course.Main,
        ["солен пай"] = Course.Main,
        ["солено руло"] = Course.Starter,
        ["овчарски пай"] = Course.Main,
        ["принцеси"] = Course.Starter,
        ["панирано пиле"] = Course.Main,
        ["панирана риба"] = Course.Main,
        ["рибна салата"] = Course.Starter,
        ["рибена чорба"] = Course.Starter,
        ["чушки бюрек"] = Course.Main,
        ["пълнени гъби"] = Course.Starter,
        ["пълнени яйца"] = Course.Starter,
        ["пълнени хлебчета"] = Course.Starter,
        ["плодова супа"] = Course.Dessert,
        ["млечна баница"] = Course.Dessert,
        ["сладка баница"] = Course.Dessert,
        ["тиквеник"] = Course.Dessert,
        ["варена тиква"] = Course.Dessert,
        ["пай"] = Course.Dessert,
        ["тарт"] = Course.Dessert,
        ["суфле"] = Course.Dessert,
        ["ошав"] = Course.Dessert,
        ["скалички"] = Course.Dessert,
        ["пурички"] = Course.Dessert,
        ["сладък салам"] = Course.Dessert,
        ["печени чушки"] = Course.Starter,
        ["пържени чушки"] = Course.Side,
        ["печени картофи"] = Course.Side,
        ["пържени картофи"] = Course.Side,
        ["задушени картофи"] = Course.Side,
        ["картофи соте"] = Course.Side,
        ["печени зеленчуци"] = Course.Side,
        ["пържени тиквички"] = Course.Side,
        ["тиквички на фурна"] = Course.Side,
        ["печено сирене"] = Course.Starter,
        ["кашкавал на фурна"] = Course.Starter,
        ["паниран кашкавал"] = Course.Starter,
        ["панирани сиренца"] = Course.Starter,
        ["пълнена питка"] = Course.Side,
        ["пиде"] = Course.Main,
        ["хачапури"] = Course.Main,
        ["кренвиршки"] = Course.Starter,
        ["мини пици"] = Course.Starter,
        ["основни ястия"] = Course.Main,
        ["основни рецепти"] = null,
        ["бутер тесто"] = null,
        ["бебешки храни"] = null,
        ["закуски"] = Course.Starter,
        ["снакс"] = Course.Starter,
        ["чипс"] = Course.Starter,
        ["пача"] = Course.Starter,
        ["хайвер"] = Course.Starter,
        ["сирене по шопски"] = Course.Main,
        ["кисел"] = Course.Dessert,
        ["желета"] = Course.Dessert,
        ["кодрит кадир"] = Course.Dessert,
        ["кокоски"] = Course.Main,
        ["камби"] = null,
        ["фъч"] = null,
    };

    /// <summary>Keyword stems, checked in this order (desserts first, so "Плодова Салата" is a dessert).</summary>
    private static readonly (Course Course, string[] Stems)[] Stems =
    [
        (Course.Dessert,
        [
            "торт", "сладк", "сладол", "сладък", "десерт", "кекс", "мъфин", "бисквит", "бишкот", "бонбон", "брауни",
            "пудинг", "панакота", "мус", "еклер", "желир", "кадаиф", "курабий", "меденк", "целув", "тирамису",
            "чийзкейк", "щрудел", "халва", "крамбъл", "клафути", "парфе", "мелба", "сорбе", "семифредо", "трайфъл",
            "локум", "орехов", "лешников", "бадемов", "кокосов", "карамел", "пасти", "понички", "козунак", "гофрет",
            "вафл", "палачинк", "тиганиц", "сутляш", "ашуре", "малеби", "реване", "сиропир", "толумб", "котешко",
            "кантучини", "круфин", "бриош", "кроасан", "шоколад", "плодов", "плодова", "ябълк", "круши", "чурос",
            "кейк", "нуга", "крем", "блат", "глазур", "бухти", "катми", "мекици", "рогчета", "фунийки", "бутерки",
            "марудници", "медена", "баклава", "милфьой", "прасковки", "слепени", "шприцовани", "напукани",
            "наполеон", "трюфел",
        ]),
        (Course.Starter,
        [
            "салат", "супа", "супи", "чорба", "чорби", "таратор", "гаспачо", "борш", "бульон", "предяст", "разядк",
            "мезе", "антипаст", "апетитк", "брускет", "тапас", "карпачо", "хапки", "дипове", "гуакамоле", "хумус",
            "кьопоолу", "пастет", "кашкавалк", "сиренк", "барчета", "кошнички", "тарталет", "начос", "плата", "табуле",
            "салца", "сандвич", "соленк", "пирожк", "солен", "солени", "солено", "омлет", "бъркани", "яйца на очи",
            "поширани яйца", "яйчена", "попара", "препечени", "пържени филийки", "фритата", "миш маш",
        ]),
        (Course.Side,
        [
            "гарнитур", "хляб", "хлебч", "питк", "питки", "погач", "франзел", "багет", "фокача", "чабата", "гризини",
            "солети", "крекер", "пюре", "сос", "дресинг", "заливк", "маринат", "песто", "майонез", "кифлич", "геврец",
            "пърленк", "качамак", "трахана", "милинки", "лучник", "тутманик", "охлювч", "баниц", "банички", "бюрек",
            "зелник", "гюзлем", "бохча", "масленки", "плосък", "содена",
        ]),
        (Course.Main,
        [
            "месо", "пиле", "пилешк", "свинск", "телешк", "агнешк", "агне", "заек", "заешк", "патиц", "патешк",
            "пуйка", "пуешк", "гъше", "риба", "рибни", "рибник", "шаран", "морски", "кайма", "кюфте", "карантия",
            "дроб", "сарм", "пълнен", "мусака", "гювеч", "яхни", "манджи", "ястия", "паста", "лазаня", "пелмени",
            "макарони", "ризото", "пилаф", "паеля", "пица", "бургер", "бурито", "дюнер", "такос", "фахитас", "кебап",
            "шницел", "колбас", "хотдог", "чомлек", "тажин", "имамбаялдъ", "рататуй", "огретен", "запеканк", "чили",
            "фалафел", "суши", "фрикасе", "плакия", "клин", "чревца", "аламинути", "дивеч", "прасенце", "магре",
            "яйца", "пирог", "пататник", "емпанади", "варено", "задушен", "печено", "пържено", "печен", "пържен",
        ]),
    ];

    public CategoryMapping Map(string? categoryName)
    {
        if (string.IsNullOrWhiteSpace(categoryName))
        {
            return new CategoryMapping(null, CategoryKind.UnknownDish);
        }

        var name = categoryName.Trim().ToLower(Bulgarian);

        if (NonFood.Contains(name))
        {
            return new CategoryMapping(null, CategoryKind.NonFood);
        }

        if (Drinks.Contains(name))
        {
            return new CategoryMapping(null, CategoryKind.Drink);
        }

        if (Preserves.Contains(name))
        {
            return new CategoryMapping(null, CategoryKind.Preserve);
        }

        if (Overrides.TryGetValue(name, out var course))
        {
            return new CategoryMapping(course, course is null ? CategoryKind.UnknownDish : CategoryKind.Dish);
        }

        foreach (var (candidate, stems) in Stems)
        {
            if (stems.Any(stem => name.Contains(stem, StringComparison.Ordinal)))
            {
                return new CategoryMapping(candidate, CategoryKind.Dish);
            }
        }

        return new CategoryMapping(null, CategoryKind.UnknownDish);
    }

    private static HashSet<string> Set(params string[] names) => new(names, StringComparer.Ordinal);
}

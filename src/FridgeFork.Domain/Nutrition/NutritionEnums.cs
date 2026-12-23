namespace FridgeFork.Domain.Nutrition;

/// <summary>How a reference food was prepared. Products map to <see cref="Raw"/> foods by default.</summary>
public enum FoodState
{
    Unknown = 0,
    Raw = 1,
    Cooked = 2,
    Prepared = 3,
}

/// <summary>Review state of a product's match to a reference food.</summary>
public enum NutritionMatchStatus
{
    Unmatched = 0,
    Suggested = 1,
    Confirmed = 2,
    NoMatch = 3,
}

/// <summary>How a product was matched to a reference food.</summary>
public enum NutritionMatchMethod
{
    Exact = 0,
    Synonym = 1,
    Fuzzy = 2,
    Ai = 3,
    Admin = 4,
}

/// <summary>Where a product's density (g per ml) came from.</summary>
public enum DensitySource
{
    Portion = 0,
    Default = 1,
    Admin = 2,
}

/// <summary>Where a countable unit's weight came from.</summary>
public enum UnitWeightSource
{
    Portion = 0,
    TypicalPack = 1,
    Admin = 2,
}

/// <summary>Review state of a unit weight. Only Confirmed weights count as source- or admin-grade.</summary>
public enum UnitWeightStatus
{
    Suggested = 0,
    Confirmed = 1,
}

/// <summary>How much a recipe's nutrition can be trusted (plan section 5.4).</summary>
public enum NutritionStatus
{
    Unavailable = 0,
    Low = 1,
    Medium = 2,
    High = 3,
}

/// <summary>
/// The plausibility rules that fired for a recipe, as flags. They mirror <c>PlausibilityRule</c> in
/// <c>FridgeFork.Application/Nutrition/NutritionResult.cs</c>. The values are stored, so never renumber them.
/// </summary>
[Flags]
public enum RecipeReviewRules : byte
{
    None = 0,

    /// <summary>Energy per serving is out of range.</summary>
    EnergyPerServing = 1,

    /// <summary>Energy per 100 g of ingredients is implausibly high.</summary>
    EnergyDensity = 2,

    /// <summary>One line gives most of the energy.</summary>
    DominantLine = 4,

    /// <summary>A total does not fit the stored precision.</summary>
    OutOfRange = 8,
}

/// <summary>What caused a recipe's nutrition to be recalculated.</summary>
public enum NutritionTrigger
{
    Import = 0,
    Edit = 1,
    Mapping = 2,
    Version = 3,
    Admin = 4,
}

/// <summary>
/// A food group for weight yield factors (final-weight plan section 2.2; db/catalogue/cooking-yields.json).
/// </summary>
public enum YieldGroup
{
    /// <summary>No water loss or uptake: oils, sugar, flour, cheese, nuts, spices, ready sauces, canned food.</summary>
    NoChange = 0,

    /// <summary>Water, stock, broth, wine or beer used as the cooking liquid.</summary>
    CookingLiquid = 1,
    RedMeat = 2,
    Poultry = 3,
    MincedMeat = 4,
    ProcessedMeat = 5,
    Offal = 6,

    /// <summary>Fish and seafood.</summary>
    Fish = 7,
    Eggs = 8,
    Vegetables = 9,

    /// <summary>Pepper, tomato, eggplant, zucchini.</summary>
    FruitVegetables = 10,
    Potatoes = 11,
    Mushrooms = 12,
    DryBeans = 13,
    DryLentils = 14,
    DryPeas = 15,
    Rice = 16,

    /// <summary>Egg-free pasta.</summary>
    Pasta = 17,
    EggPasta = 18,
    Barley = 19,
    Buckwheat = 20,
    Millet = 21,
    Quinoa = 22,
    Oats = 23,

    /// <summary>Bulgur and couscous.</summary>
    WheatGrain = 24,
    Fruit = 25,

    /// <summary>Cornmeal, polenta, grits, semolina and similar meals cooked into porridge. Has no yield factor.</summary>
    Meal = 26,
}

/// <summary>The cooking method of an ingredient yield factor.</summary>
public enum CookingMethod
{
    Boil = 1,
    Steam = 2,

    /// <summary>Bognár codes c (stew) and s (braise): cooked in little liquid, no sauce kept.</summary>
    Braise = 3,
    PanFry = 4,
    Oven = 5,
    Grill = 6,
    DeepFry = 7,

    /// <summary>Any cooking; used by the dry-starch and fruit rows.</summary>
    Cooked = 8,

    /// <summary>Cooked or raw; used by <see cref="YieldGroup.NoChange"/>.</summary>
    Any = 9,
}

/// <summary>
/// How a recipe's final weight is estimated (final-weight plan sections 2.2 to 2.4). Values 1 to 7 use the
/// ingredient method and share their numbers with <see cref="CookingMethod"/>; 20 to 38 use one factor for
/// the whole dish; 50 to 52 are liquid dishes with no estimate.
/// </summary>
public enum DishType
{
    Boil = 1,
    Steam = 2,
    Braise = 3,
    PanFry = 4,
    Oven = 5,
    Grill = 6,
    DeepFry = 7,

    Bread = 20,
    Cake = 21,
    YeastCake = 22,
    Biscuits = 23,
    FlakyPastry = 24,
    FilledPastry = 25,
    Tart = 26,
    Cheesecake = 27,
    Pizza = 28,
    Pancakes = 29,
    Waffles = 30,
    Doughnuts = 31,
    StuffedVegetables = 32,
    StuffedLeaves = 33,
    MilkPudding = 34,
    RicePudding = 35,
    SemolinaPudding = 36,
    Jam = 37,
    NoCook = 38,

    Soup = 50,
    Stew = 51,
    Sauce = 52,
}

/// <summary>Who set a recipe's dish type or a product's yield group (final-weight plan sections 2.4 and 2.6).</summary>
public enum LabelSource
{
    Rule = 1,
    Ai = 2,
    Admin = 3,
}

/// <summary>How sure the label is. A low-confidence AI label gives no estimate.</summary>
public enum LabelConfidence
{
    Low = 1,
    High = 2,
}

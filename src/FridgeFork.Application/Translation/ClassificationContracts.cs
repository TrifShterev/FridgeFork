namespace FridgeFork.Application.Translation;

/// <summary>
/// A recipe to classify. Text may be in any language (the catalogue sends Bulgarian). <c>SourceCategory</c> is the
/// category the source database used, if any; it is a strong hint for the course. Only the first 300 characters of
/// <c>Description</c> are sent.
/// </summary>
public sealed record RecipeClassificationInput(
    string Key,
    string Title,
    string? Description,
    IReadOnlyList<string> IngredientNames,
    int StepCount,
    int? Minutes = null,
    string? SourceCategory = null);

/// <summary>
/// A suggested classification. Every value is one of the fixed codes in <see cref="ClassificationVocabulary"/>.
/// The importer stores it as Suggested; an admin confirms it in review.
/// </summary>
public sealed record RecipeClassification(string Key, string Course, string Cuisine, string Difficulty);

/// <summary>A product to classify, by its name (any language; the catalogue sends Bulgarian).</summary>
public sealed record ProductClassificationInput(string Key, string Name);

/// <summary>
/// A suggested product category (a <see cref="ClassificationVocabulary.ProductCategory"/> code) and whether the
/// product is a pantry staple that the matching engine treats as always available.
/// </summary>
public sealed record ProductClassification(string Key, string Category, bool IsPantryStaple);

/// <summary>
/// The diet traits of a product. <c>Traits</c> holds <see cref="ClassificationVocabulary.DietTrait"/> codes, each at
/// most once; an empty list means the product has none of them (for example a tomato). The codes match the names of the
/// Domain <c>ProductDietTraits</c> flags exactly, so the importer maps them 1:1.
/// </summary>
public sealed record ProductDietClassification(string Key, IReadOnlyList<string> Traits);

/// <summary>
/// A recipe to judge for the Mediterranean diet, from its title and ingredient names (Bulgarian from the catalogue).
/// <c>Cuisine</c> is the stored cuisine code, if known; it is only a hint.
/// </summary>
public sealed record RecipeDietInput(string Key, string Title, IReadOnlyList<string> IngredientNames, string? Cuisine);

/// <summary>A suggested Mediterranean flag for one recipe. The importer stores it as a suggestion; an admin confirms it.</summary>
public sealed record RecipeDietClassification(string Key, bool IsMediterranean);

/// <summary>
/// The fixed codes the classifier may return. They are stable PascalCase strings (enum-like) so they survive
/// JSON round trips. The importer maps them to the Domain enums with a 1:1 name match; the UI translates them
/// through i18n keys. Only ai-integration changes this list, and it hands every change off to domain-data.
/// </summary>
public static class ClassificationVocabulary
{
    /// <summary>Course codes: the menu builder needs Starter, Main and Dessert; Side and Drink are never menu courses.</summary>
    public static class Course
    {
        public const string Starter = "Starter";
        public const string Main = "Main";
        public const string Dessert = "Dessert";
        public const string Side = "Side";
        public const string Drink = "Drink";

        public static IReadOnlyList<string> All { get; } = [Starter, Main, Dessert, Side, Drink];
    }

    /// <summary>Difficulty codes.</summary>
    public static class Difficulty
    {
        public const string Easy = "Easy";
        public const string Medium = "Medium";
        public const string Hard = "Hard";

        public static IReadOnlyList<string> All { get; } = [Easy, Medium, Hard];
    }

    /// <summary>Product category codes: "Dairy and eggs", "Vegetables" (all fresh produce), "Meat and fish", "Pantry".</summary>
    public static class ProductCategory
    {
        public const string DairyAndEggs = "DairyAndEggs";
        public const string Vegetables = "Vegetables";
        public const string MeatAndFish = "MeatAndFish";
        public const string Pantry = "Pantry";

        public static IReadOnlyList<string> All { get; } = [DairyAndEggs, Vegetables, MeatAndFish, Pantry];
    }

    /// <summary>
    /// Product diet trait codes. They are the exact names of the Domain <c>ProductDietTraits</c> flags (without None).
    /// Lactose implies Dairy.
    /// </summary>
    public static class DietTrait
    {
        public const string Meat = "Meat";
        public const string Fish = "Fish";
        public const string Dairy = "Dairy";
        public const string Lactose = "Lactose";
        public const string Egg = "Egg";
        public const string Gluten = "Gluten";
        public const string AnimalByproduct = "AnimalByproduct";
        public const string HighCarb = "HighCarb";

        public static IReadOnlyList<string> All { get; } = [Meat, Fish, Dairy, Lactose, Egg, Gluten, AnimalByproduct, HighCarb];
    }

    /// <summary>
    /// Cuisine codes. Menus are named after the cuisine ("Italian evening"), so the list is short and fixed.
    /// International is the fallback when nothing else fits.
    /// </summary>
    public static class Cuisine
    {
        public const string Bulgarian = "Bulgarian";
        public const string Balkan = "Balkan";
        public const string Greek = "Greek";
        public const string Turkish = "Turkish";
        public const string Italian = "Italian";
        public const string French = "French";
        public const string Spanish = "Spanish";
        public const string CentralEuropean = "CentralEuropean";
        public const string EasternEuropean = "EasternEuropean";
        public const string Nordic = "Nordic";
        public const string MiddleEastern = "MiddleEastern";
        public const string Indian = "Indian";
        public const string EastAsian = "EastAsian";
        public const string SoutheastAsian = "SoutheastAsian";
        public const string Mexican = "Mexican";
        public const string American = "American";
        public const string International = "International";

        public static IReadOnlyList<string> All { get; } =
        [
            Bulgarian, Balkan, Greek, Turkish, Italian, French, Spanish, CentralEuropean, EasternEuropean,
            Nordic, MiddleEastern, Indian, EastAsian, SoutheastAsian, Mexican, American, International,
        ];

        /// <summary>
        /// The value stored in <c>Recipe.Cuisine</c> (a free lower-case string, max 40 characters; there is no Domain enum):
        /// the code lower-cased, e.g. "CentralEuropean" is stored as "centraleuropean".
        /// </summary>
        public static string ToStoredCode(string code)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(code);
            return code.ToLowerInvariant();
        }
    }
}

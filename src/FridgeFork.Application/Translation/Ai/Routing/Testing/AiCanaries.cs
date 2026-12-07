using FridgeFork.Application.Translation.ShopHints;

namespace FridgeFork.Application.Translation.Ai.Routing.Testing;

/// <summary>
/// The fixed canary fixtures of the model test: tiny, public, invented content (no user data). The expected English and Finnish
/// ingredient names let the translation tests report an advisory ingredient accuracy.
/// </summary>
public static class AiCanaries
{
    /// <summary>One short Bulgarian recipe. The ingredient list order is the order of <see cref="ExpectedIngredientsEn"/> and <see cref="ExpectedIngredientsFi"/>.</summary>
    public static RecipeTranslationSource Recipe { get; } = new(
        "canary-recipe",
        new RecipeText(
            "Салата от домати и краставици",
            "Бърза лятна салата.",
            ["домати", "краставици", "лук", "магданоз", "сол", "слънчогледово олио"],
            [
                "Нарежете доматите и краставиците на кубчета.",
                "Добавете ситно нарязания лук и магданоза.",
                "Овкусете със сол и олио и разбъркайте.",
            ]));

    public static IReadOnlyList<string> ExpectedIngredientsEn { get; } =
        ["tomatoes", "cucumbers", "onion", "parsley", "salt", "sunflower oil"];

    public static IReadOnlyList<string> ExpectedIngredientsFi { get; } =
        ["tomaatit", "kurkut", "sipuli", "persilja", "suola", "auringonkukkaöljy"];

    /// <summary>The same ingredient names as catalogue products (the product translation canary).</summary>
    public static IReadOnlyList<ProductTranslationSource> Products { get; } =
    [
        new("canary-p1", "домати", []),
        new("canary-p2", "краставици", []),
        new("canary-p3", "лук", []),
        new("canary-p4", "магданоз", []),
        new("canary-p5", "сол", []),
        new("canary-p6", "слънчогледово олио", []),
    ];

    public static UserRecipeTranslationInput UserRecipe { get; } = new(
        "Домашна лютеница",
        "Семейна рецепта за зимнината.",
        [
            new UserRecipeIngredientInput(1, "печени чушки", "добре узрели"),
            new UserRecipeIngredientInput(2, "домати", "обелени"),
            new UserRecipeIngredientInput(3, "сол", "на вкус"),
        ],
        [
            "Изпечете и обелете чушките.",
            "Смелете ги с доматите и варете на тих огън.",
            "Овкусете със сол и разлейте в буркани.",
        ]);

    public static IReadOnlyList<RecipeClassificationInput> RecipesToClassify { get; } =
    [
        new("canary-c1", "Салата от домати и краставици", "Бърза лятна салата.", ["домати", "краставици", "лук"], 3, 10),
        new("canary-c2", "Палачинки с мед", null, ["брашно", "яйца", "мляко", "мед"], 4, 25),
    ];

    public static IReadOnlyList<ProductClassificationInput> ProductsToClassify { get; } =
    [
        new("canary-k1", "домати"),
        new("canary-k2", "прясно мляко"),
        new("canary-k3", "пилешко филе"),
        new("canary-k4", "оризът басмати"),
    ];

    public static IReadOnlyList<Allergens.ProductAllergenInput> ProductsForAllergens { get; } =
    [
        new("canary-a1", "прясно мляко", "fresh milk"),
        new("canary-a2", "домати", "tomatoes"),
        new("canary-a3", "брашно", "wheat flour"),
    ];

    public static IReadOnlyList<RecipeDietInput> RecipesForDiets { get; } =
    [
        new("canary-d1", "Гръцка салата", ["домати", "краставици", "маслини", "сирене", "зехтин"], "Greek"),
        new("canary-d2", "Пилешки пържоли", ["пилешко филе", "брашно", "олио"], "Bulgarian"),
    ];

    public static IReadOnlyList<RecipeStructureInput> RecipesToStructure { get; } =
    [
        new(
            "canary-s1",
            "Tomato and cucumber salad",
            ["3 ripe tomatoes, diced", "2 cucumbers", "1 small onion", "a handful of parsley", "salt to taste", "2 tbsp sunflower oil"],
            ["Dice the vegetables.", "Mix everything and season."]),
    ];

    public static PhotoPickRequest PhotoPick { get; } = new(
        "canary-photo",
        "Tomato and cucumber salad",
        "Starter",
        [
            new PhotoCandidate("tomato-cucumber-salad", "Tomato and cucumber salad"),
            new PhotoCandidate("chocolate-cake", "Chocolate cake"),
            new PhotoCandidate("grilled-salmon", "Grilled salmon"),
        ]);

    public static ShopHintBatchRequest ShopHints { get; } = new(
        [
            new ShopHintProductInput(
                "canary-h1",
                ClassificationVocabulary.ProductCategory.Pantry,
                IsPantryStaple: true,
                new ShopHintNames("слънчогледово олио", []),
                new ShopHintNames("sunflower oil", []),
                new ShopHintNames("auringonkukkaöljy", [])),
            new ShopHintProductInput(
                "canary-h2",
                ClassificationVocabulary.ProductCategory.DairyAndEggs,
                IsPantryStaple: false,
                new ShopHintNames("прясно мляко", []),
                new ShopHintNames("fresh milk", []),
                new ShopHintNames("tuoremaito", [])),
        ],
        [TranslationLanguage.Fi]);
}

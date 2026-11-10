using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;

namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary>A recipe written by <see cref="CatalogueSeed"/>.</summary>
public sealed record SeededRecipe(Guid Id, string Slug, Guid ProductId, Guid IngredientId, int StepCount)
{
    /// <summary>The unique product name per language is "{Lang} {slug}", e.g. "en tomato-soup".</summary>
    public string ProductName(string lang) => $"{lang} product of {Slug}";
}

/// <summary>Writes small catalogue recipes straight into the database (before the API starts).</summary>
public static class CatalogueSeed
{
    /// <summary>
    /// A catalogue recipe with an ENGLISH source, as the Epicurious CSV import writes it: EN is Source, BG and FI are Draft.
    /// One ingredient and two steps, Public, classification Suggested.
    /// </summary>
    public static async Task<SeededRecipe> AddEnglishSourceRecipeAsync(
        FridgeForkDbContext db,
        string slug,
        string cuisine = "italian",
        Course course = Course.Main,
        int minutes = 30)
    {
        var now = DateTime.UtcNow;
        var productId = Guid.NewGuid();
        var recipeId = Guid.NewGuid();
        var ingredientId = Guid.NewGuid();

        db.Products.Add(new Product
        {
            Id = productId,
            Category = ProductCategory.Vegetables,
            Status = ProductStatus.Active,
            CreatedAt = now,
            UpdatedAt = now,
            Translations =
            [
                new ProductTranslation { ProductId = productId, Lang = Language.En, Name = $"en product of {slug}", Status = TranslationStatus.Source, UpdatedAt = now },
                new ProductTranslation { ProductId = productId, Lang = Language.Bg, Name = $"bg product of {slug}", Status = TranslationStatus.Draft, UpdatedAt = now },
                new ProductTranslation { ProductId = productId, Lang = Language.Fi, Name = $"fi product of {slug}", Status = TranslationStatus.Draft, UpdatedAt = now },
            ],
        });

        var step1 = Guid.NewGuid();
        var step2 = Guid.NewGuid();
        db.Recipes.Add(new Recipe
        {
            Id = recipeId,
            Slug = slug,
            Minutes = minutes,
            BaseServings = 4,
            Difficulty = Difficulty.Easy,
            Course = course,
            Cuisine = cuisine,
            ClassificationStatus = ClassificationStatus.Suggested,
            Origin = Origin.Catalogue,
            Visibility = Visibility.Public,
            CreatedAt = now,
            UpdatedAt = now,
            Translations =
            [
                new RecipeTranslation { RecipeId = recipeId, Lang = Language.En, Title = $"Recipe {slug}", Description = "Description.", Status = TranslationStatus.Source, UpdatedAt = now },
                new RecipeTranslation { RecipeId = recipeId, Lang = Language.Bg, Title = $"Рецепта {slug}", Description = "Описание.", Status = TranslationStatus.Draft, UpdatedAt = now },
                new RecipeTranslation { RecipeId = recipeId, Lang = Language.Fi, Title = $"Resepti {slug}", Description = "Kuvaus.", Status = TranslationStatus.Draft, UpdatedAt = now },
            ],
            Ingredients =
            [
                new RecipeIngredient { Id = ingredientId, RecipeId = recipeId, Position = 1, ProductId = productId, Quantity = Quantity.Of(300, Unit.Gram) },
            ],
            Steps =
            [
                new RecipeStep
                {
                    Id = step1,
                    RecipeId = recipeId,
                    Order = 1,
                    Translations =
                    [
                        new RecipeStepTranslation { RecipeStepId = step1, Lang = Language.En, Text = "Boil." },
                        new RecipeStepTranslation { RecipeStepId = step1, Lang = Language.Bg, Text = "Сварете." },
                        new RecipeStepTranslation { RecipeStepId = step1, Lang = Language.Fi, Text = "Keitä." },
                    ],
                },
                new RecipeStep
                {
                    Id = step2,
                    RecipeId = recipeId,
                    Order = 2,
                    Translations =
                    [
                        new RecipeStepTranslation { RecipeStepId = step2, Lang = Language.En, Text = "Serve." },
                        new RecipeStepTranslation { RecipeStepId = step2, Lang = Language.Bg, Text = "Сервирайте." },
                        new RecipeStepTranslation { RecipeStepId = step2, Lang = Language.Fi, Text = "Tarjoile." },
                    ],
                },
            ],
        });

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return new SeededRecipe(recipeId, slug, productId, ingredientId, 2);
    }

    /// <summary>
    /// A catalogue recipe with a BG source, an EN and an FI translation of the given states, one ingredient (its own
    /// product, whose EN name is a Draft when <paramref name="draftProductName"/>) and two steps. Classification is
    /// <c>Suggested</c> so that approving visibly confirms it.
    /// </summary>
    public static async Task<SeededRecipe> AddRecipeAsync(
        FridgeForkDbContext db,
        string slug,
        TranslationStatus en = TranslationStatus.Draft,
        TranslationStatus fi = TranslationStatus.Draft,
        string cuisine = "bulgarian",
        Course course = Course.Main,
        bool draftProductName = true,
        int minutes = 30)
    {
        var now = DateTime.UtcNow;
        var productId = Guid.NewGuid();
        var recipeId = Guid.NewGuid();
        var ingredientId = Guid.NewGuid();

        db.Products.Add(new Product
        {
            Id = productId,
            Category = ProductCategory.Vegetables,
            Status = ProductStatus.Active,
            CreatedAt = now,
            UpdatedAt = now,
            Translations =
            [
                new ProductTranslation { ProductId = productId, Lang = Language.Bg, Name = $"bg product of {slug}", Status = TranslationStatus.Source, UpdatedAt = now },
                new ProductTranslation
                {
                    ProductId = productId,
                    Lang = Language.En,
                    Name = $"en product of {slug}",
                    Status = draftProductName ? TranslationStatus.Draft : TranslationStatus.Reviewed,
                    UpdatedAt = now,
                },
                new ProductTranslation { ProductId = productId, Lang = Language.Fi, Name = $"fi product of {slug}", Status = TranslationStatus.Reviewed, UpdatedAt = now },
            ],
        });

        var step1 = Guid.NewGuid();
        var step2 = Guid.NewGuid();
        db.Recipes.Add(new Recipe
        {
            Id = recipeId,
            Slug = slug,
            Minutes = minutes,
            BaseServings = 4,
            Difficulty = Difficulty.Easy,
            Course = course,
            Cuisine = cuisine,
            ClassificationStatus = ClassificationStatus.Suggested,
            Origin = Origin.Catalogue,
            Visibility = Visibility.Public,
            CreatedAt = now,
            UpdatedAt = now,
            Translations =
            [
                new RecipeTranslation { RecipeId = recipeId, Lang = Language.Bg, Title = $"Рецепта {slug}", Description = "Описание.", Status = TranslationStatus.Source, UpdatedAt = now },
                new RecipeTranslation { RecipeId = recipeId, Lang = Language.En, Title = $"Recipe {slug}", Description = "Description.", Status = en, UpdatedAt = now },
                new RecipeTranslation { RecipeId = recipeId, Lang = Language.Fi, Title = $"Resepti {slug}", Description = "Kuvaus.", Status = fi, UpdatedAt = now },
            ],
            Ingredients =
            [
                new RecipeIngredient { Id = ingredientId, RecipeId = recipeId, Position = 1, ProductId = productId, Quantity = Quantity.Of(300, Unit.Gram) },
            ],
            Steps =
            [
                new RecipeStep
                {
                    Id = step1,
                    RecipeId = recipeId,
                    Order = 1,
                    Translations =
                    [
                        new RecipeStepTranslation { RecipeStepId = step1, Lang = Language.Bg, Text = "Нарежете." },
                        new RecipeStepTranslation { RecipeStepId = step1, Lang = Language.En, Text = "Chop." },
                        new RecipeStepTranslation { RecipeStepId = step1, Lang = Language.Fi, Text = "Pilko." },
                    ],
                },
                new RecipeStep
                {
                    Id = step2,
                    RecipeId = recipeId,
                    Order = 2,
                    Translations =
                    [
                        new RecipeStepTranslation { RecipeStepId = step2, Lang = Language.Bg, Text = "Сервирайте." },
                        new RecipeStepTranslation { RecipeStepId = step2, Lang = Language.En, Text = "Serve." },
                        new RecipeStepTranslation { RecipeStepId = step2, Lang = Language.Fi, Text = "Tarjoile." },
                    ],
                },
            ],
        });

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return new SeededRecipe(recipeId, slug, productId, ingredientId, 2);
    }
}

using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;

namespace FridgeFork.Api.IntegrationTests.ShoppingList;

/// <summary>
/// The shopping seed plus a wide catalogue for the chunking tests: one recipe ("wide") with <see cref="Products"/> distinct
/// products (more than the reader's 100 per call) and one egg, and <see cref="Fillers"/> recipes (more than the reader's
/// 12 recipes per call together with "wide") that each need one egg. An add of all of them names 13 recipes and 111
/// distinct products; nothing may be dropped.
/// </summary>
public static class WideSeed
{
    public const int Products = 110;

    public const int Fillers = 12;

    public static readonly Guid Wide = Guid.Parse("c0000000-0000-0000-0000-000000000001");

    public static Guid Filler(int index) => Guid.Parse($"c1000000-0000-0000-0000-{index:D12}");

    public static Guid WideProduct(int index) => Guid.Parse($"c2000000-0000-0000-0000-{index:D12}");

    public static async Task SeedAsync(FridgeForkDbContext db)
    {
        await ShoppingSeed.SeedAsync(db);
        var now = DateTime.UtcNow;

        var productIds = Enumerable.Range(1, Products).Select(WideProduct).ToList();
        foreach (var (id, index) in productIds.Select((id, i) => (id, i + 1)))
        {
            db.Products.Add(new Product
            {
                Id = id,
                Category = ProductCategory.Vegetables,
                IsPantryStaple = false,
                Status = ProductStatus.Active,
                CreatedAt = now,
                UpdatedAt = now,
                Translations =
                [
                    new ProductTranslation { ProductId = id, Lang = Language.Bg, Name = $"Продукт {index}", Status = TranslationStatus.Source, UpdatedAt = now },
                    new ProductTranslation { ProductId = id, Lang = Language.En, Name = $"Wide product {index}", Status = TranslationStatus.Reviewed, UpdatedAt = now },
                    new ProductTranslation { ProductId = id, Lang = Language.Fi, Name = $"Leveä tuote {index}", Status = TranslationStatus.Reviewed, UpdatedAt = now },
                ],
            });
        }

        var wideLines = productIds
            .Select((id, i) => Line(id, i + 1, Quantity.Of(1, Unit.Piece), optional: i % 3 == 0))
            .Append(Line(ShoppingSeed.Egg, Products + 1, Quantity.Of(1, Unit.Piece)))
            .ToList();
        AddRecipe(db, now, Wide, "wide-recipe", "Широка рецепта", "Wide recipe", "Leveä resepti", wideLines);

        for (var index = 1; index <= Fillers; index++)
        {
            AddRecipe(
                db,
                now,
                Filler(index),
                $"filler-{index}",
                $"Пълнител {index}",
                $"Filler {index}",
                $"Täyte {index}",
                [Line(ShoppingSeed.Egg, 1, Quantity.Of(1, Unit.Piece))]);
        }

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static RecipeIngredient Line(Guid productId, int position, Quantity quantity, bool optional = false) => new()
    {
        Id = Guid.NewGuid(),
        ProductId = productId,
        Position = position,
        // A fresh instance per row: EF Core does not let two tracked entities share one complex-type value.
        Quantity = new Quantity(quantity.Amount, quantity.AmountMax, quantity.Unit),
        IsOptional = optional,
    };

    private static void AddRecipe(
        FridgeForkDbContext db,
        DateTime now,
        Guid id,
        string slug,
        string bg,
        string en,
        string fi,
        List<RecipeIngredient> ingredients) =>
        db.Recipes.Add(new Recipe
        {
            Id = id,
            Slug = slug,
            Minutes = 30,
            BaseServings = 4,
            Difficulty = Difficulty.Easy,
            Course = Course.Main,
            Cuisine = "bulgarian",
            ClassificationStatus = ClassificationStatus.Confirmed,
            Origin = Origin.Catalogue,
            Visibility = Visibility.Public,
            CreatedAt = now,
            UpdatedAt = now,
            Translations =
            [
                new RecipeTranslation { RecipeId = id, Lang = Language.Bg, Title = bg, Description = "Описание.", Status = TranslationStatus.Source, UpdatedAt = now },
                new RecipeTranslation { RecipeId = id, Lang = Language.En, Title = en, Description = "Description.", Status = TranslationStatus.Reviewed, UpdatedAt = now },
                new RecipeTranslation { RecipeId = id, Lang = Language.Fi, Title = fi, Description = "Kuvaus.", Status = TranslationStatus.Reviewed, UpdatedAt = now },
            ],
            Ingredients = ingredients,
        });
}

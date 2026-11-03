using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;

namespace FridgeFork.Api.IntegrationTests.ShoppingList;

/// <summary>
/// The fixed catalogue the shopping-list tests run on (written straight into the database before the API starts).
/// Fixed ids keep the tests readable. Every recipe is a listed catalogue recipe (bg Source, en and fi Reviewed), with
/// titles "{English} / {Bulgarian} / {Finnish}" as below.
/// <code>
/// soup   Tomato soup / Доматена супа / Tomaattikeitto : 1 tomato 200 g, 2 salt to taste, 3 basil 3 pcs (optional)
/// pasta  Creamy pasta / Кремообразна паста / Kermapasta : 1 tomato 150 g, 2 flour 300 g, 3 milk 600 ml, 4 salt to taste
/// cake   Sponge cake / Сладкиш / Pesukakku : 1 flour 200 g, 2 flour 50 g, 3 egg 3 pcs, 4 milk 0.4 l
/// stew   Tomato stew / Яхния / Tomaattipata : 1 tomato 2 tbsp, 2 egg 1 pc
/// hideme / deleteme / purgeme : 1 tomato 100 g (recipes the lifecycle tests hide, soft-delete and hard-delete)
/// </code>
/// Products (en / bg / fi): tomato, flour, milk, egg, salt (a pantry staple), basil, sugar (its English name is an
/// unreviewed draft, so English requests show the Bulgarian name) and mystery (PendingReview).
/// </summary>
public static class ShoppingSeed
{
    public static readonly Guid Tomato = Id("a0000001");
    public static readonly Guid Flour = Id("a0000002");
    public static readonly Guid Milk = Id("a0000003");
    public static readonly Guid Egg = Id("a0000004");
    public static readonly Guid Salt = Id("a0000005");
    public static readonly Guid Basil = Id("a0000006");
    public static readonly Guid Sugar = Id("a0000007");
    public static readonly Guid Mystery = Id("a0000008");

    public static readonly Guid Soup = Id("b0000001");
    public static readonly Guid Pasta = Id("b0000002");
    public static readonly Guid Cake = Id("b0000003");
    public static readonly Guid Stew = Id("b0000004");
    public static readonly Guid HideMe = Id("b0000005");
    public static readonly Guid DeleteMe = Id("b0000006");
    public static readonly Guid PurgeMe = Id("b0000007");

    private static Guid Id(string prefix) => Guid.Parse($"{prefix}-0000-0000-0000-000000000000");

    public static async Task SeedAsync(FridgeForkDbContext db)
    {
        var now = DateTime.UtcNow;

        AddProduct(db, now, Tomato, ProductCategory.Vegetables, false, ProductStatus.Active, "Домат", "Tomato", "Tomaatti");
        AddProduct(db, now, Flour, ProductCategory.Pantry, false, ProductStatus.Active, "Брашно", "Flour", "Jauho");
        AddProduct(db, now, Milk, ProductCategory.DairyAndEggs, false, ProductStatus.Active, "Мляко", "Milk", "Maito");
        AddProduct(db, now, Egg, ProductCategory.DairyAndEggs, false, ProductStatus.Active, "Яйце", "Egg", "Kananmuna");
        AddProduct(db, now, Salt, ProductCategory.Pantry, true, ProductStatus.Active, "Сол", "Salt", "Suola");
        AddProduct(db, now, Basil, ProductCategory.Vegetables, false, ProductStatus.Active, "Босилек", "Basil", "Basilika");
        AddProduct(db, now, Sugar, ProductCategory.Pantry, false, ProductStatus.Active, "Захар", "Sugar draft", "Sokeri", enStatus: TranslationStatus.Draft);
        AddProduct(db, now, Mystery, ProductCategory.Pantry, false, ProductStatus.PendingReview, "Мистерия", "Mystery", "Mysteeri");

        AddRecipe(db, now, Soup, "tomato-soup", ("Доматена супа", "Tomato soup", "Tomaattikeitto"),
            Line(Tomato, 1, Quantity.Of(200, Unit.Gram)),
            Line(Salt, 2, Quantity.ToTaste),
            Line(Basil, 3, Quantity.Of(3, Unit.Piece), optional: true));
        AddRecipe(db, now, Pasta, "creamy-pasta", ("Кремообразна паста", "Creamy pasta", "Kermapasta"),
            Line(Tomato, 1, Quantity.Of(150, Unit.Gram)),
            Line(Flour, 2, Quantity.Of(300, Unit.Gram)),
            Line(Milk, 3, Quantity.Of(600, Unit.Millilitre)),
            Line(Salt, 4, Quantity.ToTaste));
        AddRecipe(db, now, Cake, "sponge-cake", ("Сладкиш", "Sponge cake", "Pesukakku"),
            Line(Flour, 1, Quantity.Of(200, Unit.Gram)),
            Line(Flour, 2, Quantity.Of(50, Unit.Gram)),
            Line(Egg, 3, Quantity.Of(3, Unit.Piece)),
            Line(Milk, 4, Quantity.Of(0.4m, Unit.Litre)));
        AddRecipe(db, now, Stew, "tomato-stew", ("Яхния", "Tomato stew", "Tomaattipata"),
            Line(Tomato, 1, Quantity.Of(2, Unit.Tablespoon)),
            Line(Egg, 2, Quantity.Of(1, Unit.Piece)));
        AddRecipe(db, now, HideMe, "hide-me", ("Скрий ме", "Hide me", "Piilota minut"), Line(Tomato, 1, Quantity.Of(100, Unit.Gram)));
        AddRecipe(db, now, DeleteMe, "delete-me", ("Изтрий ме", "Delete me", "Poista minut"), Line(Tomato, 1, Quantity.Of(100, Unit.Gram)));
        AddRecipe(db, now, PurgeMe, "purge-me", ("Заличи ме", "Purge me", "Tuhoa minut"), Line(Tomato, 1, Quantity.Of(100, Unit.Gram)));

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private sealed record IngredientSpec(Guid ProductId, int Position, Quantity Quantity, bool Optional);

    private static IngredientSpec Line(Guid productId, int position, Quantity quantity, bool optional = false) => new(productId, position, quantity, optional);

    private static void AddProduct(
        FridgeForkDbContext db,
        DateTime now,
        Guid id,
        ProductCategory category,
        bool staple,
        ProductStatus status,
        string bg,
        string en,
        string fi,
        TranslationStatus enStatus = TranslationStatus.Reviewed) =>
        db.Products.Add(new Product
        {
            Id = id,
            Category = category,
            IsPantryStaple = staple,
            Status = status,
            CreatedAt = now,
            UpdatedAt = now,
            Translations =
            [
                new ProductTranslation { ProductId = id, Lang = Language.Bg, Name = bg, Status = TranslationStatus.Source, UpdatedAt = now },
                new ProductTranslation { ProductId = id, Lang = Language.En, Name = en, Status = enStatus, UpdatedAt = now },
                new ProductTranslation { ProductId = id, Lang = Language.Fi, Name = fi, Status = TranslationStatus.Reviewed, UpdatedAt = now },
            ],
        });

    private static void AddRecipe(
        FridgeForkDbContext db,
        DateTime now,
        Guid id,
        string slug,
        (string Bg, string En, string Fi) titles,
        params IngredientSpec[] lines) =>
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
                new RecipeTranslation { RecipeId = id, Lang = Language.Bg, Title = titles.Bg, Description = "Описание.", Status = TranslationStatus.Source, UpdatedAt = now },
                new RecipeTranslation { RecipeId = id, Lang = Language.En, Title = titles.En, Description = "Description.", Status = TranslationStatus.Reviewed, UpdatedAt = now },
                new RecipeTranslation { RecipeId = id, Lang = Language.Fi, Title = titles.Fi, Description = "Kuvaus.", Status = TranslationStatus.Reviewed, UpdatedAt = now },
            ],
            Ingredients =
            [
                .. lines.Select(l => new RecipeIngredient
                {
                    Id = Guid.NewGuid(),
                    RecipeId = id,
                    Position = l.Position,
                    ProductId = l.ProductId,
                    // A fresh instance per row: EF Core does not let two tracked entities share one complex-type value.
                    Quantity = new Quantity(l.Quantity.Amount, l.Quantity.AmountMax, l.Quantity.Unit),
                    IsOptional = l.Optional,
                }),
            ],
        });
}

using FridgeFork.Api.IntegrationTests.Allergens;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence.Stores;

namespace FridgeFork.Api.IntegrationTests.Nutrition;

/// <summary>The reader's effective dish types and yield groups (final-weight plan section 2.5).</summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class NutritionLabelReaderTests(SqlServerFixture database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTime T0 = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    private static readonly (LabelSource Source, LabelConfidence? Confidence, bool Kept)[] Cases =
    [
        (LabelSource.Ai, LabelConfidence.Low, false),
        (LabelSource.Ai, LabelConfidence.High, true),
        (LabelSource.Rule, LabelConfidence.High, true),
        (LabelSource.Admin, null, true),
    ];

    [Fact]
    public async Task ALowConfidenceAiLabel_IsReadAsNone_AndTheOthersPass()
    {
        await database.ResetAsync(Token);
        var recipes = new List<Guid>();
        var products = new List<Guid>();
        await using (var db = database.CreateDbContext())
        {
            for (var i = 0; i < Cases.Length; i++)
            {
                var (source, confidence, _) = Cases[i];
                var product = await AllergenSeed.AddProductAsync(db, $"lbl:{i}", $"lbl{i}");
                products.Add(product);
                db.ProductNutritionProfiles.Add(new ProductNutritionProfile
                {
                    ProductId = product,
                    MatchStatus = NutritionMatchStatus.Unmatched,
                    YieldGroup = YieldGroup.Eggs,
                    YieldGroupSource = source,
                    YieldGroupConfidence = confidence,
                    UpdatedAt = T0,
                });
                var recipe = Guid.NewGuid();
                recipes.Add(recipe);
                db.Recipes.Add(Recipe(recipe, $"lbl-{i}", product, source, confidence, DishType.Bread));
            }

            await db.SaveChangesAsync(Token);
        }

        await using var read = database.CreateDbContext();
        var batch = await new NutritionInputReader(read).ReadAsync(recipes, Token);

        for (var i = 0; i < Cases.Length; i++)
        {
            var kept = Cases[i].Kept;
            batch.Recipes.Single(r => r.RecipeId == recipes[i]).DishType.ShouldBe(kept ? DishType.Bread : null, $"case {i}");
            batch.Products[products[i]].YieldGroup.ShouldBe(kept ? YieldGroup.Eggs : null, $"case {i}");
        }
    }

    [Fact]
    public async Task NegligibleWater_CarriesItsCookingLiquidGroup()
    {
        await database.ResetAsync(Token);
        Guid water;
        var recipe = Guid.NewGuid();
        await using (var db = database.CreateDbContext())
        {
            water = await AllergenSeed.AddProductAsync(db, "lbl:water", "water");
            db.ProductNutritionProfiles.Add(new ProductNutritionProfile
            {
                ProductId = water,
                MatchStatus = NutritionMatchStatus.Unmatched,
                IsNegligible = true,
                YieldGroup = YieldGroup.CookingLiquid,
                YieldGroupSource = LabelSource.Rule,
                YieldGroupConfidence = LabelConfidence.High,
                UpdatedAt = T0,
            });
            db.Recipes.Add(Recipe(recipe, "water", water, LabelSource.Rule, LabelConfidence.High, DishType.Boil));
            await db.SaveChangesAsync(Token);
        }

        await using var read = database.CreateDbContext();
        var product = (await new NutritionInputReader(read).ReadAsync([recipe], Token)).Products[water];

        product.IsNegligible.ShouldBeTrue();
        product.YieldGroup.ShouldBe(YieldGroup.CookingLiquid);
    }

    private static Recipe Recipe(Guid id, string slug, Guid product, LabelSource source, LabelConfidence? confidence, DishType dishType) => new()
    {
        Id = id,
        Slug = slug,
        Minutes = 10,
        BaseServings = 4,
        Difficulty = Difficulty.Easy,
        Course = Course.Main,
        Cuisine = "italian",
        ClassificationStatus = ClassificationStatus.Confirmed,
        Origin = Origin.Catalogue,
        Visibility = Visibility.Public,
        ContentSource = ContentSource.Gotvach,
        DishType = dishType,
        DishTypeSource = source,
        DishTypeConfidence = confidence,
        CreatedAt = T0,
        UpdatedAt = T0,
        Ingredients = [new RecipeIngredient { RecipeId = id, Position = 1, ProductId = product, Quantity = Quantity.Of(100m, Unit.Gram) }],
    };
}

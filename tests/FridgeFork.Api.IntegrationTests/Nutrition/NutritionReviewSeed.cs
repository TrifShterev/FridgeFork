using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Nutrition;

/// <summary>Foods, products in every review state and two recipes with nutrition rows, written straight into the database.</summary>
internal sealed class NutritionReviewSeed
{
    public Guid AppleFood { get; private set; }

    public Guid PearFood { get; private set; }

    public Guid RetiredFood { get; private set; }

    public Guid PieFood { get; private set; }

    public Guid Suggested { get; private set; }

    public Guid Confirmed { get; private set; }

    public Guid AiNone { get; private set; }

    public Guid AdminNone { get; private set; }

    public Guid Negligible { get; private set; }

    public Guid NoProfile { get; private set; }

    public Guid UnusableSuggested { get; private set; }

    public Guid RecipeOne { get; private set; }

    public Guid RecipeTwo { get; private set; }

    public static async Task<NutritionReviewSeed> RunAsync(FridgeForkDbContext db, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var seed = new NutritionReviewSeed();
        var fineli = new NutritionSource { Code = "fineli", Name = "Fineli", AttributionText = "Fineli", ImportedAt = now };
        var usda = new NutritionSource { Code = "usda-sr", Name = "USDA SR", AttributionText = "USDA", ImportedAt = now };
        db.NutritionSources.AddRange(fineli, usda);
        await db.SaveChangesAsync(ct);

        FoodNutrition Food(NutritionSource source, string id, string en, decimal? kcal = 52m, bool dish = false, bool retired = false) => new()
        {
            Id = Guid.NewGuid(),
            SourceId = source.Id,
            SourceFoodId = id,
            State = FoodState.Raw,
            IsDish = dish,
            IsRetired = retired,
            EnergyKcal = kcal,
            ProteinG = 0.3m,
            FatG = 0.2m,
            CarbohydrateG = 13.8m,
            ImportedAt = now,
            UpdatedAt = now,
            Names = [new FoodNutritionName { Id = Guid.NewGuid(), Lang = Language.En, Name = en }],
        };

        var apple = Food(fineli, "11", "Apple");
        apple.Portions.Add(new FoodPortion { Id = Guid.NewGuid(), Description = "KPL_M", Unit = Unit.Piece, Amount = 1, GramWeight = 150 });
        var pear = Food(usda, "22", "Pear");
        var retired = Food(fineli, "33", "Retired fruit", retired: true);
        var pie = Food(fineli, "44", "Apple pie", dish: true);
        db.FoodNutrition.AddRange(apple, pear, retired, pie);
        seed.AppleFood = apple.Id;
        seed.PearFood = pear.Id;
        seed.RetiredFood = retired.Id;
        seed.PieFood = pie.Id;

        Product Make(string ext, string en)
        {
            var p = new Product { Id = Guid.NewGuid(), ExternalId = ext, Category = ProductCategory.Vegetables, Status = ProductStatus.Active, CreatedAt = now, UpdatedAt = now };
            p.Translations.Add(new ProductTranslation { Lang = Language.En, Name = en, Status = TranslationStatus.Reviewed, UpdatedAt = now });
            p.Translations.Add(new ProductTranslation { Lang = Language.Bg, Name = en + " bg", Status = TranslationStatus.Source, UpdatedAt = now });
            return p;
        }

        var products = new[]
        {
            Make("n:suggested", "Apple"),
            Make("n:confirmed", "Pear"),
            Make("n:ainone", "Ghost"),
            Make("n:adminnone", "Void"),
            Make("n:negligible", "Salt"),
            Make("n:noprofile", "Zebra"),
            Make("n:unusable", "Retired thing"),
        };
        db.Products.AddRange(products);
        await db.SaveChangesAsync(ct);
        seed.Suggested = products[0].Id;
        seed.Confirmed = products[1].Id;
        seed.AiNone = products[2].Id;
        seed.AdminNone = products[3].Id;
        seed.Negligible = products[4].Id;
        seed.NoProfile = products[5].Id;
        seed.UnusableSuggested = products[6].Id;

        ProductNutritionProfile Profile(Guid id, Guid? food, NutritionMatchStatus status, NutritionMatchMethod? method, DateTime? reviewedAt = null, bool negligible = false, decimal? density = null, DensitySource? source = null) => new()
        {
            ProductId = id,
            FoodNutritionId = food,
            MatchStatus = status,
            MatchMethod = method,
            MatchScore = 90,
            AiConfidence = method == NutritionMatchMethod.Ai ? "low" : null,
            AiReason = method == NutritionMatchMethod.Ai ? "the fake said so" : null,
            IsNegligible = negligible,
            DensityGPerMl = density,
            DensitySource = source,
            ReviewedAt = reviewedAt,
            UpdatedAt = now,
        };

        db.ProductNutritionProfiles.AddRange(
            Profile(seed.Suggested, seed.AppleFood, NutritionMatchStatus.Suggested, NutritionMatchMethod.Exact),
            Profile(seed.Confirmed, seed.PearFood, NutritionMatchStatus.Confirmed, NutritionMatchMethod.Admin, now, density: 0.9m, source: DensitySource.Admin),
            Profile(seed.AiNone, null, NutritionMatchStatus.NoMatch, NutritionMatchMethod.Ai),
            Profile(seed.AdminNone, null, NutritionMatchStatus.NoMatch, NutritionMatchMethod.Admin, now),
            Profile(seed.Negligible, null, NutritionMatchStatus.Unmatched, null, negligible: true),
            Profile(seed.UnusableSuggested, seed.RetiredFood, NutritionMatchStatus.Suggested, NutritionMatchMethod.Fuzzy));

        var one = new Recipe { Slug = "nutrition-one", BaseServings = 2, CreatedAt = now, UpdatedAt = now };
        one.Ingredients.Add(new RecipeIngredient { ProductId = seed.Suggested, Position = 1, Quantity = Quantity.Of(2, Unit.Piece) });
        one.Ingredients.Add(new RecipeIngredient { ProductId = seed.Suggested, Position = 2, Quantity = Quantity.Of(100, Unit.Gram) });
        one.Ingredients.Add(new RecipeIngredient { ProductId = seed.Confirmed, Position = 3, Quantity = Quantity.Of(1, Unit.Piece) });
        one.Ingredients.Add(new RecipeIngredient { ProductId = seed.Negligible, Position = 4, Quantity = Quantity.Of(1, Unit.Pinch) });
        var two = new Recipe { Slug = "nutrition-two", BaseServings = 4, CreatedAt = now, UpdatedAt = now };
        two.Ingredients.Add(new RecipeIngredient { ProductId = seed.Suggested, Position = 1, Quantity = Quantity.Of(1, Unit.Piece) });
        two.Ingredients.Add(new RecipeIngredient { ProductId = seed.AiNone, Position = 2, Quantity = Quantity.Of(50, Unit.Gram) });
        db.Recipes.AddRange(one, two);
        await db.SaveChangesAsync(ct);
        seed.RecipeOne = one.Id;
        seed.RecipeTwo = two.Id;

        foreach (var recipe in new[] { one, two })
        {
            db.RecipeNutrition.Add(new RecipeNutrition
            {
                RecipeId = recipe.Id,
                CalcVersion = 1,
                InputHash = [1, 2, 3],
                Status = NutritionStatus.Low,
                BaseServings = recipe.BaseServings,
                CalculatedAt = now,
                IsStale = false,
            });
        }

        await db.SaveChangesAsync(ct);
        return seed;
    }

    public static Task<byte[]> VersionAsync(FridgeForkDbContext db, Guid productId, CancellationToken ct) =>
        db.ProductNutritionProfiles.AsNoTracking().Where(p => p.ProductId == productId).Select(p => p.RowVersion).SingleAsync(ct);
}

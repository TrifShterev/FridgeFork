using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>Direct inserts of reference foods, products, profiles and recipe lines for the nutrition stage tests.</summary>
internal static class NutritionTestSeed
{
    public static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    public static async Task<Dictionary<string, NutritionSource>> SourcesAsync(FridgeForkDbContext db, CancellationToken ct)
    {
        var sources = new[] { "fineli", "usda-sr", "ncpha" }
            .Select(code => new NutritionSource { Code = code, Name = code, AttributionText = code, ImportedAt = Now })
            .ToArray();
        db.NutritionSources.AddRange(sources);
        await db.SaveChangesAsync(ct);
        return sources.ToDictionary(s => s.Code);
    }

    public static FoodNutrition Food(
        NutritionSource source,
        string sourceFoodId,
        string? en = null,
        string? bg = null,
        string? fi = null,
        decimal? kcal = 50m,
        bool dish = false,
        bool retired = false,
        bool flagged = false,
        FoodState state = FoodState.Raw,
        params FoodPortion[] portions)
    {
        var food = new FoodNutrition
        {
            Id = Guid.NewGuid(),
            SourceId = source.Id,
            SourceFoodId = sourceFoodId,
            State = state,
            IsDish = dish,
            IsRetired = retired,
            IsEnergyFlagged = flagged,
            EnergyKcal = kcal,
            ProteinG = 1m,
            ImportedAt = Now,
            UpdatedAt = Now,
        };
        if (en is not null)
        {
            food.Names.Add(new FoodNutritionName { Id = Guid.NewGuid(), Lang = Language.En, Name = en });
        }

        if (bg is not null)
        {
            food.Names.Add(new FoodNutritionName { Id = Guid.NewGuid(), Lang = Language.Bg, Name = bg });
        }

        if (fi is not null)
        {
            food.Names.Add(new FoodNutritionName { Id = Guid.NewGuid(), Lang = Language.Fi, Name = fi });
        }

        foreach (var portion in portions)
        {
            portion.Id = Guid.NewGuid();
            food.Portions.Add(portion);
        }

        return food;
    }

    public static FoodPortion Portion(string description, Unit? unit, decimal amount, decimal grams, decimal? ml = null) =>
        new() { Description = description, Unit = unit, Amount = amount, GramWeight = grams, MillilitreVolume = ml };

    public static Product Product(string externalId, string? bg = null, string? en = null, string? fi = null, string[]? enSynonyms = null)
    {
        var product = new Product { Id = Guid.NewGuid(), ExternalId = externalId, Category = ProductCategory.Vegetables, Status = ProductStatus.Active, CreatedAt = Now, UpdatedAt = Now };
        if (bg is not null)
        {
            product.Translations.Add(new ProductTranslation { Lang = Language.Bg, Name = bg, Status = TranslationStatus.Source, UpdatedAt = Now });
        }

        if (en is not null)
        {
            product.Translations.Add(new ProductTranslation { Lang = Language.En, Name = en, Synonyms = [.. enSynonyms ?? []], Status = TranslationStatus.Reviewed, UpdatedAt = Now });
        }

        if (fi is not null)
        {
            product.Translations.Add(new ProductTranslation { Lang = Language.Fi, Name = fi, Status = TranslationStatus.Reviewed, UpdatedAt = Now });
        }

        return product;
    }

    public static ProductNutritionProfile Profile(
        Guid productId,
        Guid? foodId,
        NutritionMatchStatus status,
        NutritionMatchMethod? method = NutritionMatchMethod.Fuzzy,
        DateTime? reviewedAt = null,
        bool negligible = false,
        decimal? density = null,
        DensitySource? densitySource = null) => new()
    {
        ProductId = productId,
        FoodNutritionId = foodId,
        MatchStatus = status,
        MatchMethod = method,
        MatchScore = 70,
        IsNegligible = negligible,
        DensityGPerMl = density,
        DensitySource = densitySource,
        ReviewedAt = reviewedAt,
        UpdatedAt = Now,
    };

    /// <summary>One recipe that uses the product once per given unit (so the unit counts as "used").</summary>
    public static async Task UseAsync(FridgeForkDbContext db, Guid productId, string slug, CancellationToken ct, params Unit[] units)
    {
        var recipe = new Recipe { Slug = slug, BaseServings = 2, CreatedAt = Now, UpdatedAt = Now };
        var position = 1;
        foreach (var unit in units)
        {
            recipe.Ingredients.Add(new RecipeIngredient { ProductId = productId, Position = position++, Quantity = Quantity.Of(1, unit) });
        }

        db.Recipes.Add(recipe);
        await db.SaveChangesAsync(ct);
    }

    public static Task<ProductNutritionProfile> ProfileOfAsync(FridgeForkDbContext db, Guid productId, CancellationToken ct) =>
        db.ProductNutritionProfiles.AsNoTracking().SingleAsync(p => p.ProductId == productId, ct);
}

using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary>
/// Builders for the pure nutrition calculator tests. The reference foods mirror the worked examples of the nutrition
/// plan: Fineli-like flour (DL 55 g, tablespoon 10 g), a medium egg (55 g), a negligible salt.
/// </summary>
internal static class NutritionTestData
{
    public static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    public static readonly DateTime Stamp = new(2026, 12, 19, 10, 0, 0, DateTimeKind.Utc);

    public static NutrientValues Per100(decimal? kcal, decimal? protein = 0m, decimal? carbs = 0m, decimal? fat = 0m, decimal? fibre = 0m, decimal? sugars = 0m, decimal? salt = 0m) =>
        new(kcal, protein, carbs, fat, fibre, sugars, salt);

    public static NutritionPortionInput Dl(decimal grams) => new("DL", Unit.Millilitre, 100m, grams, 100m);

    public static NutritionPortionInput Rkl(decimal grams) => new("RKL", Unit.Tablespoon, 1m, grams, 15m);

    public static NutritionPortionInput Tl(decimal grams) => new("TL", Unit.Teaspoon, 1m, grams, 5m);

    public static NutritionPortionInput PieceOf(string description, decimal grams, decimal amount = 1m) => new(description, Unit.Piece, amount, grams, null);

    public static NutritionFoodInput Food(
        int id,
        NutrientValues per100,
        string source = "fineli",
        bool dish = false,
        bool flagged = false,
        bool retired = false,
        params NutritionPortionInput[] portions) =>
        new(Id(id), source, dish, flagged, retired, per100, portions, Stamp);

    public static NutritionProductInput Product(
        int id,
        NutritionFoodInput? food,
        NutritionMatchStatus status = NutritionMatchStatus.Confirmed,
        bool negligible = false,
        decimal? density = null,
        DensitySource? densitySource = null,
        Quantity? pack = null,
        IReadOnlyList<NutritionUnitWeightInput>? weights = null) =>
        new(Id(id), status, negligible, density, densitySource, food, weights ?? [], pack, Stamp);

    /// <summary>Flour: 342 kcal, P10 C72 F1 Fibre3 Sugars1, DL 55 g, tablespoon 10 g. Product id 1.</summary>
    public static NutritionProductInput Flour(NutritionMatchStatus status = NutritionMatchStatus.Confirmed) =>
        Product(1, Food(101, Per100(342m, 10m, 72m, 1m, 3m, 1m, 0m), "fineli", false, false, false, Dl(55m), Rkl(10m)), status);

    /// <summary>A medium egg: 142.5 kcal, medium piece 55 g (KPL_M). Product id 2.</summary>
    public static NutritionProductInput Egg(NutritionMatchStatus status = NutritionMatchStatus.Confirmed) =>
        Product(2, Food(102, Per100(142.5m, 12.5m, 0.5m, 9.5m, 0m, 0.5m, 0.37m), "fineli", false, false, false, PieceOf("KPL_M", 55m)), status);

    /// <summary>Salt: negligible, no food. Product id 3.</summary>
    public static NutritionProductInput Salt(NutritionMatchStatus status = NutritionMatchStatus.Confirmed) =>
        Product(3, null, status, negligible: true);

    public static NutritionLineInput Line(int position, NutritionProductInput product, Quantity quantity, bool optional = false) =>
        new(position, product.ProductId, quantity, optional);

    public static NutritionRecipeInput Recipe(int servings, int? finalWeight, params NutritionLineInput[] lines) =>
        new(Id(900), servings, finalWeight, lines);

    public static Dictionary<Guid, NutritionProductInput> ProductMap(params NutritionProductInput[] products) =>
        products.ToDictionary(p => p.ProductId);

    public static NutritionResult Calculate(NutritionRecipeInput recipe, params NutritionProductInput[] products) =>
        NutritionCalculator.Calculate(recipe, ProductMap(products));
}

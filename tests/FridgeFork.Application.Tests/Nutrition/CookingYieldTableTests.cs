using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary>The weight yield table of the final-weight plan: the committed file, its parser and the factor lookup.</summary>
public sealed class CookingYieldTableTests
{
    private static CookingYieldTable Committed() => CookingYieldTable.Parse(File.ReadAllText(CommittedFilePath()));

    private static string CommittedFilePath()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "FridgeFork.sln")))
            {
                return Path.Combine(directory.FullName, "db", "catalogue", "cooking-yields.json");
            }
        }

        throw new InvalidOperationException("Repository root not found above " + AppContext.BaseDirectory);
    }

    private static string Json(string ingredients = "", string dishes = "", string version = "1") =>
        $$"""{ "formatVersion": {{version}}, "ingredientFactors": [{{ingredients}}], "dishFactors": [{{dishes}}] }""";

    // ---------------------------------------------------------------- the committed file

    [Fact]
    public void TheCommittedFile_Parses_WithAllItsRows()
    {
        var table = Committed();

        table.IngredientFactors.Count.ShouldBe(88);
        table.DishFactors.Count.ShouldBe(19);
    }

    [Theory]
    [InlineData(YieldGroup.RedMeat, CookingMethod.Oven, 0.72)]
    [InlineData(YieldGroup.Potatoes, CookingMethod.DeepFry, 0.54)]
    [InlineData(YieldGroup.Rice, CookingMethod.Cooked, 2.94)]
    [InlineData(YieldGroup.Rice, CookingMethod.Boil, 2.94)] // falls back to the Cooked row
    [InlineData(YieldGroup.NoChange, CookingMethod.Any, 1.00)]
    [InlineData(YieldGroup.NoChange, CookingMethod.Oven, 1.00)] // falls back to the Any row
    [InlineData(YieldGroup.Fish, CookingMethod.Steam, 0.80)]
    public void TheCommittedFile_GivesTheIngredientFactor(YieldGroup group, CookingMethod method, double expected)
    {
        Committed().TryGetIngredientFactor(group, method, out var factor).ShouldBeTrue();

        factor.ShouldBe((decimal)expected);
    }

    [Theory]
    [InlineData(YieldGroup.Rice, CookingMethod.Any)] // an Any lookup does not use the Cooked row
    [InlineData(YieldGroup.Mushrooms, CookingMethod.Steam)]
    [InlineData(YieldGroup.MincedMeat, CookingMethod.Steam)]
    [InlineData(YieldGroup.CookingLiquid, CookingMethod.Boil)]
    [InlineData(YieldGroup.CookingLiquid, CookingMethod.Oven)]
    [InlineData(YieldGroup.CookingLiquid, CookingMethod.Cooked)]
    [InlineData(YieldGroup.CookingLiquid, CookingMethod.Any)]
    public void TheCommittedFile_HasNoIngredientFactor(YieldGroup group, CookingMethod method) =>
        Committed().TryGetIngredientFactor(group, method, out _).ShouldBeFalse();

    [Theory]
    [InlineData(YieldGroup.Eggs, CookingMethod.Braise, 0.90)]
    [InlineData(YieldGroup.Eggs, CookingMethod.Steam, 0.90)]
    [InlineData(YieldGroup.Eggs, CookingMethod.Grill, 0.91)]
    [InlineData(YieldGroup.Eggs, CookingMethod.DeepFry, 0.91)]
    [InlineData(YieldGroup.Vegetables, CookingMethod.DeepFry, 0.83)]
    [InlineData(YieldGroup.FruitVegetables, CookingMethod.Steam, 1.06)]
    [InlineData(YieldGroup.FruitVegetables, CookingMethod.DeepFry, 0.76)]
    [InlineData(YieldGroup.ProcessedMeat, CookingMethod.Steam, 0.80)]
    [InlineData(YieldGroup.RedMeat, CookingMethod.Steam, 0.65)]
    [InlineData(YieldGroup.Mushrooms, CookingMethod.DeepFry, 0.82)]
    [InlineData(YieldGroup.Poultry, CookingMethod.Steam, 0.70)]
    public void TheCommittedFile_GivesTheNearestMethodFactor(YieldGroup group, CookingMethod method, double expected)
    {
        Committed().TryGetIngredientFactor(group, method, out var factor).ShouldBeTrue();

        factor.ShouldBe((decimal)expected);
    }

    // ---------------------------------------------------------------- meal (no rows of its own)

    [Fact]
    public void Meal_HasTheNoChangeFactor_ForEveryMethod()
    {
        var table = Committed();

        foreach (var method in Enum.GetValues<CookingMethod>())
        {
            table.TryGetIngredientFactor(YieldGroup.Meal, method, out var meal).ShouldBeTrue(method.ToString());
            table.TryGetIngredientFactor(YieldGroup.NoChange, method, out var noChange).ShouldBeTrue(method.ToString());
            meal.ShouldBe(noChange, method.ToString());
            meal.ShouldBe(1.00m, method.ToString());
        }
    }

    [Fact]
    public void AMealRow_IsRefusedByTheConstructor() =>
        Should.Throw<ArgumentException>(() => new CookingYieldTable(
            [new IngredientYieldFactor(YieldGroup.Meal, CookingMethod.Any, 1.00m)],
            []));

    [Fact]
    public void AMealRow_IsAFormatExceptionInParse() =>
        Should.Throw<FormatException>(() =>
            CookingYieldTable.Parse(Json("""{ "group": "Meal", "method": "Boil", "factor": 1.0 }""")));

    [Theory]
    [InlineData(DishType.Bread, 0.90)]
    [InlineData(DishType.NoCook, 1.00)]
    public void TheCommittedFile_GivesTheDishFactor(DishType dishType, double expected)
    {
        Committed().TryGetDishFactor(dishType, out var factor).ShouldBeTrue();

        factor.ShouldBe((decimal)expected);
    }

    [Theory]
    [InlineData(DishType.Boil)]
    [InlineData(DishType.Steam)]
    [InlineData(DishType.Braise)]
    [InlineData(DishType.PanFry)]
    [InlineData(DishType.Oven)]
    [InlineData(DishType.Grill)]
    [InlineData(DishType.DeepFry)]
    [InlineData(DishType.Soup)]
    [InlineData(DishType.Stew)]
    [InlineData(DishType.Sauce)]
    public void NonDishMethodTypes_HaveNoDishFactor(DishType dishType) =>
        Committed().TryGetDishFactor(dishType, out _).ShouldBeFalse();

    // ---------------------------------------------------------------- lookup order

    [Fact]
    public void AGroupWithCookedAndAnyRows_UsesCookedForAMethod_AndAnyOnlyForAny()
    {
        var table = new CookingYieldTable(
            [
                new IngredientYieldFactor(YieldGroup.Fruit, CookingMethod.Any, 1.10m),
                new IngredientYieldFactor(YieldGroup.Fruit, CookingMethod.Cooked, 0.88m),
                new IngredientYieldFactor(YieldGroup.Fruit, CookingMethod.Oven, 0.70m),
            ],
            []);

        table.TryGetIngredientFactor(YieldGroup.Fruit, CookingMethod.Oven, out var exact).ShouldBeTrue();
        table.TryGetIngredientFactor(YieldGroup.Fruit, CookingMethod.Boil, out var cooked).ShouldBeTrue();
        table.TryGetIngredientFactor(YieldGroup.Fruit, CookingMethod.Any, out var any).ShouldBeTrue();

        exact.ShouldBe(0.70m);
        cooked.ShouldBe(0.88m);
        any.ShouldBe(1.10m);
    }

    // ---------------------------------------------------------------- parse errors

    [Fact]
    public void AMinimalValidDocument_Parses()
    {
        var table = CookingYieldTable.Parse(Json(
            """{ "group": "Fish", "method": "Oven", "factor": 0.8 }""",
            """{ "dishType": "Bread", "factor": 0.9 }"""));

        table.IngredientFactors.ShouldHaveSingleItem();
        table.DishFactors.ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{ \"formatVersion\": 1,")]
    [InlineData("null")]
    public void InvalidJson_IsAFormatException(string json) =>
        Should.Throw<FormatException>(() => CookingYieldTable.Parse(json));

    [Theory]
    [InlineData("0")]
    [InlineData("2")]
    public void AnotherFormatVersion_IsAFormatException(string version) =>
        Should.Throw<FormatException>(() => CookingYieldTable.Parse(Json(version: version)));

    [Theory]
    // unknown enum names
    [InlineData("""{ "group": "Seaweed", "method": "Oven", "factor": 0.8 }""", "")]
    [InlineData("""{ "group": "Fish", "method": "Smoke", "factor": 0.8 }""", "")]
    [InlineData("", """{ "dishType": "Souffle", "factor": 0.8 }""")]
    // integer enum values
    [InlineData("""{ "group": 7, "method": "Oven", "factor": 0.8 }""", "")]
    [InlineData("""{ "group": "Fish", "method": 5, "factor": 0.8 }""", "")]
    [InlineData("", """{ "dishType": 20, "factor": 0.8 }""")]
    // missing factor
    [InlineData("""{ "group": "Fish", "method": "Oven" }""", "")]
    [InlineData("", """{ "dishType": "Bread" }""")]
    // factor of 0 or below
    [InlineData("""{ "group": "Fish", "method": "Oven", "factor": 0 }""", "")]
    [InlineData("""{ "group": "Fish", "method": "Oven", "factor": -0.5 }""", "")]
    [InlineData("", """{ "dishType": "Bread", "factor": 0 }""")]
    [InlineData("", """{ "dishType": "Bread", "factor": -1 }""")]
    // duplicates
    [InlineData("""{ "group": "Fish", "method": "Oven", "factor": 0.8 }, { "group": "Fish", "method": "Oven", "factor": 0.7 }""", "")]
    [InlineData("", """{ "dishType": "Bread", "factor": 0.9 }, { "dishType": "Bread", "factor": 0.8 }""")]
    // dish rows for dish types that are not dish-method types
    [InlineData("", """{ "dishType": "Oven", "factor": 0.9 }""")]
    [InlineData("", """{ "dishType": "Soup", "factor": 0.9 }""")]
    public void AnInvalidRow_IsAFormatException(string ingredients, string dishes) =>
        Should.Throw<FormatException>(() => CookingYieldTable.Parse(Json(ingredients, dishes)));
}

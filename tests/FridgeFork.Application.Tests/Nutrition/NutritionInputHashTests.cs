using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using static FridgeFork.Application.Tests.Nutrition.NutritionTestData;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary>The input hash: deterministic, order-free, and sensitive to every input the calculator reads.</summary>
public sealed class NutritionInputHashTests
{
    public sealed record Scenario(NutritionRecipeInput Recipe, Dictionary<Guid, NutritionProductInput> Products)
    {
        public byte[] Hash() => NutritionInputHash.Compute(Recipe, Products);

        public Scenario WithRecipe(Func<NutritionRecipeInput, NutritionRecipeInput> change) => this with { Recipe = change(Recipe) };

        public Scenario WithProduct(int id, Func<NutritionProductInput, NutritionProductInput> change)
        {
            var copy = new Dictionary<Guid, NutritionProductInput>(Products);
            copy[Id(id)] = change(copy[Id(id)]);
            return this with { Products = copy };
        }

        public Scenario WithFood(int productId, Func<NutritionFoodInput, NutritionFoodInput> change) =>
            WithProduct(productId, p => p with { Food = change(p.Food!) });
    }

    private static Scenario Baseline()
    {
        var flour = Flour();
        var egg = Egg();
        var salt = Salt();
        var recipe = Recipe(
            4,
            null,
            Line(1, flour, Quantity.Of(2m, Unit.TeaCup)),
            Line(2, egg, Quantity.Range(2m, 3m, Unit.Piece)),
            Line(3, salt, Quantity.ToTaste),
            Line(4, flour, Quantity.Of(2m, Unit.Tablespoon), optional: true));
        return new Scenario(recipe, ProductMap(flour, egg, salt));
    }

    [Fact]
    public void Hash_Is32Bytes_AndDeterministic()
    {
        var hash = Baseline().Hash();

        hash.Length.ShouldBe(32);
        Baseline().Hash().ShouldBe(hash);
        NutritionInputHash.AreEqual(hash, Baseline().Hash()).ShouldBeTrue();
    }

    [Fact]
    public void Hash_TrailingZerosOfADecimal_DoNotMatter()
    {
        var a = Baseline().WithRecipe(r => r with { Lines = [.. r.Lines.Take(1).Select(l => l with { Quantity = Quantity.Of(1.5m, Unit.Gram) }), .. r.Lines.Skip(1)] });
        var b = Baseline().WithRecipe(r => r with { Lines = [.. r.Lines.Take(1).Select(l => l with { Quantity = Quantity.Of(1.50m, Unit.Gram) }), .. r.Lines.Skip(1)] });

        a.Hash().ShouldBe(b.Hash());

        var d1 = Baseline().WithProduct(1, p => p with { DensityGPerMl = 0.92m });
        var d2 = Baseline().WithProduct(1, p => p with { DensityGPerMl = 0.920m });
        d1.Hash().ShouldBe(d2.Hash());
    }

    public static TheoryData<string, Func<Scenario, Scenario>> Changes() => new()
    {
        { "base servings", s => s.WithRecipe(r => r with { BaseServings = 6 }) },
        { "final weight", s => s.WithRecipe(r => r with { FinalWeightGrams = 500 }) },
        { "line amount", s => s.WithRecipe(r => r with { Lines = [r.Lines[0] with { Quantity = Quantity.Of(3m, Unit.TeaCup) }, .. r.Lines.Skip(1)] }) },
        { "line amount max", s => s.WithRecipe(r => r with { Lines = [r.Lines[0], r.Lines[1] with { Quantity = Quantity.Range(2m, 4m, Unit.Piece) }, .. r.Lines.Skip(2)] }) },
        { "line unit", s => s.WithRecipe(r => r with { Lines = [r.Lines[0] with { Quantity = Quantity.Of(2m, Unit.Glass) }, .. r.Lines.Skip(1)] }) },
        { "line optional flag", s => s.WithRecipe(r => r with { Lines = [r.Lines[0] with { IsOptional = true }, .. r.Lines.Skip(1)] }) },
        { "line position", s => s.WithRecipe(r => r with { Lines = [r.Lines[0] with { Position = 9 }, .. r.Lines.Skip(1)] }) },
        { "line product", s => s.WithRecipe(r => r with { Lines = [r.Lines[0] with { ProductId = Id(2) }, .. r.Lines.Skip(1)] }) },
        { "an extra line", s => s.WithRecipe(r => r with { Lines = [.. r.Lines, new NutritionLineInput(5, Id(1), Quantity.Of(1m, Unit.Gram), false)] }) },
        { "match status", s => s.WithProduct(1, p => p with { MatchStatus = NutritionMatchStatus.Suggested }) },
        { "negligible flag", s => s.WithProduct(3, p => p with { IsNegligible = false }) },
        { "density", s => s.WithProduct(1, p => p with { DensityGPerMl = 0.5m }) },
        { "density source", s => s.WithProduct(1, p => p with { DensitySource = DensitySource.Admin }) },
        { "profile updated at", s => s.WithProduct(1, p => p with { ProfileUpdatedAt = Stamp.AddSeconds(1) }) },
        { "typical pack", s => s.WithProduct(1, p => p with { ReviewedTypicalPack = Quantity.Of(1m, Unit.Kilogram) }) },
        { "a unit weight", s => s.WithProduct(2, p => p with { UnitWeights = [new NutritionUnitWeightInput(Unit.Piece, 60m, UnitWeightSource.Admin, UnitWeightStatus.Confirmed)] }) },
        { "food id", s => s.WithFood(1, f => f with { FoodId = Id(555) }) },
        { "food source", s => s.WithFood(1, f => f with { SourceCode = "usda-sr" }) },
        { "food dish flag", s => s.WithFood(1, f => f with { IsDish = true }) },
        { "food energy flag", s => s.WithFood(1, f => f with { IsEnergyFlagged = true }) },
        { "food retired flag", s => s.WithFood(1, f => f with { IsRetired = true }) },
        { "food updated at", s => s.WithFood(1, f => f with { UpdatedAt = Stamp.AddDays(1) }) },
        { "food energy", s => s.WithFood(1, f => f with { Per100G = f.Per100G with { EnergyKcal = 343m } }) },
        { "food protein", s => s.WithFood(1, f => f with { Per100G = f.Per100G with { ProteinG = 11m } }) },
        { "food carbohydrate", s => s.WithFood(1, f => f with { Per100G = f.Per100G with { CarbohydrateG = 73m } }) },
        { "food fat", s => s.WithFood(1, f => f with { Per100G = f.Per100G with { FatG = 2m } }) },
        { "food fibre", s => s.WithFood(1, f => f with { Per100G = f.Per100G with { FibreG = null } }) },
        { "food sugars", s => s.WithFood(1, f => f with { Per100G = f.Per100G with { SugarsG = 2m } }) },
        { "food salt", s => s.WithFood(1, f => f with { Per100G = f.Per100G with { SaltG = 0.1m } }) },
        { "a portion weight", s => s.WithFood(1, f => f with { Portions = [Dl(56m), Rkl(10m)] }) },
        { "a portion removed", s => s.WithFood(1, f => f with { Portions = [Dl(55m)] }) },
        { "a portion description", s => s.WithFood(1, f => f with { Portions = [Dl(55m) with { Description = "DL2" }, Rkl(10m)] }) },
        { "food removed from the product", s => s.WithProduct(1, p => p with { Food = null }) },
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public void Hash_ChangesWhenAnInputChanges(string change, Func<Scenario, Scenario> apply)
    {
        var baseline = Baseline().Hash();

        apply(Baseline()).Hash().ShouldNotBe(baseline, change);
    }

    [Fact]
    public void Hash_IsNotAffectedByTheOrderOfLines()
    {
        var shuffled = Baseline().WithRecipe(r => r with { Lines = [.. r.Lines.Reverse()] });

        shuffled.Hash().ShouldBe(Baseline().Hash());
    }

    [Fact]
    public void Hash_IsNotAffectedByTheOrderOfPortionsOrUnitWeights()
    {
        var weights = new[]
        {
            new NutritionUnitWeightInput(Unit.Piece, 60m, UnitWeightSource.Admin, UnitWeightStatus.Confirmed),
            new NutritionUnitWeightInput(Unit.Clove, 4m, UnitWeightSource.Portion, UnitWeightStatus.Suggested),
        };
        var a = Baseline().WithProduct(1, p => p with { UnitWeights = weights }).WithFood(1, f => f with { Portions = [Dl(55m), Rkl(10m), Tl(3m)] });
        var b = Baseline().WithProduct(1, p => p with { UnitWeights = [.. weights.Reverse()] }).WithFood(1, f => f with { Portions = [Tl(3m), Rkl(10m), Dl(55m)] });

        a.Hash().ShouldBe(b.Hash());
    }

    [Fact]
    public void Hash_IgnoresProductsThatNoLineUses()
    {
        var s = Baseline();
        var withExtra = s with { Products = new Dictionary<Guid, NutritionProductInput>(s.Products) { [Id(77)] = Product(77, null) } };

        withExtra.Hash().ShouldBe(s.Hash());
    }

    [Fact]
    public void Hash_ABlankProductEntry_DiffersFromAProfiledOne()
    {
        var s = Baseline();
        var without = s with { Products = s.Products.Where(p => p.Key != Id(2)).ToDictionary(p => p.Key, p => p.Value) };

        without.Hash().ShouldNotBe(s.Hash());
    }
}

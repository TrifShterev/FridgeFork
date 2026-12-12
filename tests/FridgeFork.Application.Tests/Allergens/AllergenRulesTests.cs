using FridgeFork.Domain.Catalogue;

namespace FridgeFork.Application.Tests.Allergens;

/// <summary>Pure rules of <see cref="AllergenRules"/>: normalization, validity and the recipe aggregate.</summary>
public sealed class AllergenRulesTests
{
    [Theory]
    [InlineData(Allergen.Wheat, Allergen.Gluten | Allergen.Wheat)]
    [InlineData(Allergen.Almond, Allergen.Nuts | Allergen.Almond)]
    [InlineData(Allergen.Oats | Allergen.Rye, Allergen.Gluten | Allergen.Oats | Allergen.Rye)]
    [InlineData(Allergen.Macadamia | Allergen.Milk, Allergen.Nuts | Allergen.Macadamia | Allergen.Milk)]
    [InlineData(Allergen.Milk, Allergen.Milk)]
    [InlineData(Allergen.None, Allergen.None)]
    public void Normalize_AddsTheCategoryOfADetailBit(Allergen input, Allergen expected)
    {
        AllergenRules.Normalize(input).ShouldBe(expected);
        AllergenRules.Normalize(AllergenRules.Normalize(input)).ShouldBe(expected, "idempotent");
    }

    [Theory]
    [InlineData(Allergen.None, true)]
    [InlineData(Allergen.Milk, true)]
    [InlineData(Allergen.Gluten | Allergen.Rye, true)]
    [InlineData(Allergen.Nuts | Allergen.Walnut | Allergen.Eggs, true)]
    [InlineData(Allergen.Gluten, false)]
    [InlineData(Allergen.Nuts, false)]
    [InlineData(Allergen.Gluten | Allergen.Nuts | Allergen.Almond, false)]
    [InlineData(Allergen.Wheat, true)] // a detail bit alone is valid; Normalize adds the category
    public void IsValid_Matrix(Allergen input, bool expected) => AllergenRules.IsValid(input).ShouldBe(expected);

    [Fact]
    public void IsValid_RejectsUndefinedBits()
    {
        AllergenRules.IsValid((Allergen)(1L << 60)).ShouldBeFalse();
        AllergenRules.IsValid(Allergen.Milk | (Allergen)(1L << 14)).ShouldBeFalse();
    }

    private static readonly Guid A = new(1, 0, 0, new byte[8]);
    private static readonly Guid B = new(2, 0, 0, new byte[8]);
    private static readonly Guid C = new(3, 0, 0, new byte[8]);
    private static readonly Guid D = new(4, 0, 0, new byte[8]);

    [Fact]
    public void ForRecipe_NoIngredients_IsCompleteAndEmpty()
    {
        var result = AllergenRules.ForRecipe([]);

        result.Contains.ShouldBe(Allergen.None);
        result.IsComplete.ShouldBeTrue();
        result.Optional.ShouldBeEmpty();
        result.UncheckedProductIds.ShouldBeEmpty();
    }

    [Fact]
    public void ForRecipe_RequiredAreOred_OptionalOnlyInOptional()
    {
        var result = AllergenRules.ForRecipe(
        [
            (A, Allergen.Milk, true, false),
            (B, Allergen.Gluten | Allergen.Wheat, true, false),
            (C, Allergen.Nuts | Allergen.Walnut, true, true),
            (D, Allergen.None, true, true),
        ]);

        result.Contains.ShouldBe(Allergen.Milk | Allergen.Gluten | Allergen.Wheat);
        result.Optional.ShouldBe([(C, Allergen.Nuts | Allergen.Walnut)]);
        result.IsComplete.ShouldBeTrue();
    }

    [Fact]
    public void ForRecipe_UnconfirmedProducts_AreListedOnce_InOrder_AndTheirBitsNeverLeak()
    {
        var result = AllergenRules.ForRecipe(
        [
            (C, Allergen.Eggs, false, false),
            (A, Allergen.Milk, true, false),
            (D, Allergen.Fish, false, true),
            (C, Allergen.Eggs, false, true),
        ]);

        result.IsComplete.ShouldBeFalse();
        result.UncheckedProductIds.ShouldBe([C, D]);
        result.Contains.ShouldBe(Allergen.Milk);
        result.Optional.ShouldBeEmpty();
    }
}

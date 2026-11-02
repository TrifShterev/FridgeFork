using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Tests.Recipes;

public sealed class DietRulesTests
{
    [Theory]
    [InlineData(Diet.Vegetarian, ProductDietTraits.Meat)]
    [InlineData(Diet.Vegetarian, ProductDietTraits.Fish)]
    [InlineData(Diet.Vegan, ProductDietTraits.Meat)]
    [InlineData(Diet.Vegan, ProductDietTraits.Fish)]
    [InlineData(Diet.Vegan, ProductDietTraits.Dairy)]
    [InlineData(Diet.Vegan, ProductDietTraits.Egg)]
    [InlineData(Diet.Vegan, ProductDietTraits.AnimalByproduct)]
    [InlineData(Diet.Pescatarian, ProductDietTraits.Meat)]
    [InlineData(Diet.GlutenFree, ProductDietTraits.Gluten)]
    [InlineData(Diet.LactoseFree, ProductDietTraits.Lactose)]
    [InlineData(Diet.Keto, ProductDietTraits.HighCarb)]
    public void ExcludedTraits_RejectsEachForbiddenTrait(Diet diet, ProductDietTraits trait)
    {
        (DietRules.ExcludedTraits(diet) & trait).ShouldBe(trait);
    }

    [Fact]
    public void Compatible_RequiresEveryProductToBeClassified()
    {
        var result = DietRules.Compatible(
            [(ProductDietTraits.None, true), (ProductDietTraits.None, false)],
            isMediterranean: null);

        result.ShouldBe(Diet.None);
    }

    [Fact]
    public void Compatible_AllowsMediterraneanOnlyWhenRecipeIsMarked()
    {
        DietRules.Compatible([(ProductDietTraits.Meat, false)], true).ShouldBe(Diet.Mediterranean);
        (DietRules.Compatible([(ProductDietTraits.None, true)], false) & Diet.Mediterranean).ShouldBe(Diet.None);
    }

    [Fact]
    public void Compatible_CombinesEveryCompatibleDiet()
    {
        var result = DietRules.Compatible([(ProductDietTraits.None, true)], null);

        (result & (Diet.Vegetarian | Diet.Vegan | Diet.GlutenFree | Diet.LactoseFree | Diet.Keto | Diet.Pescatarian))
            .ShouldBe(Diet.Vegetarian | Diet.Vegan | Diet.GlutenFree | Diet.LactoseFree | Diet.Keto | Diet.Pescatarian);
        (result & Diet.Mediterranean).ShouldBe(Diet.None);
    }

    [Fact]
    public void Compatible_UsesCombinedTraitsForAllRequiredProducts()
    {
        var result = DietRules.Compatible(
            [(ProductDietTraits.Dairy, true), (ProductDietTraits.Gluten, true)],
            null);

        (result & Diet.Vegan).ShouldBe(Diet.None);
        (result & Diet.GlutenFree).ShouldBe(Diet.None);
        (result & Diet.Vegetarian).ShouldBe(Diet.Vegetarian);
        (result & Diet.LactoseFree).ShouldBe(Diet.LactoseFree);
    }
}

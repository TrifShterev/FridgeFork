using FluentValidation.Results;
using FridgeFork.Application.ShoppingList;

namespace FridgeFork.Application.Tests.ShoppingList;

/// <summary>FluentValidation rules of the shopping-list requests. Property names are the C# paths; the API camel-cases them.</summary>
public sealed class ShoppingListValidatorTests
{
    private static Guid[] Ids(int count) => [.. Enumerable.Range(1, count).Select(i => new Guid(i, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]))];

    private static string[] Properties(ValidationResult result) => [.. result.Errors.Select(e => e.PropertyName).Distinct()];

    private static ValidationResult ValidateAdd(IReadOnlyList<Guid> recipes, IReadOnlyList<Guid> products) =>
        new AddShoppingListItemsRequestValidator().Validate(new AddShoppingListItemsRequest(recipes, products));

    // ---------------------------------------------------------------- AddShoppingListItemsRequest

    [Fact]
    public void Add_Limits_AreThreeHundredRecipesAndFiveHundredProducts()
    {
        AddShoppingListItemsRequestValidator.MaxRecipes.ShouldBe(300);
        AddShoppingListItemsRequestValidator.MaxProducts.ShouldBe(500);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(12, 1)]
    [InlineData(3, 100)]
    [InlineData(0, 100)]
    public void Add_WithinTheBounds_IsValid(int recipes, int products) =>
        ValidateAdd(Ids(recipes), Ids(products)).IsValid.ShouldBeTrue();

    [Fact]
    public void Add_ARecipeLessAdd_IsTheManualCase_AndValid() => ValidateAdd([], Ids(2)).IsValid.ShouldBeTrue();

    [Fact]
    public void Add_NoProducts_IsInvalid()
    {
        var result = ValidateAdd(Ids(1), []);

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["ProductIds"]);
    }

    [Fact]
    public void Add_MoreThanFiveHundredProducts_IsInvalid()
    {
        var result = ValidateAdd(Ids(1), Ids(501));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["ProductIds"]);
    }

    [Fact]
    public void Add_MoreThanThreeHundredRecipes_IsInvalid()
    {
        var result = ValidateAdd(Ids(301), Ids(1));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["RecipeIds"]);
    }

    [Fact]
    public void Add_NullRecipeList_IsInvalid_NotACrash() =>
        new AddShoppingListItemsRequestValidator().Validate(new AddShoppingListItemsRequest(null!, Ids(1))).Errors
            .Select(e => e.PropertyName).ShouldContain("RecipeIds");

    [Fact]
    public void Add_NullProductList_IsValid_ItMeansMissingMode()
    {
        // productIds omitted with recipes: add what is missing from the fridge.
        ValidateAdd(Ids(1), null!).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void Add_NullProductList_WithoutRecipes_IsInvalid()
    {
        // productIds omitted and recipeIds empty: nothing to add.
        var result = ValidateAdd([], null!);

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["RecipeIds"]);
    }

    [Fact]
    public void Add_AnEmptyGuid_NamesItsIndex()
    {
        var withEmptyRecipe = ValidateAdd([Ids(1)[0], Guid.Empty], Ids(1));
        var withEmptyProduct = ValidateAdd([], [Ids(1)[0], Guid.Empty]);

        Properties(withEmptyRecipe).ShouldBe(["RecipeIds[1]"]);
        Properties(withEmptyProduct).ShouldBe(["ProductIds[1]"]);
    }

    [Fact]
    public void Add_DuplicateIds_AreInvalid_InEitherList()
    {
        var recipe = Ids(1)[0];
        var product = Ids(2)[1];

        Properties(ValidateAdd([recipe, recipe], [product])).ShouldBe(["RecipeIds"]);
        Properties(ValidateAdd([recipe], [product, product])).ShouldBe(["ProductIds"]);
        ValidateAdd([recipe], [product]).IsValid.ShouldBeTrue("the same id may be a recipe and a product");
    }

    [Fact]
    public void Add_ErrorMessages_AreNotEmpty()
    {
        var errors = ValidateAdd(Ids(301), Ids(501)).Errors;

        errors.ShouldNotBeEmpty();
        errors.ShouldAllBe(e => !string.IsNullOrWhiteSpace(e.ErrorMessage));
    }

    // ---------------------------------------------------------------- RemoveShoppingListItemsRequest

    private static ValidationResult ValidateRemove(IReadOnlyList<Guid> ids) =>
        new RemoveShoppingListItemsRequestValidator().Validate(new RemoveShoppingListItemsRequest(ids));

    [Fact]
    public void RemoveMany_TheLimit_IsTheDefaultListCap() =>
        RemoveShoppingListItemsRequestValidator.MaxProducts.ShouldBe(200);

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(200)]
    public void RemoveMany_OneToTwoHundredIds_IsValid(int count) => ValidateRemove(Ids(count)).IsValid.ShouldBeTrue();

    [Fact]
    public void RemoveMany_NoIds_IsInvalid() => Properties(ValidateRemove([])).ShouldBe(["ProductIds"]);

    [Fact]
    public void RemoveMany_MoreThanTwoHundredIds_IsInvalid() => Properties(ValidateRemove(Ids(201))).ShouldBe(["ProductIds"]);

    [Fact]
    public void RemoveMany_NullList_IsInvalid_NotACrash() =>
        new RemoveShoppingListItemsRequestValidator().Validate(new RemoveShoppingListItemsRequest(null!)).IsValid.ShouldBeFalse();

    [Fact]
    public void RemoveMany_AnEmptyGuid_NamesItsIndex() =>
        Properties(ValidateRemove([Ids(1)[0], Guid.Empty])).ShouldBe(["ProductIds[1]"]);

    [Fact]
    public void RemoveMany_DuplicateIds_AreInvalid()
    {
        var id = Ids(1)[0];

        Properties(ValidateRemove([id, id])).ShouldBe(["ProductIds"]);
    }

    // ---------------------------------------------------------------- the route-bound commands

    [Fact]
    public void SetChecked_NeedsAProductIdAndABody()
    {
        var validator = new SetShoppingListItemCheckedCommandValidator();

        validator.Validate(new SetShoppingListItemCheckedCommand(Ids(1)[0], new SetShoppingListItemCheckedRequest(true))).IsValid.ShouldBeTrue();
        Properties(validator.Validate(new SetShoppingListItemCheckedCommand(Guid.Empty, new SetShoppingListItemCheckedRequest(false)))).ShouldBe(["ProductId"]);
        Properties(validator.Validate(new SetShoppingListItemCheckedCommand(Ids(1)[0], null!))).ShouldBe(["Body"]);
    }

    [Fact]
    public void ItemCommand_NeedsAProductId()
    {
        var validator = new ShoppingListItemCommandValidator();

        validator.Validate(new ShoppingListItemCommand(Ids(1)[0])).IsValid.ShouldBeTrue();
        Properties(validator.Validate(new ShoppingListItemCommand(Guid.Empty))).ShouldBe(["ProductId"]);
    }
}

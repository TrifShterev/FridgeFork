using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Admin.ReviewQueue;
using FridgeFork.Application.Common;
using FridgeFork.Application.Recipes.GetRecipe;
using FridgeFork.Application.UserRecipes;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Validation;

/// <summary>
/// Regression: a single trailing line feed must not pass a single-line or code/slug rule. The rules are anchored with
/// <c>\A…\z</c>; a <c>$</c> would also match before a final newline. Each case has a valid control next to it.
/// </summary>
public sealed class TrailingLineFeedTests
{
    private static UserRecipeWriteRequest Recipe(string title) => new(
        Lang: Language.En,
        Title: title,
        Description: null,
        BaseServings: 2,
        Minutes: 10,
        PrepMinutes: null,
        CookMinutes: null,
        Difficulty: null,
        Course: null,
        Cuisine: null,
        Ingredients: [new UserRecipeIngredientRequest(Guid.NewGuid(), new QuantityDto(Unit.Gram, 10m), false, null)],
        Steps: ["Toast the bread."]);

    [Fact]
    public void UserRecipeTitle_WithATrailingLineFeed_IsRejected()
    {
        var result = new UserRecipeWriteRequestValidator().Validate(Recipe("Toast\n"));

        result.Errors.Select(e => e.PropertyName).ShouldContain("Title");
    }

    [Fact]
    public void UserRecipeTitle_Plain_IsAccepted_Control()
    {
        var result = new UserRecipeWriteRequestValidator().Validate(Recipe("Toast"));

        result.Errors.Select(e => e.PropertyName).ShouldNotContain("Title");
    }

    [Fact]
    public void ReviewQueueCuisine_WithATrailingLineFeed_IsRejected()
    {
        var request = new ReviewQueueRequest(null, null, null, null, null, "bulgarian\n", null, null);

        new ReviewQueueRequestValidator().Validate(request).Errors.Select(e => e.PropertyName).ShouldContain("Cuisine");
    }

    [Fact]
    public void ReviewQueueCuisine_Plain_IsAccepted_Control()
    {
        var request = new ReviewQueueRequest(null, null, null, null, null, "bulgarian", null, null);

        new ReviewQueueRequestValidator().Validate(request).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void AdminRecipeListCuisine_WithATrailingLineFeed_IsRejected()
    {
        // Sixteen parameters, all but Cuisine null (Q, Origin, Visibility, Course, Cuisine, Difficulty, Classification,
        // Bg/En/Fi status, Deleted, Sort, Page, PageSize and the two int? bounds).
        var request = new AdminRecipeListRequest(null, null, null, null, "bulgarian\n", null, null, null, null, null, null, null, null, null, null, null);

        new AdminRecipeListRequestValidator().Validate(request).Errors.Select(e => e.PropertyName).ShouldContain("Cuisine");
    }

    [Fact]
    public void RecipeSlug_WithATrailingLineFeed_IsRejected()
    {
        var query = new GetRecipeQuery("apple-pie\n", null);

        new GetRecipeQueryValidator().Validate(query).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void RecipeSlug_Plain_IsAccepted_Control()
    {
        new GetRecipeQueryValidator().Validate(new GetRecipeQuery("apple-pie", null)).IsValid.ShouldBeTrue();
    }
}

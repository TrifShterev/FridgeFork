using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.UserRecipes;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Tests.Validation;

/// <summary>
/// The "final weight after cooking" rule of the admin and the user recipe write requests (nutrition plan section 9): null is
/// valid (no weight, no per 100 g values), 1 through 20,000 grams is valid, anything else is rejected on its own field. The
/// requests here are otherwise empty on purpose: only the errors on the final weight are read.
/// </summary>
public sealed class FinalWeightValidatorTests
{
    private const string Field = "FinalWeightGrams";

    private static AdminRecipeWriteRequest Admin(int? finalWeight) =>
        new(4, 30, null, null, null, null, null, null, null, [], [], [], finalWeight);

    private static UserRecipeWriteRequest User(int? finalWeight) =>
        new(Language.En, "Soup", null, 4, 30, null, null, null, null, null, [], [], Visibility.Private, finalWeight);

    private static bool HasFieldError(FluentValidation.Results.ValidationResult result) =>
        result.Errors.Any(error => string.Equals(error.PropertyName, Field, StringComparison.OrdinalIgnoreCase));

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(1500)]
    [InlineData(20000)]
    public void Admin_AcceptsNullAndOneThroughTwentyThousand(int? grams) =>
        HasFieldError(new AdminRecipeWriteRequestValidator().Validate(Admin(grams))).ShouldBeFalse();

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(20001)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void Admin_RejectsZeroNegativeAndOverTwentyThousand(int grams) =>
        HasFieldError(new AdminRecipeWriteRequestValidator().Validate(Admin(grams))).ShouldBeTrue();

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(1500)]
    [InlineData(20000)]
    public void User_AcceptsNullAndOneThroughTwentyThousand(int? grams) =>
        HasFieldError(new UserRecipeWriteRequestValidator().Validate(User(grams))).ShouldBeFalse();

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(20001)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void User_RejectsZeroNegativeAndOverTwentyThousand(int grams) =>
        HasFieldError(new UserRecipeWriteRequestValidator().Validate(User(grams))).ShouldBeTrue();

    [Fact]
    public void TheLimit_IsTwentyThousand() => AdminRecipeWriteRequestValidator.MaxFinalWeightGrams.ShouldBe(20_000);
}

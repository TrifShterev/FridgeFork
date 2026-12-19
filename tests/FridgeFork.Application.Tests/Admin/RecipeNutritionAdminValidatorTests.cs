using FridgeFork.Application.Admin.Nutrition;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Admin;

/// <summary>Validators of <c>GET /admin/nutrition/recipes/{id}</c> and <c>PUT .../hidden</c>.</summary>
public sealed class RecipeNutritionAdminValidatorTests
{
    private static readonly Guid Recipe = Guid.Parse("66666666-6666-6666-6666-666666666666");

    [Fact]
    public void Query_AValidRequest_Passes() =>
        new RecipeNutritionAdminQueryValidator().Validate(new RecipeNutritionAdminQuery(Recipe, Language.En)).IsValid.ShouldBeTrue();

    [Fact]
    public void Query_AnEmptyId_IsRejected() =>
        new RecipeNutritionAdminQueryValidator().Validate(new RecipeNutritionAdminQuery(Guid.Empty, Language.En))
            .Errors.ShouldContain(e => e.PropertyName == nameof(RecipeNutritionAdminQuery.RecipeId));

    [Fact]
    public void Query_AnUnknownLanguage_IsRejected() =>
        new RecipeNutritionAdminQueryValidator().Validate(new RecipeNutritionAdminQuery(Recipe, (Language)99)).IsValid.ShouldBeFalse();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Body_HiddenTrueOrFalse_Passes(bool hidden) =>
        new SetRecipeNutritionHiddenRequestValidator().Validate(new SetRecipeNutritionHiddenRequest(hidden)).IsValid.ShouldBeTrue();

    [Fact]
    public void Body_AMissingHidden_IsRejected() =>
        new SetRecipeNutritionHiddenRequestValidator().Validate(new SetRecipeNutritionHiddenRequest(null))
            .Errors.ShouldContain(e => e.PropertyName == nameof(SetRecipeNutritionHiddenRequest.Hidden));

    [Fact]
    public void Command_AValidCommand_Passes() =>
        new SetRecipeNutritionHiddenCommandValidator().Validate(new SetRecipeNutritionHiddenCommand(Recipe, Language.Bg, new SetRecipeNutritionHiddenRequest(true))).IsValid.ShouldBeTrue();

    [Fact]
    public void Command_AnEmptyId_IsRejected() =>
        new SetRecipeNutritionHiddenCommandValidator().Validate(new SetRecipeNutritionHiddenCommand(Guid.Empty, Language.En, new SetRecipeNutritionHiddenRequest(true)))
            .Errors.ShouldContain(e => e.PropertyName == nameof(SetRecipeNutritionHiddenCommand.RecipeId));

    [Fact]
    public void Command_AMissingHidden_IsRejected_AndANullBody_Too()
    {
        var validator = new SetRecipeNutritionHiddenCommandValidator();

        validator.Validate(new SetRecipeNutritionHiddenCommand(Recipe, Language.En, new SetRecipeNutritionHiddenRequest(null))).IsValid.ShouldBeFalse();
        validator.Validate(new SetRecipeNutritionHiddenCommand(Recipe, Language.En, null!)).IsValid.ShouldBeFalse();
    }
}

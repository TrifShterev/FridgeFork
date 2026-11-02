using FridgeFork.Application.Common;
using FridgeFork.Application.Suggestions.Local.GetSuggestions;

namespace FridgeFork.Application.Tests.Validation;

public sealed class DietCodeTests
{
    [Fact]
    public void Codes_RoundTripInCanonicalOrder()
    {
        var flags = DietCodes.ToFlags(["keto", "vegetarian", "pescatarian"]);

        DietCodes.ToCodes(flags).ShouldBe(["vegetarian", "keto", "pescatarian"]);
    }

    [Theory]
    [InlineData("vegetarian", true)]
    [InlineData("VEGETARIAN", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TryParse_IsExactAndCaseSensitive(string? code, bool expected)
    {
        DietCodes.IsKnown(code).ShouldBe(expected);
    }

    [Fact]
    public void ToFlags_IgnoresUnknownAndNull()
    {
        DietCodes.ToFlags(null).ShouldBe(Domain.Recipes.Diet.None);
        DietCodes.ToFlags(["unknown", "vegan"]).ShouldBe(Domain.Recipes.Diet.Vegan);
    }

    [Fact]
    public void Validator_RejectsUnknownDuplicateAndTooManyCodes()
    {
        var validator = new SuggestionsRequestValidator();

        validator.Validate(new SuggestionsRequest { Items = [], Diets = ["vegetarian", "vegetarian"] }).IsValid.ShouldBeFalse();
        validator.Validate(new SuggestionsRequest { Items = [], Diets = ["VEGAN"] }).IsValid.ShouldBeFalse();
        validator.Validate(new SuggestionsRequest { Items = [], Diets = [.. DietCodes.All, "unknown"] }).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void Validator_AllowsNullAndEmptyDiets()
    {
        var validator = new SuggestionsRequestValidator();

        validator.Validate(new SuggestionsRequest { Items = [], Diets = null }).IsValid.ShouldBeTrue();
        validator.Validate(new SuggestionsRequest { Items = [], Diets = [] }).IsValid.ShouldBeTrue();
    }
}

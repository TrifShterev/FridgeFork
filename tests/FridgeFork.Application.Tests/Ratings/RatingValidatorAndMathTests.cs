using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Application.Ratings;

namespace FridgeFork.Application.Tests.Ratings;

/// <summary>The rating commands' validators and the one-decimal average (<see cref="RatingMath"/>).</summary>
public sealed class RatingValidatorAndMathTests
{
    private static readonly Guid Recipe = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(3, true)]
    [InlineData(5, true)]
    [InlineData(6, false)]
    [InlineData(-1, false)]
    public void RateValidator_AcceptsOnlyOneToFiveStars(int stars, bool valid)
    {
        new RateRecipeCommandValidator().Validate(new RateRecipeCommand(Recipe, stars)).IsValid.ShouldBe(valid);
    }

    [Fact]
    public void RateValidator_RejectsAnEmptyRecipeId()
    {
        new RateRecipeCommandValidator().Validate(new RateRecipeCommand(Guid.Empty, 3)).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void RemoveValidator_RejectsAnEmptyId_AndAcceptsARealOne()
    {
        var validator = new RemoveRecipeRatingCommandValidator();

        validator.Validate(new RemoveRecipeRatingCommand(Guid.Empty)).IsValid.ShouldBeFalse();
        validator.Validate(new RemoveRecipeRatingCommand(Recipe)).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData(0, 0, null)]
    [InlineData(87, 20, 4.4)]
    [InlineData(17, 4, 4.3)]
    [InlineData(13, 3, 4.3)]
    [InlineData(5, 1, 5.0)]
    [InlineData(1, 1, 1.0)]
    public void Average_RoundsToOneDecimal_HalfAwayFromZero(int sum, int count, double? expected)
    {
        RatingMath.Average(new RatingTotals(sum, count)).ShouldBe(expected);
    }

    [Fact]
    public void Dto_ClampsANegativeCount_AndCarriesMyStars()
    {
        var dto = RecipeRatingDto.From(new RatingTotals(0, -2), 4);

        dto.Average.ShouldBeNull();
        dto.Count.ShouldBe(0);
        dto.MyStars.ShouldBe(4);
    }
}

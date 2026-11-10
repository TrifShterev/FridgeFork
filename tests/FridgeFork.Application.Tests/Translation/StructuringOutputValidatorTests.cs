using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Validation;
using FridgeFork.Application.Translation.Wire;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Translation;

/// <summary>
/// The strict check of a structuring answer (AGENTS.md rule 9): row counts, codes, units, amounts, text limits and the
/// normalisation of accepted rows. Pure: no client, no database.
/// </summary>
public sealed class StructuringOutputValidatorTests
{
    private const string Key = "epi:1";

    private static RecipeStructureInput Source(params string[] lines) => new(Key, "Lemon pasta", lines, ["Boil the pasta.", "Toss with lemon."]);

    private static IngredientRowPayload Row(
        string product = "lemon",
        decimal amount = 2,
        decimal amountMax = 0,
        string unit = nameof(Unit.Tablespoon),
        bool skip = false,
        string note = "") =>
        new(product, amount, amountMax, unit, Optional: false, note, skip);

    private static RecipeStructureResultPayload Answer(IReadOnlyList<IngredientRowPayload> rows, string course = "Main", string cuisine = "Italian") =>
        new(Key, course, cuisine, "Easy", 30, 4, rows);

    private static string? Check(RecipeStructureInput source, RecipeStructureResultPayload answer) =>
        StructuringOutputValidator.CheckRecipe(source, answer, out _);

    private static StructuredIngredient Accepted(RecipeStructureInput source, IngredientRowPayload row)
    {
        var error = StructuringOutputValidator.CheckRecipe(source, Answer([row]), out var recipe);
        error.ShouldBeNull();
        return recipe!.Ingredients.Single();
    }

    [Fact]
    public void AValidAnswer_IsAccepted_WithOneRowPerLine_InOrder()
    {
        var source = Source("2 tbsp lemon juice", "1 pinch salt");

        var error = StructuringOutputValidator.CheckRecipe(source, Answer([Row("lemon juice"), Row("salt", 1, 0, nameof(Unit.Pinch))]), out var recipe);

        error.ShouldBeNull();
        recipe!.Ingredients.Select(i => i.Product).ShouldBe(["lemon juice", "salt"]);
        recipe.Key.ShouldBe(Key);
        recipe.TotalMinutes.ShouldBe(30);
    }

    [Fact]
    public void RowCountMismatch_IsRejected_NamingBothCounts()
    {
        var source = Source("2 tbsp lemon juice", "1 pinch salt");

        var error = Check(source, Answer([Row("lemon juice")]));

        error.ShouldBe("ingredients has 1 rows; the recipe has 2 lines.");
    }

    [Fact]
    public void RowCountMismatch_InABatch_BecomesAFailure_AndTheRecipeIsNotAccepted()
    {
        var source = Source("2 tbsp lemon juice", "1 pinch salt");
        var output = new RecipeStructureOutputPayload([Answer([Row("lemon juice")])]);

        var result = StructuringOutputValidator.ValidateRecipes([source], output);

        result.Items.ShouldBeEmpty();
        result.Failures.ShouldHaveSingleItem().Reason.ShouldBe(AiFailureReason.InvalidOutput);
    }

    [Fact]
    public void AnAnswerForAKeyNeverSent_IsIgnored()
    {
        var source = Source("2 tbsp lemon juice");
        var stray = new RecipeStructureResultPayload("epi:999", "Main", "Italian", "Easy", 30, 4, [Row()]);
        var output = new RecipeStructureOutputPayload([Answer([Row("lemon juice")]), stray]);

        var result = StructuringOutputValidator.ValidateRecipes([source], output);

        result.Items.Select(i => i.Key).ShouldBe([Key]);
        result.Failures.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Lunch", "Italian", "course")]
    [InlineData("Main", "Atlantis", "cuisine")]
    [InlineData("main", "Italian", "course")]           // codes are case-sensitive
    public void UnknownCourseOrCuisine_IsRejected(string course, string cuisine, string field)
    {
        var error = Check(Source("2 tbsp lemon juice"), Answer([Row("lemon juice")], course, cuisine));

        error.ShouldNotBeNull();
        error.ShouldContain(field + " '");
    }

    [Theory]
    [InlineData("Cup")]
    [InlineData("CoffeeSpoon")]          // a Bulgarian household measure, not offered for English recipes
    [InlineData("tablespoon")]           // case-sensitive
    public void AUnitOutsideTheStructuringVocabulary_IsRejected(string unit)
    {
        var error = Check(Source("2 cups flour"), Answer([Row("flour", 2, 0, unit)]));

        error.ShouldNotBeNull();
        error.ShouldContain(".unit '" + unit + "'");
    }

    [Fact]
    public void ANonSkippedRow_WithAnEmptyProduct_IsRejected()
    {
        var error = Check(Source("2 tbsp lemon juice"), Answer([Row(product: " ")]));

        error.ShouldNotBeNull();
        error.ShouldContain("product");
    }

    [Theory]
    [InlineData(nameof(Unit.Gram), 0)]
    [InlineData(nameof(Unit.Tablespoon), 0)]
    [InlineData(nameof(Unit.Piece), -1)]
    public void AMeasuredUnit_NeedsAPositiveAmount(string unit, decimal amount)
    {
        var error = Check(Source("200 g flour"), Answer([Row("flour", amount, 0, unit)]));

        error.ShouldNotBeNull();
        error.ShouldContain("amount");
    }

    [Theory]
    [InlineData(nameof(Unit.ToTaste))]
    [InlineData(nameof(Unit.Unspecified))]
    public void AmountlessUnits_DropAStrayAmount_AndAreNotRejected(string unit)
    {
        var row = Accepted(Source("salt to taste"), Row("salt", 3, 5, unit));

        row.Amount.ShouldBeNull();
        row.AmountMax.ShouldBeNull();
        row.Unit.ToString().ShouldBe(unit);
    }

    [Theory]
    [InlineData(2, 2, null)]      // equal: not a range
    [InlineData(2, 1, null)]      // below: not a range
    [InlineData(2, 0, null)]      // "none" is spelled 0
    [InlineData(2, 3, 3)]         // above: kept as the top of the range
    public void AmountMax_IsKept_OnlyWhenAboveTheAmount(int amount, int amountMax, int? expectedMax)
    {
        var row = Accepted(Source("2-3 cloves garlic"), Row("garlic", amount, amountMax, nameof(Unit.Clove)));

        row.Amount.ShouldBe(amount);
        row.AmountMax.ShouldBe(expectedMax);
    }

    [Fact]
    public void ASkippedRow_IsNormalisedToAnEmptyRow()
    {
        var row = Accepted(Source("For the sauce:"), Row(product: "For the sauce", amount: 5, amountMax: 7, unit: nameof(Unit.Gram), skip: true, note: "sauce"));

        row.Skip.ShouldBeTrue();
        row.Product.ShouldBe(string.Empty);
        row.Amount.ShouldBeNull();
        row.AmountMax.ShouldBeNull();
        row.Unit.ShouldBe(Unit.Unspecified);
        row.Optional.ShouldBeFalse();
        row.Note.ShouldBeNull();
    }

    [Fact]
    public void ASkippedRow_WithAnUnknownUnit_IsStillRejected()
    {
        var error = Check(Source("For the sauce:"), Answer([Row(product: "x", unit: "Bogus", skip: true)]));

        error.ShouldNotBeNull();
        error.ShouldContain(".unit 'Bogus'");
    }

    [Fact]
    public void TheProduct_IsTrimmed_AndLowerCased()
    {
        var row = Accepted(Source("2 tbsp Kosher Salt"), Row("  Kosher Salt  ", 2, 0, nameof(Unit.Tablespoon)));

        row.Product.ShouldBe("kosher salt");
    }

    [Fact]
    public void ANote_IsTrimmed_AndAnEmptyNoteBecomesNull()
    {
        var withNote = Accepted(Source("1 onion"), Row("onion", 1, 0, nameof(Unit.Piece), note: "  finely chopped  "));
        var withoutNote = Accepted(Source("1 onion"), Row("onion", 1, 0, nameof(Unit.Piece), note: ""));

        withNote.Note.ShouldBe("finely chopped");
        withoutNote.Note.ShouldBeNull();
    }

    [Fact]
    public void AProductLongerThanItsSourceLine_PlusSlack_IsRejected()
    {
        // The line is 3 characters; the slack is 20, so a 40-character product is invented content.
        var error = Check(Source("1 egg"), Answer([Row(new string('x', 40), 1, 0, nameof(Unit.Piece))]));

        error.ShouldNotBeNull();
        error.ShouldContain("longer than its source line");
    }
}

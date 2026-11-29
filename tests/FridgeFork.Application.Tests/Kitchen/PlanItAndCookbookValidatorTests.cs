using FluentValidation.Results;
using FridgeFork.Application.Kitchen;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Tests.Kitchen;

/// <summary>
/// The "Plan it!" / "Add to cookbook" rules: a planner entry's optional time is a time of day in whole minutes (add and
/// update), and <c>POST /me/cookbooks/recipe-entries</c> takes a recipe plus exactly one of an existing cookbook and a new one.
/// </summary>
public sealed class PlanItAndCookbookValidatorTests
{
    private static readonly Guid Recipe = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Book = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");
    private static readonly DateOnly Day = new(2026, 11, 15);

    private static ValidationResult Add(TimeOnly? time) =>
        new AddMealPlanEntryRequestValidator().Validate(
            new AddMealPlanEntryRequest(Day, MealSlot.Dinner, new KitchenTargetRequest(KitchenTargetKind.Recipe, Recipe), Time: time));

    private static ValidationResult Update(TimeOnly? time) =>
        new UpdateMealPlanEntryCommandValidator().Validate(
            new UpdateMealPlanEntryCommand(Recipe, new UpdateMealPlanEntryRequest(Day, MealSlot.Dinner, 0, null, time)));

    private static ValidationResult Cook(Guid recipe, Guid? book, NewCookbookRequest? created) =>
        new AddRecipeToCookbookRequestValidator().Validate(new AddRecipeToCookbookRequest(recipe, book, created));

    // ---------------------------------------------------------------- time

    [Theory]
    [InlineData(null)]
    [InlineData("00:00")]
    [InlineData("09:00")]
    [InlineData("19:30")]
    [InlineData("23:59")]
    public void ATimeInWholeMinutes_OrNone_IsValid(string? text)
    {
        var time = text is null ? (TimeOnly?)null : TimeOnly.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

        Add(time).IsValid.ShouldBeTrue();
        Update(time).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("18:30:15")]
    [InlineData("18:30:01")]
    [InlineData("12:00:59")]
    public void ATimeWithSeconds_IsInvalid_OnAddAndUpdate(string text)
    {
        var time = TimeOnly.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

        Add(time).Errors.ShouldContain(e => e.PropertyName == nameof(AddMealPlanEntryRequest.Time));
        Update(time).Errors.ShouldContain(e => e.PropertyName == "time");
    }

    [Fact]
    public void ATimeWithFractionalSeconds_IsInvalid()
    {
        var time = new TimeOnly(10, 15, 0, 500);

        Add(time).IsValid.ShouldBeFalse();
        Update(time).IsValid.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- add to cookbook

    [Fact]
    public void AnExistingCookbook_Alone_IsValid() => Cook(Recipe, Book, null).IsValid.ShouldBeTrue();

    [Fact]
    public void ANewCookbook_Alone_IsValid() => Cook(Recipe, null, new NewCookbookRequest("Weeknights")).IsValid.ShouldBeTrue();

    [Fact]
    public void NeitherCookbookNorNewCookbook_IsInvalid_OnCookbookId() =>
        Cook(Recipe, null, null).Errors.ShouldContain(e => e.PropertyName == "cookbookId");

    [Fact]
    public void BothCookbookAndNewCookbook_IsInvalid_OnCookbookId() =>
        Cook(Recipe, Book, new NewCookbookRequest("Weeknights")).Errors.ShouldContain(e => e.PropertyName == "cookbookId");

    [Fact]
    public void AnEmptyCookbookId_IsInvalid() => Cook(Recipe, Guid.Empty, null).IsValid.ShouldBeFalse();

    [Fact]
    public void AnEmptyRecipeId_IsInvalid() =>
        Cook(Guid.Empty, Book, null).Errors.ShouldContain(e => e.PropertyName == nameof(AddRecipeToCookbookRequest.RecipeId));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankNewName_IsInvalid_OnNewCookbookName(string name) =>
        Cook(Recipe, null, new NewCookbookRequest(name)).Errors.ShouldContain(e => e.PropertyName == "newCookbook.name");

    [Fact]
    public void ANewNameOf80Characters_IsValid_AndOf81IsNot()
    {
        Cook(Recipe, null, new NewCookbookRequest(new string('n', 80))).IsValid.ShouldBeTrue();
        Cook(Recipe, null, new NewCookbookRequest(new string('n', 81))).Errors
            .ShouldContain(e => e.PropertyName == "newCookbook.name");
    }

    [Fact]
    public void ANewDescriptionOf300Characters_IsValid_AndOf301IsNot()
    {
        Cook(Recipe, null, new NewCookbookRequest("Book", new string('d', 300))).IsValid.ShouldBeTrue();
        Cook(Recipe, null, new NewCookbookRequest("Book", new string('d', 301))).Errors
            .ShouldContain(e => e.PropertyName == "newCookbook.description");
    }
}

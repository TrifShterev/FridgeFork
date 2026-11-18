using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Kitchen;
using FridgeFork.Domain.Recipes;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Tests.Kitchen;

/// <summary>
/// The rules of the My Kitchen requests: names (1–80, trimmed, one line of plain text), descriptions (at most 300), menus
/// (1–12 items, no recipe twice), cookbooks (at most 200 entries, no target twice), meal-plan ranges and entries (dates in
/// 2000–2100, at most 100 days, servings 1–24, positions 0–10,000) and the search query (2–80 characters, a known kind).
/// </summary>
public sealed class KitchenValidatorTests
{
    private static readonly Guid Id1 = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Id2 = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly DateOnly Day = new(2026, 11, 15);

    private static ValidationResult Menu(string name, params Guid[] recipes) =>
        new KitchenMenuWriteRequestValidator().Validate(new KitchenMenuWriteRequest(
            name,
            [.. recipes.Select(r => new KitchenMenuItemRequest(r, Course.Main))]));

    private static ValidationResult Book(string name, string? description = null, params KitchenTargetRequest[] entries) =>
        new CookbookWriteRequestValidator().Validate(new CookbookWriteRequest(name, description, entries));

    private static ValidationResult Plan(AddMealPlanEntryRequest request) => new AddMealPlanEntryRequestValidator().Validate(request);

    private static AddMealPlanEntryRequest Entry(
        DateOnly? date = null,
        int? servings = null,
        int? position = null,
        KitchenTargetKind kind = KitchenTargetKind.Recipe) =>
        new(date ?? Day, MealSlot.Dinner, new KitchenTargetRequest(kind, Id1), servings, position);

    private static bool Valid(ValidationResult result) => result.IsValid;

    // ---------------------------------------------------------------- names

    [Theory]
    [InlineData("Weeknight dinners")]
    [InlineData("  Trimmed  ")]
    [InlineData("Борш и салати")]
    [InlineData("A")]
    public void Name_OneLinePlainText_IsValid(string name) => Valid(Menu(name, Id1)).ShouldBeTrue();

    [Fact]
    public void Name_Of80Characters_IsValid() => Valid(Menu(new string('n', 80), Id1)).ShouldBeTrue();

    [Fact]
    public void Name_Of81Characters_IsInvalid() => Menu(new string('n', 81), Id1).Errors.ShouldContain(e => e.PropertyName == "Name");

    [Fact]
    public void Name_Of80CharactersAfterTrimming_IsValid()
    {
        // The limit counts trimmed characters: 80 letters with padding are still 80.
        Valid(Menu("   " + new string('n', 80) + "   ", Id1)).ShouldBeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Name_BlankOrNull_IsInvalid(string? name) => Menu(name!, Id1).Errors.ShouldContain(e => e.PropertyName == "Name");

    [Theory]
    [InlineData("Line one\nLine two")]
    [InlineData("Tab\there")]
    [InlineData("Bidi ‮trick")]
    [InlineData("<b>markup</b> is text but control chars are not\u0007")]
    public void Name_MultiLineOrControlCharacters_IsInvalid(string name) => Valid(Menu(name, Id1)).ShouldBeFalse();

    [Fact]
    public void Name_WithTrailingLineFeed_IsInvalid()
    {
        // The pattern is anchored with \A and \z so "Ana\n" cannot pass as one line.
        Valid(Menu("Ana\n", Id1)).ShouldBeFalse();
    }

    // ---------------------------------------------------------------- descriptions

    [Fact]
    public void Description_Of300Characters_IsValid() => Valid(Book("Book", new string('d', 300))).ShouldBeTrue();

    [Fact]
    public void Description_Of301Characters_IsInvalid() =>
        Book("Book", new string('d', 301)).Errors.ShouldContain(e => e.PropertyName == "Description");

    [Fact]
    public void Description_MayHaveLineFeeds() => Valid(Book("Book", "First line\nSecond line")).ShouldBeTrue();

    [Fact]
    public void Description_Null_IsValid() => Valid(Book("Book", null)).ShouldBeTrue();

    // ---------------------------------------------------------------- menus: 1-12 items, no duplicates

    [Fact]
    public void Menu_OneItem_IsValid() => Valid(Menu("Solo", Id1)).ShouldBeTrue();

    [Fact]
    public void Menu_TwelveItems_IsValid() => Valid(Menu("Full", Enumerable.Range(1, 12).Select(i => new Guid(i, 0, 0, new byte[8])).ToArray())).ShouldBeTrue();

    [Fact]
    public void Menu_ThirteenItems_IsInvalid() =>
        Menu("Too many", Enumerable.Range(1, 13).Select(i => new Guid(i, 0, 0, new byte[8])).ToArray())
            .Errors.ShouldContain(e => e.PropertyName == "Items");

    [Fact]
    public void Menu_NoItems_IsInvalid() => Menu("Empty").Errors.ShouldContain(e => e.PropertyName == "Items");

    [Fact]
    public void Menu_TheSameRecipeTwice_IsInvalid() => Valid(Menu("Twice", Id1, Id1)).ShouldBeFalse();

    [Fact]
    public void Menu_UnknownCourse_IsInvalid()
    {
        var result = new KitchenMenuWriteRequestValidator().Validate(new KitchenMenuWriteRequest(
            "Odd", [new KitchenMenuItemRequest(Id1, (Course)99)]));

        result.IsValid.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- cookbooks: at most 200 entries, no duplicates

    [Fact]
    public void Cookbook_TwoHundredEntries_IsValid()
    {
        var entries = Enumerable.Range(1, 200).Select(i => new KitchenTargetRequest(KitchenTargetKind.Recipe, new Guid(i, 0, 0, new byte[8]))).ToArray();

        Valid(Book("Big", null, entries)).ShouldBeTrue();
    }

    [Fact]
    public void Cookbook_201Entries_IsInvalid()
    {
        var entries = Enumerable.Range(1, 201).Select(i => new KitchenTargetRequest(KitchenTargetKind.Recipe, new Guid(i, 0, 0, new byte[8]))).ToArray();

        Book("Too big", null, entries).Errors.ShouldContain(e => e.PropertyName == "Entries");
    }

    [Fact]
    public void Cookbook_SameTargetTwice_IsInvalid() =>
        Valid(Book("Dupes", null, new KitchenTargetRequest(KitchenTargetKind.Recipe, Id1), new KitchenTargetRequest(KitchenTargetKind.Recipe, Id1))).ShouldBeFalse();

    [Fact]
    public void Cookbook_SameIdOfDifferentKinds_IsValid() =>
        Valid(Book("Mixed", null, new KitchenTargetRequest(KitchenTargetKind.Recipe, Id1), new KitchenTargetRequest(KitchenTargetKind.CustomMenu, Id1))).ShouldBeTrue();

    [Fact]
    public void Cookbook_EmptyIsValid() => Valid(Book("Empty")).ShouldBeTrue();

    [Fact]
    public void Cookbook_UnknownTargetKind_IsInvalid() =>
        Valid(Book("Unknown", null, new KitchenTargetRequest((KitchenTargetKind)42, Id1))).ShouldBeFalse();

    // ---------------------------------------------------------------- ranges: from <= to, at most 100 days inclusive

    [Fact]
    public void Range_OneHundredDaysInclusive_IsValid() =>
        new MealPlanRangeValidator().Validate(new MealPlanRange(Day, Day.AddDays(99))).IsValid.ShouldBeTrue();

    [Fact]
    public void Range_OneHundredAndOneDays_IsInvalid() =>
        new MealPlanRangeValidator().Validate(new MealPlanRange(Day, Day.AddDays(100))).IsValid.ShouldBeFalse();

    [Fact]
    public void Range_ToBeforeFrom_IsInvalid() =>
        new MealPlanRangeValidator().Validate(new MealPlanRange(Day, Day.AddDays(-1))).IsValid.ShouldBeFalse();

    [Fact]
    public void Range_SingleDay_IsValid() =>
        new MealPlanRangeValidator().Validate(new MealPlanRange(Day, Day)).IsValid.ShouldBeTrue();

    // ---------------------------------------------------------------- dates: 2000-01-01 .. 2100-12-31

    [Theory]
    [InlineData(2000, 1, 1, true)]
    [InlineData(1999, 12, 31, false)]
    [InlineData(2100, 12, 31, true)]
    [InlineData(2101, 1, 1, false)]
    public void Entry_DatesAreBoundedTo2000And2100(int y, int m, int d, bool valid) =>
        Plan(Entry(date: new DateOnly(y, m, d))).IsValid.ShouldBe(valid);

    // ---------------------------------------------------------------- servings 1-24 or null; position 0-10000 or null

    [Theory]
    [InlineData(1, true)]
    [InlineData(24, true)]
    [InlineData(0, false)]
    [InlineData(25, false)]
    public void Entry_ServingsAre1To24(int servings, bool valid) => Plan(Entry(servings: servings)).IsValid.ShouldBe(valid);

    [Fact]
    public void Entry_NullServingsMeansTheRecipesOwn() => Plan(Entry(servings: null)).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData(0, true)]
    [InlineData(10_000, true)]
    [InlineData(-1, false)]
    [InlineData(10_001, false)]
    public void Entry_PositionIs0To10000(int position, bool valid) => Plan(Entry(position: position)).IsValid.ShouldBe(valid);

    [Fact]
    public void Entry_NullPositionAppends() => Plan(Entry(position: null)).IsValid.ShouldBeTrue();

    [Fact]
    public void Entry_UnknownSlot_IsInvalid() =>
        Plan(new AddMealPlanEntryRequest(Day, (MealSlot)9, new KitchenTargetRequest(KitchenTargetKind.Recipe, Id1))).IsValid.ShouldBeFalse();

    [Fact]
    public void Entry_UnknownTargetKind_IsInvalid() => Plan(Entry(kind: (KitchenTargetKind)7)).IsValid.ShouldBeFalse();

    [Fact]
    public void UpdateEntry_PositionAndServingsAreBounded()
    {
        var validator = new UpdateMealPlanEntryCommandValidator();

        validator.Validate(new UpdateMealPlanEntryCommand(Id1, new UpdateMealPlanEntryRequest(Day, MealSlot.Lunch, 10_001, null)))
            .Errors.ShouldContain(e => e.PropertyName == "position");
        validator.Validate(new UpdateMealPlanEntryCommand(Id1, new UpdateMealPlanEntryRequest(Day, MealSlot.Lunch, 0, 25)))
            .Errors.ShouldContain(e => e.PropertyName == "servings");
        validator.Validate(new UpdateMealPlanEntryCommand(Id1, new UpdateMealPlanEntryRequest(Day, MealSlot.Lunch, 0, null)))
            .IsValid.ShouldBeTrue();
    }

    // ---------------------------------------------------------------- search: q 2-80 characters, known kind

    [Theory]
    [InlineData("so")]
    [InlineData("  so  ")]
    [InlineData("Борш")]
    public void Search_TwoCharactersOrMore_IsValid(string q) =>
        new KitchenSearchQueryValidator().Validate(new KitchenSearchQuery(q, null)).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData("s")]
    [InlineData(" s ")]
    [InlineData("")]
    [InlineData(null)]
    public void Search_LessThanTwoCharacters_IsInvalid(string? q) =>
        new KitchenSearchQueryValidator().Validate(new KitchenSearchQuery(q, null)).IsValid.ShouldBeFalse();

    [Fact]
    public void Search_EightyCharacters_IsValid() =>
        new KitchenSearchQueryValidator().Validate(new KitchenSearchQuery(new string('q', 80), null)).IsValid.ShouldBeTrue();

    [Fact]
    public void Search_EightyOneCharacters_IsInvalid() =>
        new KitchenSearchQueryValidator().Validate(new KitchenSearchQuery(new string('q', 81), null)).IsValid.ShouldBeFalse();

    [Fact]
    public void Search_UnknownKind_IsInvalid() =>
        new KitchenSearchQueryValidator().Validate(new KitchenSearchQuery("soup", (KitchenSearchKind)99)).IsValid.ShouldBeFalse();

    [Theory]
    [InlineData(KitchenSearchKind.Recipes)]
    [InlineData(KitchenSearchKind.Menus)]
    [InlineData(KitchenSearchKind.Cookbooks)]
    public void Search_KnownKinds_AreValid(KitchenSearchKind kind) =>
        new KitchenSearchQueryValidator().Validate(new KitchenSearchQuery("soup", kind)).IsValid.ShouldBeTrue();

    [Fact]
    public void Search_ControlCharacters_AreInvalid() =>
        new KitchenSearchQueryValidator().Validate(new KitchenSearchQuery("so\nup", null)).IsValid.ShouldBeFalse();

    // ---------------------------------------------------------------- command validators: ids are required

    [Fact]
    public void Commands_NeedAnId()
    {
        new KitchenMenuIdCommandValidator().Validate(new KitchenMenuIdCommand(Guid.Empty)).IsValid.ShouldBeFalse();
        new CookbookIdCommandValidator().Validate(new CookbookIdCommand(Guid.Empty)).IsValid.ShouldBeFalse();
        new MealPlanEntryIdCommandValidator().Validate(new MealPlanEntryIdCommand(Guid.Empty)).IsValid.ShouldBeFalse();
        new KitchenMenuIdCommandValidator().Validate(new KitchenMenuIdCommand(Id1)).IsValid.ShouldBeTrue();
    }
}

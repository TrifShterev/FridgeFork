using FluentValidation.Results;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Admin.Translations;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Tests.Validation;

/// <summary>Rules of the sign-in and admin review requests. Property names are C# paths (or the overridden JSON names).</summary>
public sealed class AdminValidatorTests
{
    private static readonly Guid Recipe1 = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Recipe2 = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");

    private static string[] Properties(ValidationResult result) => [.. result.Errors.Select(e => e.PropertyName).Distinct()];

    private static List<Guid> Ids(int count) => [.. Enumerable.Range(1, count).Select(i => new Guid(i, 0, 0, new byte[8]))];

    // ---------------------------------------------------------------- LoginRequest

    [Fact]
    public void Login_Valid() =>
        new LoginRequestValidator().Validate(new LoginRequest("cook@example.com", "whatever-it-is", "turnstile-token")).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData("", "pw", "tok", "Email")]
    [InlineData("not-an-email", "pw", "tok", "Email")]
    [InlineData("a@b.co", "", "tok", "Password")]
    [InlineData("a@b.co", "pw", "", "TurnstileToken")]
    public void Login_Invalid_NamesTheField(string email, string password, string token, string property)
    {
        var result = new LoginRequestValidator().Validate(new LoginRequest(email, password, token));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldContain(property);
    }

    [Fact]
    public void Login_RejectsOverlongValues()
    {
        var tooLongEmail = new string('a', LoginRequestValidator.MaxEmailLength) + "@example.com";
        var tooLongPassword = new string('p', LoginRequestValidator.MaxPasswordLength + 1);
        var tooLongToken = new string('t', LoginRequestValidator.MaxTurnstileTokenLength + 1);

        var result = new LoginRequestValidator().Validate(new LoginRequest(tooLongEmail, tooLongPassword, tooLongToken));

        Properties(result).ShouldBe(["Email", "Password", "TurnstileToken"], ignoreOrder: true);
    }

    [Fact]
    public void Login_DoesNotApplyPasswordStrengthRules() =>
        // Strength rules apply when a password is set, never at sign-in.
        new LoginRequestValidator().Validate(new LoginRequest("a@b.co", "x", "tok")).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData("123456", true)]
    [InlineData("000000", true)]
    [InlineData("12345", false)]
    [InlineData("1234567", false)]
    [InlineData("12345a", false)]
    [InlineData("", false)]
    [InlineData("123 456", false)]
    public void TwoFactorCode_MustBeSixDigits(string code, bool valid) =>
        new TwoFactorCodeRequestValidator().Validate(new TwoFactorCodeRequest("challenge", code)).IsValid.ShouldBe(valid);

    // ---------------------------------------------------------------- ApprovalRequest

    private static ApprovalRequest Selection(IReadOnlyList<Guid>? ids = null, IReadOnlyList<Language>? langs = null, int expected = 2) =>
        new(ApprovalScope.Selection, langs ?? [Language.En], ids ?? [Recipe1, Recipe2], null, expected);

    private static ValidationResult Approve(ApprovalRequest request) => new ApproveRequestValidator().Validate(request);

    [Fact]
    public void Approve_Selection_Valid() => Approve(Selection()).IsValid.ShouldBeTrue();

    [Fact]
    public void Approve_Filter_Valid() =>
        Approve(new ApprovalRequest(ApprovalScope.Filter, [Language.En, Language.Fi], null,
            new ApprovalFilterDto(Course.Main, "bulgarian", ClassificationStatus.Suggested, "супа"), 10)).IsValid.ShouldBeTrue();

    [Fact]
    public void Approve_All_Valid() =>
        Approve(new ApprovalRequest(ApprovalScope.All, [Language.Fi], null, null, 123)).IsValid.ShouldBeTrue();

    [Fact]
    public void Approve_NeedsALanguage() => Properties(Approve(Selection(langs: []))).ShouldContain("langs");

    [Fact]
    public void Approve_BulgarianIsAValidTarget_BecauseEnglishSourceRecipesHaveBulgarianDrafts() =>
        Approve(Selection(langs: [Language.Bg])).IsValid.ShouldBeTrue();

    [Fact]
    public void Approve_RejectsDuplicateLanguages() => Properties(Approve(Selection(langs: [Language.En, Language.En]))).ShouldContain("langs");

    [Fact]
    public void Approve_Selection_NeedsRecipeIds() => Properties(Approve(Selection(ids: []))).ShouldContain("recipeIds");

    [Fact]
    public void Approve_Selection_RejectsDuplicateIds() => Properties(Approve(Selection(ids: [Recipe1, Recipe1]))).ShouldContain("recipeIds");

    [Fact]
    public void Approve_Selection_RejectsAnEmptyId() => Properties(Approve(Selection(ids: [Guid.Empty]))).ShouldContain("recipeIds[0]");

    [Fact]
    public void Approve_Selection_AllowsUpTo500_NotMore()
    {
        Approve(Selection(ids: Ids(500), expected: 500)).IsValid.ShouldBeTrue();
        Properties(Approve(Selection(ids: Ids(501), expected: 501))).ShouldContain("recipeIds");
    }

    [Fact]
    public void Approve_Selection_MustNotCarryAFilter() =>
        Properties(Approve(Selection() with { Filter = new ApprovalFilterDto(null, null, null, null) })).ShouldContain("filter");

    [Fact]
    public void Approve_Filter_NeedsAFilter_AndNoIds()
    {
        Properties(Approve(new ApprovalRequest(ApprovalScope.Filter, [Language.En], null, null, 1))).ShouldContain("filter");
        Properties(Approve(new ApprovalRequest(ApprovalScope.Filter, [Language.En], [Recipe1], new ApprovalFilterDto(null, null, null, null), 1)))
            .ShouldContain("recipeIds");
    }

    [Fact]
    public void Approve_All_TakesNeitherIdsNorFilter()
    {
        Properties(Approve(new ApprovalRequest(ApprovalScope.All, [Language.En], [Recipe1], null, 1))).ShouldContain("recipeIds");
        Properties(Approve(new ApprovalRequest(ApprovalScope.All, [Language.En], null, new ApprovalFilterDto(null, null, null, null), 1)))
            .ShouldContain("filter");
    }

    [Theory]
    [InlineData("Bulgarian")]
    [InlineData("two words")]
    [InlineData("-leading")]
    [InlineData("under_score")]
    public void Approve_Filter_RejectsABadCuisineCode(string cuisine)
    {
        var result = Approve(new ApprovalRequest(ApprovalScope.Filter, [Language.En], null, new ApprovalFilterDto(null, cuisine, null, null), 1));

        Properties(result).ShouldContain("filter.cuisine");
    }

    [Fact]
    public void Approve_Filter_RejectsAnUnknownCourse()
    {
        var result = Approve(new ApprovalRequest(ApprovalScope.Filter, [Language.En], null, new ApprovalFilterDto((Course)99, null, null, null), 1));

        Properties(result).ShouldContain("filter.course");
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1_000_000, true)]
    [InlineData(1_000_001, false)]
    public void Approve_ExpectedCount_IsBounded(int expected, bool valid) =>
        Approve(new ApprovalRequest(ApprovalScope.All, [Language.En], null, null, expected)).IsValid.ShouldBe(valid);

    [Fact]
    public void Approve_RejectsAnUnknownScope() =>
        Properties(Approve(new ApprovalRequest((ApprovalScope)7, [Language.En], null, null, 1))).ShouldContain("scope");

    [Fact]
    public void Unapprove_SelectionIsCappedAt90()
    {
        var validator = new UnapproveRequestValidator();

        validator.Validate(new UnapproveCommand(Selection(ids: Ids(90), expected: 90))).IsValid.ShouldBeTrue();
        validator.Validate(new UnapproveCommand(Selection(ids: Ids(91), expected: 91))).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void Preview_UsesTheCapOfItsAction()
    {
        var validator = new ApprovalPreviewRequestValidator();

        validator.Validate(new ApprovalPreviewRequest(ApprovalAction.Approve, ApprovalScope.Selection, [Language.En], Ids(91), null)).IsValid.ShouldBeTrue();
        validator.Validate(new ApprovalPreviewRequest(ApprovalAction.Unapprove, ApprovalScope.Selection, [Language.En], Ids(91), null)).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void UndoBatch_NeedsAnId()
    {
        new UndoBatchRequestValidator().Validate(new UndoBatchRequest(Guid.Empty)).IsValid.ShouldBeFalse();
        new UndoBatchRequestValidator().Validate(new UndoBatchRequest(Guid.NewGuid())).IsValid.ShouldBeTrue();
    }

    // ---------------------------------------------------------------- SaveTranslationCommand

    private static SaveTranslationCommand Save(
        string title = "Tomato soup",
        string? description = "Warm and red.",
        IReadOnlyList<StepTextDto>? steps = null,
        IReadOnlyList<IngredientNoteDto>? notes = null,
        IReadOnlyList<ProductNameDto>? names = null,
        Language lang = Language.En,
        bool approve = false) =>
        new(Recipe1, lang, "\"AAAAAAAAD6E\"", new SaveTranslationRequest(title, description, steps, notes, names, approve));

    private static ValidationResult Validate(SaveTranslationCommand command) => new SaveTranslationCommandValidator().Validate(command);

    [Fact]
    public void Save_Valid() =>
        Validate(Save(
            steps: [new StepTextDto(1, "Chop.\nBoil."), new StepTextDto(2, "Serve.")],
            notes: [new IngredientNoteDto(Guid.NewGuid(), "ripe"), new IngredientNoteDto(Guid.NewGuid(), null)],
            names: [new ProductNameDto(Guid.NewGuid(), "Tomato")],
            approve: true)).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData(Language.Bg)]
    [InlineData(Language.En)]
    [InlineData(Language.Fi)]
    public void Save_AnyDefinedLanguage_PassesTheValidator(Language lang) =>
        // Which language is the recipe's source (not editable here) depends on the stored recipe: the handler decides
        // (AdminRecipeSourceLanguageTests), so the validator only checks that the language exists.
        Validate(Save(lang: lang)).IsValid.ShouldBeTrue();

    [Fact]
    public void Save_UndefinedLanguage_IsRejected() => Properties(Validate(Save(lang: (Language)99))).ShouldContain("Lang");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Save_TitleIsRequired(string title) => Properties(Validate(Save(title: title))).ShouldContain("title");

    [Fact]
    public void Save_TitleLength_IsCapped()
    {
        Validate(Save(title: new string('t', SaveTranslationCommandValidator.MaxTitleLength))).IsValid.ShouldBeTrue();
        Properties(Validate(Save(title: new string('t', SaveTranslationCommandValidator.MaxTitleLength + 1)))).ShouldContain("title");
    }

    [Theory]
    [InlineData("two\nlines")]
    [InlineData("tab\there")]
    [InlineData("bell\u0007")]
    [InlineData("bidi‮text")]
    public void Save_TitleIsOnePlainTextLine(string title) => Properties(Validate(Save(title: title))).ShouldContain("title");

    [Fact]
    public void Save_DescriptionMayHaveLineFeeds_ButNoControlOrBidiCharacters()
    {
        Validate(Save(description: "a\nb")).IsValid.ShouldBeTrue();
        Properties(Validate(Save(description: "a\tb"))).ShouldContain("description");
        Properties(Validate(Save(description: "a⁦b"))).ShouldContain("description");
        Properties(Validate(Save(description: new string('d', SaveTranslationCommandValidator.MaxDescriptionLength + 1)))).ShouldContain("description");
    }

    [Fact]
    public void Save_MarkupIsPlainText_NotRejected() =>
        // Rule 8: text is stored and rendered as plain text, so angle brackets are harmless and allowed.
        Validate(Save(title: "Soup <b>bold</b>", description: "<script>alert(1)</script>")).IsValid.ShouldBeTrue();

    [Fact]
    public void Save_StepOrders_MustBeUnique_AndInRange()
    {
        Properties(Validate(Save(steps: [new StepTextDto(1, "a"), new StepTextDto(1, "b")]))).ShouldContain("steps");
        Properties(Validate(Save(steps: [new StepTextDto(0, "a")]))).ShouldContain("steps[0].Order");
        Properties(Validate(Save(steps: [new StepTextDto(1001, "a")]))).ShouldContain("steps[0].Order");
    }

    [Fact]
    public void Save_StepText_IsRequired_AndCapped()
    {
        Properties(Validate(Save(steps: [new StepTextDto(1, " ")]))).ShouldContain("steps[0].Text");
        Properties(Validate(Save(steps: [new StepTextDto(1, new string('s', SaveTranslationCommandValidator.MaxStepLength + 1))]))).ShouldContain("steps[0].Text");
    }

    [Fact]
    public void Save_ANullStep_IsRejected_NotACrash() => Validate(Save(steps: [null!])).IsValid.ShouldBeFalse();

    [Fact]
    public void Save_IngredientNotes_AreBounded_AndMustBeUniquePerLine()
    {
        var line = Guid.NewGuid();
        Properties(Validate(Save(notes: [new IngredientNoteDto(line, "a"), new IngredientNoteDto(line, "b")]))).ShouldContain("ingredientNotes");
        Properties(Validate(Save(notes: [new IngredientNoteDto(Guid.Empty, "a")]))).ShouldContain("ingredientNotes[0].IngredientId");
        Properties(Validate(Save(notes: [new IngredientNoteDto(line, new string('n', SaveTranslationCommandValidator.MaxNoteLength + 1))])))
            .ShouldContain("ingredientNotes[0].Note");
        Properties(Validate(Save(notes: [new IngredientNoteDto(line, "two\nlines")]))).ShouldContain("ingredientNotes[0].Note");
    }

    [Fact]
    public void Save_ABlankNote_IsAllowed_ItDeletesTheNote() =>
        Validate(Save(notes: [new IngredientNoteDto(Guid.NewGuid(), "")])).IsValid.ShouldBeTrue();

    [Fact]
    public void Save_ProductNames_AreBounded_AndMustBeUniquePerProduct()
    {
        var product = Guid.NewGuid();
        Properties(Validate(Save(names: [new ProductNameDto(product, "a"), new ProductNameDto(product, "b")]))).ShouldContain("productNames");
        Properties(Validate(Save(names: [new ProductNameDto(product, "")]))).ShouldContain("productNames[0].Name");
        Properties(Validate(Save(names: [new ProductNameDto(product, new string('n', SaveTranslationCommandValidator.MaxProductNameLength + 1))])))
            .ShouldContain("productNames[0].Name");
    }

    [Fact]
    public void Save_CapsEachListAt100Items()
    {
        var steps = Enumerable.Range(1, SaveTranslationCommandValidator.MaxItems + 1).Select(i => new StepTextDto(i, "s")).ToList();

        Properties(Validate(Save(steps: steps))).ShouldContain("steps");
    }

    // ---------------------------------------------------------------- the classification edit

    [Theory]
    [InlineData("bulgarian", true)]
    [InlineData("middle-eastern", true)]
    [InlineData("", false)]
    [InlineData("Bulgarian", false)]
    [InlineData("a b", false)]
    public void Classification_CuisineIsALowerCaseCode(string cuisine, bool valid) =>
        new ConfirmClassificationCommandValidator()
            .Validate(new ConfirmClassificationCommand(Recipe1, new ConfirmClassificationRequest(Course.Main, cuisine)))
            .IsValid.ShouldBe(valid);
}

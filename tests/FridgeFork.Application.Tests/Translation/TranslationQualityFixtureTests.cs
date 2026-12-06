using System.Text.RegularExpressions;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai.Routing.Testing;
using FridgeFork.Application.Translation.Validation;
using FridgeFork.Application.Translation.Wire;

namespace FridgeFork.Application.Tests.Translation;

/// <summary>
/// Translation-quality fixtures for CI (no AI call): hand-written BG to EN and FI answers go through the real output validators
/// and the ingredient scorer. They pin what a good answer looks like (counts and order kept, numbers and units kept, Finnish
/// characters and compound words intact) and that the common bad answers are rejected or scored low.
/// </summary>
public sealed partial class TranslationQualityFixtureTests
{
    private static readonly RecipeText Bg = new(
        "Палачинки с мляко и яйца",
        "Класически палачинки за закуска.",
        ["брашно", "мляко", "яйца", "сол", "слънчогледово олио"],
        [
            "Смесете 200 г брашно, 2 яйца и 400 мл мляко.",
            "Добавете 1 ч.л. сол и разбъркайте до гладка смес.",
            "Пържете по 2 минути от всяка страна на 180 °C.",
        ]);

    private static readonly string[] ExpectedEn = ["flour", "milk", "eggs", "salt", "sunflower oil"];
    private static readonly string[] ExpectedFi = ["jauho", "maito", "munat", "suola", "auringonkukkaöljy"];

    private static RecipeTextPayload En(
        string? title = null, string? description = null, string[]? ingredients = null, string[]? steps = null) =>
        new(
            "r1",
            title ?? "Pancakes with milk and eggs",
            description ?? "Classic pancakes for breakfast.",
            ingredients ?? ExpectedEn,
            steps ??
            [
                "Mix 200 g flour, 2 eggs and 400 ml milk.",
                "Add 1 tsp salt and stir until the batter is smooth.",
                "Fry for 2 minutes on each side at 180 °C.",
            ]);

    private static RecipeTextPayload Fi(
        string? title = null, string? description = null, string[]? ingredients = null, string[]? steps = null) =>
        new(
            "r1",
            title ?? "Lettuja maidolla ja kananmunilla",
            description ?? "Perinteiset lätyt aamiaiseksi.",
            ingredients ?? ExpectedFi,
            steps ??
            [
                "Sekoita 200 g jauhoja, 2 kananmunaa ja 400 ml maitoa.",
                "Lisää 1 tl suolaa ja sekoita tasaiseksi taikinaksi.",
                "Paista 2 minuuttia kummaltakin puolelta 180 °C:ssa.",
            ]);

    private static (string? Error, RecipeText? Text) Check(RecipeTextPayload payload)
    {
        var error = TranslationOutputValidator.CheckRecipe(Bg, payload, out var text);
        return (error, text);
    }

    [GeneratedRegex(@"\d+(?:[.,]\d+)?")]
    private static partial Regex Number();

    private static string[] Numbers(IEnumerable<string> texts) => [.. texts.SelectMany(t => Number().Matches(t).Select(m => m.Value))];

    // Good answers ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("en")]
    [InlineData("fi")]
    public void AGoodTranslation_IsAccepted_WithCountAndOrderKept_AndAScorerOfOne(string language)
    {
        var (error, text) = Check(language == "en" ? En() : Fi());

        error.ShouldBeNull();
        text!.IngredientNames.Count.ShouldBe(Bg.IngredientNames.Count);
        text.Steps.Count.ShouldBe(Bg.Steps.Count);
        AiIngredientAccuracy.Score(language == "en" ? ExpectedEn : ExpectedFi, text.IngredientNames).ShouldBe(1d);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fi")]
    public void AGoodTranslation_KeepsEveryNumber(string language)
    {
        var (_, text) = Check(language == "en" ? En() : Fi());

        Numbers(text!.Steps).ShouldBe(Numbers(Bg.Steps));
    }

    [Fact]
    public void AGoodTranslation_KeepsTheMetricUnitsAndTheDegreeSign()
    {
        foreach (var payload in new[] { En(), Fi() })
        {
            var all = string.Join(' ', payload.Steps);
            all.ShouldContain("200 g");
            all.ShouldContain("400 ml");
            all.ShouldContain("180 °C");
        }
    }

    [Fact]
    public void Finnish_CharactersAndCompoundWords_AreIntact()
    {
        var (error, text) = Check(Fi());

        error.ShouldBeNull();
        text!.IngredientNames[4].ShouldBe("auringonkukkaöljy");
        text.Title.ShouldContain("kananmunilla");
        text.Steps[2].ShouldContain("°C:ssa");
        string.Concat(text.Steps).ShouldContain("ä", Case.Insensitive);
        text.Description!.ShouldContain("lätyt");
        // The scorer treats a model that dropped the diacritics as the same word (advisory, never a failure).
        AiIngredientAccuracy.Match("auringonkukkaöljy", "auringonkukkaoljy").ShouldBe(1d);
    }

    [Fact]
    public void Finnish_ASplitCompound_ScoresAsAPartialMatchOnly()
    {
        AiIngredientAccuracy.Match("auringonkukkaöljy", "auringonkukka öljy").ShouldBe(0d);
        AiIngredientAccuracy.Match("kananmunat", "munat").ShouldBe(0.5d);
    }

    // Bad answers: structure -------------------------------------------------------------------------------------------------

    [Fact]
    public void ADroppedIngredient_IsRejected()
    {
        var (error, text) = Check(En(ingredients: ["flour", "milk", "eggs", "salt"]));

        error.ShouldNotBeNull();
        error.ShouldContain("ingredients");
        text.ShouldBeNull();
    }

    [Fact]
    public void AnExtraStep_IsRejected() =>
        Check(En(steps: [.. En().Steps, "Serve with jam."])).Error.ShouldNotBeNull().ShouldContain("steps");

    [Fact]
    public void AnEmptyTitle_IsRejected() =>
        Check(En(title: " ")).Error.ShouldNotBeNull().ShouldContain("title");

    [Fact]
    public void ADescriptionAppearingFromNowhere_IsRejected()
    {
        var source = Bg with { Description = null };

        TranslationOutputValidator.CheckRecipe(source, En(), out _).ShouldNotBeNull().ShouldContain("description");
    }

    [Fact]
    public void InjectedLongContent_IsRejected_ByTheExpansionLimit()
    {
        var injected = En(steps: [new string('x', 900), En().Steps[1], En().Steps[2]]);

        Check(injected).Error.ShouldNotBeNull().ShouldContain("times longer");
    }

    [Fact]
    public void ALineBreakOrControlCharacter_InASingleLineField_IsRejected()
    {
        var withBreak = En(title: "Pancakes\nwith milk");

        Check(withBreak).Error.ShouldNotBeNull();
    }

    [Fact]
    public void TheIngredientOrder_IsNotCheckedByTheValidator_ButTheScorerCatchesASwap()
    {
        var swapped = En(ingredients: ["milk", "flour", "eggs", "salt", "sunflower oil"]);

        var (error, text) = Check(swapped);

        error.ShouldBeNull();
        AiIngredientAccuracy.Score(ExpectedEn, text!.IngredientNames).ShouldBe(0.6d);
    }

    // Bad answers: scored low ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("en")]
    [InlineData("fi")]
    public void WrongProductNames_AreCaughtByTheScorer(string language)
    {
        var wrong = language == "en"
            ? new[] { "potatoes", "carrots", "beef", "pepper", "butter" }
            : ["perunat", "porkkanat", "naudanliha", "pippuri", "voi"];
        var (error, text) = Check(language == "en" ? En(ingredients: wrong) : Fi(ingredients: wrong));

        error.ShouldBeNull();
        AiIngredientAccuracy.Score(language == "en" ? ExpectedEn : ExpectedFi, text!.IngredientNames).ShouldBeLessThan(0.2d);
    }

    [Fact]
    public void AMostlyRightAnswer_ScoresBetweenTheExtremes()
    {
        var (_, text) = Check(En(ingredients: ["flour", "milk", "egg yolks", "salt", "oil"]));

        var score = AiIngredientAccuracy.Score(ExpectedEn, text!.IngredientNames);

        score.ShouldBeGreaterThan(0.5d);
        score.ShouldBeLessThan(1d);
    }

    [Fact]
    public void ADroppedNumber_IsVisibleToTheNumberCheck_EvenThoughTheValidatorAcceptsIt()
    {
        // The validators check structure and size, not numbers: the model test and the benchmark report number preservation separately.
        var dropped = En(steps: ["Mix flour, 2 eggs and 400 ml milk.", En().Steps[1], En().Steps[2]]);

        var (error, text) = Check(dropped);

        error.ShouldBeNull();
        Numbers(text!.Steps).ShouldNotBe(Numbers(Bg.Steps));
    }

    // The user-recipe answer -----------------------------------------------------------------------------------------------

    private static readonly UserRecipeText Sent = new(
        "Палачинки",
        "Бързи палачинки.",
        [new UserRecipeNoteText(1, "мляко", "400 мл, топло"), new UserRecipeNoteText(3, "яйца", "2 големи")],
        ["Смесете всичко.", "Пържете 2 минути."]);

    private static UserRecipeLanguagePayload Lang(string code, string[]? notes = null, string[]? steps = null) =>
        new(
            code,
            code == "en" ? "Pancakes" : "Lätyt",
            code == "en" ? "Quick pancakes." : "Nopeat lätyt.",
            notes ?? (code == "en" ? ["400 ml, warm", "2 large"] : ["400 ml, lämmintä", "2 isoa"]),
            steps ?? (code == "en" ? ["Mix everything.", "Fry for 2 minutes."] : ["Sekoita kaikki.", "Paista 2 minuuttia."]));

    [Fact]
    public void AUserRecipeAnswer_WithBothLanguages_IsAccepted_AndFinnishTextSurvives()
    {
        var answer = new UserRecipeOutputPayload("bg", [Lang("en"), Lang("fi")]);

        var error = UserRecipeOutputValidator.CheckAnswer(Sent, answer, out var code, out var source, out var translations);

        error.ShouldBeNull();
        code.ShouldBe("bg");
        source.ShouldBe(TranslationLanguage.Bg);
        translations.Count.ShouldBe(2);
        var fi = translations.Single(t => t.Language == TranslationLanguage.Fi);
        fi.Title.ShouldBe("Lätyt");
        fi.IngredientNotes[1].ShouldBe("400 ml, lämmintä");
        fi.IngredientNotes[3].ShouldBe("2 isoa");
        fi.StepTexts[1].ShouldBe("Paista 2 minuuttia.");
    }

    [Fact]
    public void AUserRecipeAnswer_WithAMissingLanguage_OrADroppedNote_IsRejected()
    {
        UserRecipeOutputValidator.CheckAnswer(Sent, new UserRecipeOutputPayload("bg", [Lang("en")]), out _, out _, out _).ShouldNotBeNull();
        UserRecipeOutputValidator.CheckAnswer(
            Sent,
            new UserRecipeOutputPayload("bg", [Lang("en"), Lang("fi", notes: ["400 ml, lämmintä"])]),
            out _, out _, out _).ShouldNotBeNull().ShouldContain("fi");
    }

    [Fact]
    public void AnUnsupportedDetectedLanguage_IsReportedWithoutTranslations()
    {
        var error = UserRecipeOutputValidator.CheckAnswer(Sent, new UserRecipeOutputPayload("de", []), out var code, out var source, out var translations);

        error.ShouldBeNull();
        code.ShouldBe("de");
        source.ShouldBeNull();
        translations.ShouldBeEmpty();
    }
}

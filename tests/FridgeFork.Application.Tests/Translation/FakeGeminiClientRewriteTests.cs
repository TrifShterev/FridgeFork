using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Application.Translation.Prompts;
using FridgeFork.Application.Translation.Validation;
using FridgeFork.Application.Translation.Wire;
using FridgeFork.Infrastructure.Ai.Fake;
using Microsoft.Extensions.Logging.Abstractions;
using static FridgeFork.Application.Tests.Translation.RewriteTestData;

namespace FridgeFork.Application.Tests.Translation;

public sealed class FakeGeminiClientRewriteTests
{
    private static FakeGeminiClient NewFake() => new(TranslationGlossary.Default, NullLogger<FakeGeminiClient>.Instance);

    private static RecipeRewriteSource[] TypicalRecipes() =>
    [
        Source("full"),
        SourceWithoutDescription("no-description"),
        new("one-word", "Чай", null, ["чай"], ["Запарете."]),
        new(
            "multi-line",
            "Палачинки",
            "Класически палачинки за закуска.",
            ["брашно", "яйца", "мляко"],
            [
                "Разбийте 2 яйца с 250 мл мляко.\nДобавете 150 г брашно и разбъркайте до гладка смес.",
                "Изпечете на загрята тиган по 1,5 минути от всяка страна, докато се зачервят.",
                "Сервирайте с мед или конфитюр.",
            ]),
        new(
            "numbers",
            "Печено пиле на 200°C",
            "Печено 90 минути.",
            ["пиле", "картофи"],
            [
                "Загрейте фурната на 200°C за 15 минути преди да сложите пилето вътре.",
                "Запечете пилето за 90 минути, като го обръщате на всеки 30 минути.",
                "Оставете да почине 10 минути преди да го нарежете на порции за гостите.",
            ]),
    ];

    // ---- Rewrite / Unrewrite ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("Нарежете доматите и краставиците.")]
    [InlineData("Печете 25 минути при 180°C.")]
    [InlineData("едно\nдве думи\nтри и още")]
    [InlineData("a  b   c")] // repeated spaces
    [InlineData("Една")]
    public void Unrewrite_UndoesRewrite(string text)
    {
        var rewritten = FakeGeminiClient.Rewrite(text);

        rewritten.ShouldStartWith(FakeGeminiClient.RewriteMarker);
        FakeGeminiClient.Unrewrite(rewritten).ShouldBe(text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Rewrite_LeavesEmptyTextEmpty(string text) =>
        FakeGeminiClient.Rewrite(text).ShouldBe(text);

    [Fact]
    public void Unrewrite_LeavesUnmarkedTextAlone() =>
        FakeGeminiClient.Unrewrite("не е пренаписано").ShouldBe("не е пренаписано");

    [Fact]
    public void Rewrite_KeepsEveryNumber()
    {
        var text = "Печете 25 минути при 180°C и добавете 1,5 ч.л. сол.";

        RewriteOutputValidator.Numbers(FakeGeminiClient.Rewrite(text))
            .ShouldBe(RewriteOutputValidator.Numbers(text), ignoreOrder: true);
    }

    // ---- the fake as a model ---------------------------------------------------------------------------------

    [Fact]
    public async Task FakeRewrite_OfTypicalRecipes_PassesTheValidator()
    {
        var rewriter = new RecipeRewriter(NewFake());

        var result = await rewriter.RewriteAsync(TypicalRecipes());

        result.Failures.ShouldBeEmpty();
        result.Items.Count.ShouldBe(TypicalRecipes().Length);
    }

    [Fact]
    public async Task FakeRewrite_RoundTripsThroughTheRewriter()
    {
        var rewriter = new RecipeRewriter(NewFake());
        var sources = TypicalRecipes();

        var result = await rewriter.RewriteAsync(sources);

        foreach (var source in sources)
        {
            var rewritten = result.Items.Single(r => r.Key == source.Key);
            FakeGeminiClient.Unrewrite(rewritten.Title).ShouldBe(source.Title);
            FakeGeminiClient.Unrewrite(rewritten.Description ?? string.Empty).ShouldBe(source.Description ?? string.Empty);
            rewritten.Steps.Select(FakeGeminiClient.Unrewrite).ShouldBe(source.Steps);
        }
    }

    [Fact]
    public async Task FakeRewrite_KeepsNullDescriptionNull()
    {
        var rewriter = new RecipeRewriter(NewFake());

        var result = await rewriter.RewriteAsync([SourceWithoutDescription()]);

        result.Items.Single().Description.ShouldBeNull();
    }

    [Fact]
    public async Task Fake_IsDeterministic_ForTheSameRequest()
    {
        var fake = NewFake();
        var request = new AiJsonRequest(
            AiTask.RewriteRecipes,
            RewritePrompts.SystemInstruction(),
            RewritePrompts.UserContent(TypicalRecipes()),
            RewriteResponseSchema.Create(TypicalRecipes().Length),
            RecipeRewriter.MaxOutputTokens);

        var first = await fake.GenerateJsonAsync(request, TestContext.Current.CancellationToken);
        var second = await fake.GenerateJsonAsync(request, TestContext.Current.CancellationToken);
        var other = await NewFake().GenerateJsonAsync(request, TestContext.Current.CancellationToken);

        second.Json.ShouldBe(first.Json);
        other.Json.ShouldBe(first.Json);
        second.Usage.ShouldBe(first.Usage);
        first.FinishReason.ShouldBe(AiFinishReason.Completed);
        first.Usage.Calls.ShouldBe(1);
    }

    [Fact]
    public async Task CallCount_IncrementsOncePerCall_AndNotForRejectedItems()
    {
        var fake = NewFake();
        var rewriter = new RecipeRewriter(fake);

        fake.CallCount.ShouldBe(0);
        await rewriter.RewriteAsync([Source("a")]);
        fake.CallCount.ShouldBe(1);
        await rewriter.RewriteAsync([Source("a"), Source("b")]);
        fake.CallCount.ShouldBe(2);
        await rewriter.RewriteAsync([Source("x") with { Title = "" }]); // rejected: no call
        fake.CallCount.ShouldBe(2);
    }

    [Fact]
    public async Task Fake_SupportsCancellation()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => new RecipeRewriter(NewFake()).RewriteRecipesAsync([Source()], cts.Token));
    }

    [Fact]
    public async Task FakeRewriteOutput_FeedsTheTranslationService_WithoutFailures()
    {
        var fake = NewFake();
        var rewriter = new RecipeRewriter(fake);
        var translator = new TranslationService(fake, TranslationGlossary.Default);
        var sources = TypicalRecipes();

        var rewritten = await rewriter.RewriteAsync(sources);
        rewritten.Failures.ShouldBeEmpty();

        var translationSources = rewritten.Items
            .Select(r => new RecipeTranslationSource(
                r.Key,
                new RecipeText(r.Title, r.Description, sources.Single(s => s.Key == r.Key).IngredientNames, r.Steps)))
            .ToArray();
        var translated = await translator.TranslateRecipesAsync(
            new RecipeTranslationBatchRequest(translationSources, [TranslationLanguage.En, TranslationLanguage.Fi]),
            TestContext.Current.CancellationToken);

        translated.Failures.ShouldBeEmpty();
        translated.Items.Count.ShouldBe(sources.Length * 2);
        translated.Items.ShouldAllBe(t => t.Text.Steps.Count == sources.Single(s => s.Key == t.Key).Steps.Count);
    }
}

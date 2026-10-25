using FluentValidation;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Glossary;
using static FridgeFork.Application.Tests.Translation.RewriteTestData;

namespace FridgeFork.Application.Tests.Translation;

/// <summary>Keys with a trailing newline (or other junk) must be rejected by every AI port, before any call.</summary>
public sealed class KeyValidationTests
{
    private static ScriptedAiClient Client() => new((request, _) => Completed("{}"));

    [Theory]
    [InlineData("a\n")]
    [InlineData("a b")]
    [InlineData("")]
    public async Task TranslationService_RejectsBadKeys(string key)
    {
        var client = Client();
        var service = new TranslationService(client, TranslationGlossary.Default);
        var text = new RecipeText("Супа", null, ["вода"], ["Сварете водата."]);

        await Should.ThrowAsync<ValidationException>(() => service.TranslateRecipesAsync(
            new RecipeTranslationBatchRequest([new RecipeTranslationSource(key, text)], [TranslationLanguage.En]),
            TestContext.Current.CancellationToken));
        await Should.ThrowAsync<ValidationException>(() => service.TranslateProductsAsync(
            new ProductTranslationBatchRequest([new ProductTranslationSource(key, "домат", [])], [TranslationLanguage.En]),
            TestContext.Current.CancellationToken));
        client.Requests.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("a\n")]
    [InlineData("a b")]
    [InlineData("")]
    public async Task CatalogueClassifier_RejectsBadKeys(string key)
    {
        var client = Client();
        var classifier = new CatalogueClassifier(client, TranslationGlossary.Default);

        await Should.ThrowAsync<ValidationException>(() => classifier.ClassifyRecipesAsync(
            [new RecipeClassificationInput(key, "Супа", null, ["вода"], 1)], TestContext.Current.CancellationToken));
        await Should.ThrowAsync<ValidationException>(() => classifier.ClassifyProductsAsync(
            [new ProductClassificationInput(key, "домат")], TestContext.Current.CancellationToken));
        client.Requests.ShouldBeEmpty();
    }
}

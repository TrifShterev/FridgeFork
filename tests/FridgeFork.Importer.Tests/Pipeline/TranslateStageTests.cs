using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Support;

namespace FridgeFork.Importer.Tests.Pipeline;

/// <summary>The translate stage sends the original BG text of the mapped source, and stamps drafts with its hash.</summary>
public sealed class TranslateStageTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly Staging _staging;
    private readonly RecordingTranslator _translator = new();

    public TranslateStageTests() => _staging = new Staging(_dir.Path);

    public void Dispose() => _dir.Dispose();

    private Task<int> TranslateAsync(params Mapping.MappedRecipe[] recipes)
    {
        var stages = new AiStages(_staging, null!, _translator, new StringWriter());
        var selection = new SelectionFile(recipes.Length, recipes.Select(r => r.ExternalId).ToList());
        return stages.TranslateAsync(Make.Catalogue(recipes), selection, limit: null, resetFailures: false, CancellationToken.None);
    }

    [Fact]
    public async Task Translate_SendsTheOriginalBgTitleAndSteps_FromTheMappedSource()
    {
        var recipe = Make.Recipe(1, ["ориз"], steps: ["Сварете ориза.", "Овкусете."], title: "Оризова супа");

        (await TranslateAsync(recipe)).ShouldBe(0);

        _translator.RecipeSources.Count.ShouldBe(2); // one batch per target language
        foreach (var sent in _translator.RecipeSources)
        {
            sent.Key.ShouldBe("1");
            sent.Text.Title.ShouldBe("Оризова супа");
            sent.Text.Steps.ShouldBe(["Сварете ориза.", "Овкусете."]);
            sent.Text.Description.ShouldBeNull();
        }

        _translator.RecipeCalls.ShouldBe(2); // EN and FI
    }

    [Fact]
    public async Task Translate_StampsEveryDraftWithTheSourceHash()
    {
        var recipe = Make.Recipe(1, hash: "hash-abc");

        await TranslateAsync(recipe);

        var drafts = _staging.RecipeTranslations.LoadAll();
        drafts.Keys.ShouldBe(["1|en", "1|fi"], ignoreOrder: true);
        drafts.Values.ShouldAllBe(d => d.SourceHash == "hash-abc");
    }

    [Fact]
    public async Task ARerun_SkipsDraftsWhoseSourceHashMatches()
    {
        var recipe = Make.Recipe(1, hash: "hash-abc");
        await TranslateAsync(recipe);
        var callsAfterFirstRun = _translator.RecipeCalls;

        await TranslateAsync(recipe);

        _translator.RecipeCalls.ShouldBe(callsAfterFirstRun);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("hash-old")]
    public async Task ARerun_RedoesDraftsWithAMissingOrDifferentSourceHash(string? staleHash)
    {
        var recipe = Make.Recipe(1, hash: "hash-new");
        foreach (var lang in new[] { "en", "fi" })
        {
            _staging.RecipeTranslations.Append([new TranslatedRecipeRecord("1", lang, "Old", null, [], ["a", "b"], staleHash)]);
        }

        await TranslateAsync(recipe);

        _translator.RecipeCalls.ShouldBe(2);
        _staging.RecipeTranslations.LoadAll().Values.ShouldAllBe(d => d.SourceHash == "hash-new");
    }

    private sealed class RecordingTranslator : ITranslationService
    {
        public List<RecipeTranslationSource> RecipeSources { get; } = [];

        public int RecipeCalls { get; private set; }

        public Task<AiBatchResult<TranslatedRecipe>> TranslateRecipesAsync(RecipeTranslationBatchRequest request, CancellationToken cancellationToken = default)
        {
            RecipeCalls += request.Targets.Count;
            RecipeSources.AddRange(request.Recipes);
            var items = request.Recipes
                .SelectMany(r => request.Targets.Select(t => new TranslatedRecipe(
                    r.Key,
                    t,
                    new RecipeText("T:" + r.Text.Title, null, r.Text.IngredientNames.Select(n => "T:" + n).ToList(), r.Text.Steps.Select(s => "T:" + s).ToList()))))
                .ToList();
            return Task.FromResult(new AiBatchResult<TranslatedRecipe>(items, [], new AiUsage(1, 1, 1)));
        }

        public Task<AiBatchResult<TranslatedProduct>> TranslateProductsAsync(ProductTranslationBatchRequest request, CancellationToken cancellationToken = default)
        {
            var items = request.Products
                .SelectMany(p => request.Targets.Select(t => new TranslatedProduct(p.Key, t, "T:" + p.Name, [])))
                .ToList();
            return Task.FromResult(new AiBatchResult<TranslatedProduct>(items, [], new AiUsage(1, 1, 1)));
        }
    }
}

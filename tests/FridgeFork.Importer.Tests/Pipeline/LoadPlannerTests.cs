using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Mapping;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Support;

namespace FridgeFork.Importer.Tests.Pipeline;

public sealed class LoadPlannerTests : IDisposable
{
    private const string StaleReason = "draft is stale";

    private readonly TempDirectory _dir = new();
    private readonly Staging _staging;

    public LoadPlannerTests() => _staging = new Staging(_dir.Path);

    public void Dispose() => _dir.Dispose();

    // A recipe with 2 steps and one ingredient note.
    private static MappedRecipe Recipe(int id = 1) =>
        Make.Recipe(id, ["ориз", "лук"], notes: ["нарязан", null]);

    private SelectionFile Select(params MappedRecipe[] recipes) =>
        new(recipes.Length, recipes.Select(r => r.ExternalId).ToList());

    /// <summary>Writes a complete, consistent set of staged results for a recipe (drafts carry the source hash).</summary>
    private void Stage(
        MappedRecipe r,
        bool classify = true,
        bool en = true,
        bool fi = true)
    {
        if (classify)
        {
            _staging.ClassifiedRecipes.Append([new ClassifiedRecipe(r.ExternalId, "Main", "CentralEuropean", "Medium")]);
        }

        if (en)
        {
            _staging.RecipeTranslations.Append([new TranslatedRecipeRecord(r.ExternalId, "en", "English title", "Desc", ["chopped"], ["Step 1.", "Step 2."], r.SourceHash)]);
        }

        if (fi)
        {
            _staging.RecipeTranslations.Append([new TranslatedRecipeRecord(r.ExternalId, "fi", "Suomi otsikko", "Kuvaus", ["pilkottu"], ["Vaihe 1.", "Vaihe 2."], r.SourceHash)]);
        }
    }

    private LoadPlan Plan(MappedRecipe recipe, int? limit = null) =>
        LoadPlanner.Build(Make.Catalogue(recipe), _staging, Select(recipe), limit);

    private static string? StaleKey(LoadPlan plan) => plan.NotLoaded.Keys.SingleOrDefault(k => k.StartsWith(StaleReason, StringComparison.Ordinal));

    [Fact]
    public void ACompleteRecipe_IsLoadable_WithTheOriginalBgTextAndDrafts()
    {
        var recipe = Recipe();
        Stage(recipe);

        var plan = Plan(recipe);

        plan.NotLoaded.ShouldBeEmpty();
        var loadable = plan.Recipes.ShouldHaveSingleItem();
        loadable.Bg.Title.ShouldBe(recipe.TitleBg);
        loadable.Bg.Steps.ShouldBe(recipe.StepsBg);
        loadable.En.Title.ShouldBe("English title");
        loadable.Fi.Title.ShouldBe("Suomi otsikko");
        loadable.Course.ShouldBe(Course.Main);
        loadable.Difficulty.ShouldBe(Difficulty.Medium);
        loadable.Cuisine.ShouldBe("centraleuropean");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fi")]
    public void ADraftWithoutASourceHash_IsSkippedAsStale(string lang)
    {
        var recipe = Recipe();
        Stage(recipe, en: lang != "en", fi: lang != "fi");
        _staging.RecipeTranslations.Append([new TranslatedRecipeRecord(recipe.ExternalId, lang, "Title", null, ["n"], ["a", "b"], null)]);

        var plan = Plan(recipe);

        plan.Recipes.ShouldBeEmpty();
        StaleKey(plan).ShouldNotBeNull();
        plan.NotLoaded[StaleKey(plan)!].ShouldBe(1);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("fi")]
    public void ADraftMadeFromADifferentSourceHash_IsSkippedAsStale(string lang)
    {
        var recipe = Recipe();
        Stage(recipe, en: lang != "en", fi: lang != "fi");
        _staging.RecipeTranslations.Append([new TranslatedRecipeRecord(recipe.ExternalId, lang, "Title", null, ["n"], ["a", "b"], "hash-old")]);

        var plan = Plan(recipe);

        plan.Recipes.ShouldBeEmpty();
        StaleKey(plan).ShouldNotBeNull();
    }

    [Fact]
    public void DraftsForAChangedSource_AreStale()
    {
        var recipe = Recipe();
        Stage(recipe);
        var changed = Make.Recipe(1, ["ориз", "лук"], notes: ["нарязан", null], hash: "hash-changed");

        var plan = Plan(changed);

        plan.Recipes.ShouldBeEmpty();
        StaleKey(plan).ShouldNotBeNull();
    }

    [Fact]
    public void NotClassified_IsNotLoadable()
    {
        var recipe = Recipe();
        Stage(recipe, classify: false);

        Plan(recipe).NotLoaded["not classified"].ShouldBe(1);
    }

    [Theory]
    [InlineData("Brunch", "Medium")]
    [InlineData("Main", "Impossible")]
    public void AnUnknownCourseOrDifficultyCode_IsNotClassified(string course, string difficulty)
    {
        var recipe = Recipe();
        Stage(recipe, classify: false);
        _staging.ClassifiedRecipes.Append([new ClassifiedRecipe(recipe.ExternalId, course, "Italian", difficulty)]);

        Plan(recipe).NotLoaded["not classified"].ShouldBe(1);
    }

    [Fact]
    public void MissingEnglishDraft_IsNotLoadable()
    {
        var recipe = Recipe();
        Stage(recipe, en: false);

        var plan = Plan(recipe);

        plan.Recipes.ShouldBeEmpty();
        plan.NotLoaded["no EN draft"].ShouldBe(1);
    }

    [Fact]
    public void MissingFinnishDraft_IsNotLoadable()
    {
        var recipe = Recipe();
        Stage(recipe, fi: false);

        var plan = Plan(recipe);

        plan.Recipes.ShouldBeEmpty();
        plan.NotLoaded["no FI draft"].ShouldBe(1);
    }

    [Theory]
    [InlineData("en", 1, 1)] // steps differ
    [InlineData("fi", 3, 1)]
    [InlineData("en", 2, 0)] // notes count differs
    [InlineData("fi", 2, 2)]
    public void ATranslationWithTheWrongShape_IsNotLoadable(string lang, int steps, int notes)
    {
        var recipe = Recipe();
        Stage(recipe, en: false, fi: false);
        foreach (var l in new[] { "en", "fi" })
        {
            var wrong = l == lang;
            _staging.RecipeTranslations.Append([new TranslatedRecipeRecord(
                recipe.ExternalId,
                l,
                "Title",
                null,
                Enumerable.Repeat("note", wrong ? notes : 1).ToList(),
                Enumerable.Repeat("step", wrong ? steps : 2).ToList(),
                recipe.SourceHash)]);
        }

        var plan = Plan(recipe);

        plan.Recipes.ShouldBeEmpty();
        plan.NotLoaded["translation shape mismatch"].ShouldBe(1);
    }

    [Theory]
    [InlineData("bg", 201)]
    [InlineData("en", 201)]
    [InlineData("fi", 201)]
    public void ATitleOverTheSchemaLimit_IsNotLoadable(string where, int length)
    {
        var tooLong = new string('x', length);
        var recipe = Make.Recipe(1, ["ориз", "лук"], notes: ["нарязан", null], title: where == "bg" ? tooLong : "ok");
        Stage(recipe, en: false, fi: false);
        _staging.RecipeTranslations.Append([new TranslatedRecipeRecord(recipe.ExternalId, "en", where == "en" ? tooLong : "ok", null, ["n"], ["a", "b"], recipe.SourceHash)]);
        _staging.RecipeTranslations.Append([new TranslatedRecipeRecord(recipe.ExternalId, "fi", where == "fi" ? tooLong : "ok", null, ["n"], ["a", "b"], recipe.SourceHash)]);

        var plan = Plan(recipe);

        plan.Recipes.ShouldBeEmpty();
        plan.NotLoaded["title or description too long for the schema"].ShouldBe(1);
    }

    [Fact]
    public void ADescriptionOverTheSchemaLimit_IsNotLoadable()
    {
        var recipe = Recipe();
        Stage(recipe, en: false);
        _staging.RecipeTranslations.Append([new TranslatedRecipeRecord(recipe.ExternalId, "en", "ok", new string('d', 1001), ["n"], ["a", "b"], recipe.SourceHash)]);

        Plan(recipe).NotLoaded["title or description too long for the schema"].ShouldBe(1);
    }

    [Fact]
    public void ATitleAtExactlyTheLimit_IsLoadable()
    {
        var recipe = Make.Recipe(1, ["ориз", "лук"], notes: ["нарязан", null], title: new string('x', 200));
        Stage(recipe);

        Plan(recipe).Recipes.Count.ShouldBe(1);
    }

    [Fact]
    public void RecipesNotInTheSelection_AreIgnored()
    {
        var selected = Recipe(1);
        var other = Recipe(2);
        Stage(selected);

        var plan = LoadPlanner.Build(Make.Catalogue(selected, other), _staging, Select(selected), limit: null);

        plan.Recipes.Count.ShouldBe(1);
        plan.NotLoaded.ShouldBeEmpty();
    }

    [Fact]
    public void Limit_CapsTheLoadableRecipes()
    {
        var a = Recipe(1);
        var b = Recipe(2);
        Stage(a);
        Stage(b);

        var plan = LoadPlanner.Build(Make.Catalogue(a, b), _staging, Select(a, b), limit: 1);

        plan.Recipes.Count.ShouldBe(1);
    }

    [Fact]
    public void Products_AreOnlyThoseOfLoadableRecipes_AndCountMissingTranslationsAndCategories()
    {
        var good = Recipe(1);
        var bad = Make.Recipe(2, ["само-тук"]);
        Stage(good);

        var plan = LoadPlanner.Build(Make.Catalogue(good, bad), _staging, Select(good, bad), limit: null);

        plan.Products.Select(p => p.Key).ShouldBe(["лук", "ориз"], ignoreOrder: true);
        plan.ProductsWithoutTranslation.ShouldBe(2);
        plan.ProductsWithoutClassification.ShouldBe(2);
        plan.Products.ShouldAllBe(p => p.Category == FridgeFork.Domain.Catalogue.ProductCategory.Unclassified);
    }

    [Fact]
    public void ReasonsAreCountedAcrossRecipes()
    {
        var a = Recipe(1);
        var b = Recipe(2);
        var c = Recipe(3);

        var plan = LoadPlanner.Build(Make.Catalogue(a, b, c), _staging, Select(a, b, c), limit: null);

        plan.NotLoaded["not classified"].ShouldBe(3);
    }
}

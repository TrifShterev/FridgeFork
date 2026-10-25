using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Mapping;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Support;

namespace FridgeFork.Importer.Tests.Pipeline;

public sealed class LoadPlannerTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly Staging _staging;

    public LoadPlannerTests() => _staging = new Staging(_dir.Path);

    public void Dispose() => _dir.Dispose();

    // A recipe with 2 steps and one ingredient note.
    private static MappedRecipe Recipe(int id = 1) =>
        Make.Recipe(id, ["ориз", "лук"], notes: ["нарязан", null]);

    private SelectionFile Select(params MappedRecipe[] recipes) =>
        new(recipes.Length, recipes.Select(r => r.ExternalId).ToList());

    /// <summary>Writes a complete, consistent set of staged results for a recipe.</summary>
    private void Stage(
        MappedRecipe r,
        bool rewrite = true,
        bool classify = true,
        bool en = true,
        bool fi = true)
    {
        if (rewrite)
        {
            _staging.Rewrites.Append([new RewrittenRecord(r.ExternalId, r.SourceHash, "Rewritten title", "Desc", ["Step one.", "Step two."])]);
        }

        if (classify)
        {
            _staging.ClassifiedRecipes.Append([new ClassifiedRecipe(r.ExternalId, "Main", "CentralEuropean", "Medium")]);
        }

        if (en)
        {
            _staging.RecipeTranslations.Append([new TranslatedRecipeRecord(r.ExternalId, "en", "English title", "Desc", ["chopped"], ["Step 1.", "Step 2."])]);
        }

        if (fi)
        {
            _staging.RecipeTranslations.Append([new TranslatedRecipeRecord(r.ExternalId, "fi", "Suomi otsikko", "Kuvaus", ["pilkottu"], ["Vaihe 1.", "Vaihe 2."])]);
        }
    }

    private LoadPlan Plan(MappedRecipe recipe, int? limit = null) =>
        LoadPlanner.Build(Make.Catalogue(recipe), _staging, Select(recipe), limit);

    [Fact]
    public void ACompleteRecipe_IsLoadable_WithRewrittenTextAndDrafts()
    {
        var recipe = Recipe();
        Stage(recipe);

        var plan = Plan(recipe);

        plan.NotLoaded.ShouldBeEmpty();
        var loadable = plan.Recipes.ShouldHaveSingleItem();
        loadable.Bg.Title.ShouldBe("Rewritten title");
        loadable.En.Title.ShouldBe("English title");
        loadable.Fi.Title.ShouldBe("Suomi otsikko");
        loadable.Course.ShouldBe(Course.Main);
        loadable.Difficulty.ShouldBe(Difficulty.Medium);
        loadable.Cuisine.ShouldBe("centraleuropean");
        loadable.Bg.Steps.ShouldBe(["Step one.", "Step two."]);
        loadable.Bg.Steps.ShouldNotContain(recipe.StepsBg[0]);
    }

    [Fact]
    public void NotRewritten_IsNotLoadable()
    {
        var recipe = Recipe();
        Stage(recipe, rewrite: false);

        var plan = Plan(recipe);

        plan.Recipes.ShouldBeEmpty();
        plan.NotLoaded["not rewritten"].ShouldBe(1);
    }

    [Fact]
    public void RewriteForAnOlderSourceHash_IsStale()
    {
        var recipe = Recipe();
        Stage(recipe);
        var changed = Make.Recipe(1, ["ориз", "лук"], notes: ["нарязан", null], hash: "hash-changed");

        var plan = Plan(changed);

        plan.Recipes.ShouldBeEmpty();
        plan.NotLoaded["rewrite is stale (source changed)"].ShouldBe(1);
    }

    [Fact]
    public void RewriteWithADifferentStepCount_IsStale()
    {
        var recipe = Make.Recipe(1, ["ориз", "лук"], steps: ["a", "b", "c"], notes: ["нарязан", null]);
        Stage(recipe); // staged rewrite has 2 steps

        var plan = Plan(recipe);

        plan.NotLoaded["rewrite is stale (source changed)"].ShouldBe(1);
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
                Enumerable.Repeat("step", wrong ? steps : 2).ToList())]);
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
        var recipe = Recipe();
        Stage(recipe, rewrite: false, en: false, fi: false);
        var tooLong = new string('x', length);
        _staging.Rewrites.Append([new RewrittenRecord(recipe.ExternalId, recipe.SourceHash, where == "bg" ? tooLong : "ok", null, ["a", "b"])]);
        _staging.RecipeTranslations.Append([new TranslatedRecipeRecord(recipe.ExternalId, "en", where == "en" ? tooLong : "ok", null, ["n"], ["a", "b"])]);
        _staging.RecipeTranslations.Append([new TranslatedRecipeRecord(recipe.ExternalId, "fi", where == "fi" ? tooLong : "ok", null, ["n"], ["a", "b"])]);

        var plan = Plan(recipe);

        plan.Recipes.ShouldBeEmpty();
        plan.NotLoaded["title or description too long for the schema"].ShouldBe(1);
    }

    [Fact]
    public void ADescriptionOverTheSchemaLimit_IsNotLoadable()
    {
        var recipe = Recipe();
        Stage(recipe, rewrite: false);
        _staging.Rewrites.Append([new RewrittenRecord(recipe.ExternalId, recipe.SourceHash, "ok", new string('d', 1001), ["a", "b"])]);

        Plan(recipe).NotLoaded["title or description too long for the schema"].ShouldBe(1);
    }

    [Fact]
    public void ATitleAtExactlyTheLimit_IsLoadable()
    {
        var recipe = Recipe();
        Stage(recipe, rewrite: false);
        _staging.Rewrites.Append([new RewrittenRecord(recipe.ExternalId, recipe.SourceHash, new string('x', 200), null, ["a", "b"])]);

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

        plan.NotLoaded["not rewritten"].ShouldBe(3);
    }
}

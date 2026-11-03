using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Loading;
using FridgeFork.Importer.Mapping;
using FridgeFork.Importer.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Tests.Loading;

/// <summary>The idempotent, reviewer-safe load, against a real SQL Server 2025 (Testcontainers).</summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class CatalogueLoaderTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ------------------------------------------------------------ helpers

    /// <summary>
    /// A recipe whose BG content is the original source text (ORIGINAL- markers from the mapped source, as the
    /// planner builds it); <c>version</c> varies only the EN and FI text.
    /// </summary>
    internal static LoadableRecipe Loadable(
        int id,
        string version = "v1",
        Course course = Course.Main,
        string cuisine = "bulgarian",
        MappedRecipe? mapped = null)
    {
        mapped ??= Make.Recipe(id, ["ориз", "лук"], notes: ["ORIGINAL-NOTE-" + id, null]);
        return new LoadableRecipe(
            mapped,
            new RecipeContent(
                mapped.TitleBg,
                null,
                mapped.StepsBg,
                mapped.Ingredients.Where(i => !string.IsNullOrWhiteSpace(i.NoteBg)).Select(i => i.NoteBg!.Trim()).ToList()),
            new RecipeContent($"English title {id} {version}", "English desc", [$"English step {version} 1", $"English step {version} 2"], [$"english note {version}"]),
            new RecipeContent($"Suomi otsikko {id} {version}", "Suomi kuvaus", [$"Suomi vaihe {version} 1", $"Suomi vaihe {version} 2"], [$"suomi muistiinpano {version}"]),
            course,
            cuisine,
            Difficulty.Easy);
    }

    internal static List<LoadableProduct> Products(ProductCategory category = ProductCategory.Unclassified, string enRice = "Rice", string enOnion = "Onion") =>
    [
        new("ориз", ["рис"], category, IsPantryStaple: true, new ProductNames(enRice, ["rice grains"]), new ProductNames("Riisi", ["riisinjyvät"])),
        new("лук", [], category, IsPantryStaple: false, new ProductNames(enOnion, []), new ProductNames("Sipuli", [])),
    ];

    private async Task<LoadResult> LoadAsync(IReadOnlyList<LoadableProduct> products, params LoadableRecipe[] recipes)
    {
        await using var db = database.CreateDbContext();
        return await new CatalogueLoader(db, TextWriter.Null).LoadAsync(products, recipes, TestContext.Current.CancellationToken);
    }

    private async Task<Recipe> RecipeAsync(string externalId)
    {
        await using var db = database.CreateDbContext();
        return await db.Recipes
            .Include(r => r.Translations)
            .Include(r => r.Steps).ThenInclude(s => s.Translations)
            .Include(r => r.Ingredients).ThenInclude(i => i.Translations)
            .AsSplitQuery()
            .SingleAsync(r => r.ExternalId == externalId, TestContext.Current.CancellationToken);
    }

    // ------------------------------------------------------------ first load

    [Fact]
    public async Task FirstLoad_InsertsEverything_BgSource_EnFiDraft_ClassificationSuggested()
    {
        var result = await LoadAsync(Products(ProductCategory.Vegetables), Loadable(1), Loadable(2));

        result.RecipesInserted.ShouldBe(2);
        result.RecipesUpdated.ShouldBe(0);
        result.ProductsInserted.ShouldBe(2);

        var recipe = await RecipeAsync("1");
        recipe.Origin.ShouldBe(Origin.Catalogue);
        recipe.Visibility.ShouldBe(Visibility.Public);
        recipe.SourceHash!.ShouldStartWith(CatalogueLoader.StampPrefix);
        recipe.ClassificationStatus.ShouldBe(ClassificationStatus.Suggested);
        recipe.Course.ShouldBe(Course.Main);
        recipe.Cuisine.ShouldBe("bulgarian");
        recipe.Translations.Single(t => t.Lang == Language.Bg).Status.ShouldBe(TranslationStatus.Source);
        recipe.Translations.Single(t => t.Lang == Language.En).Status.ShouldBe(TranslationStatus.Draft);
        recipe.Translations.Single(t => t.Lang == Language.Fi).Status.ShouldBe(TranslationStatus.Draft);
        recipe.Translations.Single(t => t.Lang == Language.Bg).Title.ShouldBe("ORIGINAL-TITLE-1");
        recipe.Steps.Count.ShouldBe(2);
        recipe.Steps.OrderBy(s => s.Order).First().Translations.Single(t => t.Lang == Language.En).Text.ShouldBe("English step v1 1");
        recipe.Ingredients.Count.ShouldBe(2);
    }

    [Fact]
    public async Task FirstLoad_ProductsGetBgSource_AndEnFiDrafts()
    {
        await LoadAsync(Products(), Loadable(1));

        await using var db = database.CreateDbContext();
        var rice = await db.Products.Include(p => p.Translations).SingleAsync(p => p.ExternalId == "ориз", TestContext.Current.CancellationToken);
        rice.Category.ShouldBe(ProductCategory.Unclassified);
        rice.IsPantryStaple.ShouldBeTrue();
        rice.Translations.Single(t => t.Lang == Language.Bg).Status.ShouldBe(TranslationStatus.Source);
        rice.Translations.Single(t => t.Lang == Language.En).Status.ShouldBe(TranslationStatus.Draft);
        rice.Translations.Single(t => t.Lang == Language.En).Name.ShouldBe("Rice");
        rice.Translations.Single(t => t.Lang == Language.Fi).Name.ShouldBe("Riisi");
    }

    // ------------------------------------------------------------ idempotency

    [Fact]
    public async Task LoadingTwice_SecondRunDoesNothing()
    {
        var products = Products(ProductCategory.Vegetables);
        var recipes = new[] { Loadable(1), Loadable(2), Loadable(3) };
        await LoadAsync(products, recipes);

        var second = await LoadAsync(products, recipes);

        second.RecipesInserted.ShouldBe(0);
        second.RecipesUpdated.ShouldBe(0);
        second.RecipesFrozen.ShouldBe(0);
        second.RecipesUnchanged.ShouldBe(3);
        second.ProductsInserted.ShouldBe(0);
        second.ProductsUpdated.ShouldBe(0);
        second.ProductsUnchanged.ShouldBe(2);

        await using var db = database.CreateDbContext();
        (await db.Recipes.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(3);
        (await db.RecipeSteps.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(6);
        (await db.Products.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(2);
    }

    [Fact]
    public async Task ChangedContent_ReplacesTheRecipeWithoutDuplicatingChildren()
    {
        await LoadAsync(Products(), Loadable(1, "v1"));

        var result = await LoadAsync(Products(), Loadable(1, "v2"));

        result.RecipesUpdated.ShouldBe(1);
        var recipe = await RecipeAsync("1");
        recipe.Translations.Single(t => t.Lang == Language.En).Title.ShouldBe("English title 1 v2");
        recipe.Steps.Count.ShouldBe(2);
        recipe.Ingredients.Count.ShouldBe(2);
        await using var db = database.CreateDbContext();
        (await db.RecipeStepTranslations.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(6);
    }

    [Fact]
    public async Task SlugCollisions_GetASuffix_NotAnError()
    {
        var a = Loadable(1);
        var b = Loadable(2) with { Bg = Loadable(2).Bg with { Title = a.Bg.Title } };

        await LoadAsync(Products(), a, b);

        await using var db = database.CreateDbContext();
        var slugs = await db.Recipes.Select(r => r.Slug).ToListAsync(TestContext.Current.CancellationToken);
        slugs.Distinct().Count().ShouldBe(2);
    }

    // ------------------------------------------------------------ reviewer protection

    [Fact]
    public async Task AReviewedTranslation_FreezesTheRecipe_AndIsNeverOverwritten()
    {
        await LoadAsync(Products(), Loadable(1, "v1"));
        await using (var db = database.CreateDbContext())
        {
            await db.RecipeTranslations
                .Where(t => t.Lang == Language.En)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TranslationStatus.Reviewed).SetProperty(t => t.Title, "Human reviewed title"), TestContext.Current.CancellationToken);
            await db.RecipeStepTranslations
                .Where(t => t.Lang == Language.En && t.Text.EndsWith("1"))
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Text, "Human reviewed step"), TestContext.Current.CancellationToken);
        }

        // The source text changed too: BG follows the source, EN/FI stay as reviewed.
        var changedMapped = Make.Recipe(
            1,
            ["ориз", "лук"],
            steps: ["ORIGINAL-STEP-1-A edited", "ORIGINAL-STEP-1-B edited"],
            notes: ["ORIGINAL-NOTE-1 edited", null],
            title: "ORIGINAL-TITLE-1 edited") with { Minutes = 45 };
        var result = await LoadAsync(Products(), Loadable(1, "v2", mapped: changedMapped));

        result.RecipesFrozen.ShouldBe(1);
        result.RecipesUpdated.ShouldBe(0);
        var recipe = await RecipeAsync("1");
        var en = recipe.Translations.Single(t => t.Lang == Language.En);
        en.Status.ShouldBe(TranslationStatus.Reviewed);
        en.Title.ShouldBe("Human reviewed title");
        recipe.Steps.OrderBy(s => s.Order).First().Translations.Single(t => t.Lang == Language.En).Text.ShouldBe("Human reviewed step");
        recipe.Translations.Single(t => t.Lang == Language.Fi).Title.ShouldBe("Suomi otsikko 1 v1"); // EN/FI frozen
        var bg = recipe.Translations.Single(t => t.Lang == Language.Bg);
        bg.Title.ShouldBe("ORIGINAL-TITLE-1 edited"); // BG follows the source
        bg.Description.ShouldBeNull();
        bg.Status.ShouldBe(TranslationStatus.Source);
        var steps = recipe.Steps.OrderBy(s => s.Order).ToList();
        steps[0].Translations.Single(t => t.Lang == Language.Bg).Text.ShouldBe("ORIGINAL-STEP-1-A edited");
        steps[1].Translations.Single(t => t.Lang == Language.Bg).Text.ShouldBe("ORIGINAL-STEP-1-B edited");
        steps[1].Translations.Single(t => t.Lang == Language.En).Text.ShouldBe("English step v1 2");
        recipe.Ingredients.SelectMany(i => i.Translations).Single(t => t.Lang == Language.Bg).Note.ShouldBe("ORIGINAL-NOTE-1 edited");
        recipe.Ingredients.SelectMany(i => i.Translations).Single(t => t.Lang == Language.En).Note.ShouldBe("english note v1");
        recipe.Minutes.ShouldBe(45); // language-neutral facts are still refreshed
        recipe.SourceHash.ShouldNotBeNull();
    }

    [Fact]
    public async Task AFrozenRecipe_StaysFrozenOnEveryLaterRun()
    {
        await LoadAsync(Products(), Loadable(1, "v1"));
        await using (var db = database.CreateDbContext())
        {
            await db.RecipeTranslations.Where(t => t.Lang == Language.Fi)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TranslationStatus.Reviewed), TestContext.Current.CancellationToken);
        }

        await LoadAsync(Products(), Loadable(1, "v2"));
        var third = await LoadAsync(Products(), Loadable(1, "v3"));

        third.RecipesFrozen.ShouldBe(1);
        var recipe = await RecipeAsync("1");
        recipe.Translations.Single(t => t.Lang == Language.Bg).Title.ShouldBe("ORIGINAL-TITLE-1");
        recipe.Translations.Single(t => t.Lang == Language.En).Title.ShouldBe("English title 1 v1"); // EN/FI stay frozen
    }

    [Fact]
    public async Task AConfirmedClassification_IsNotOverridden()
    {
        await LoadAsync(Products(), Loadable(1, "v1", Course.Main, "bulgarian"));
        await using (var db = database.CreateDbContext())
        {
            await db.Recipes.ExecuteUpdateAsync(
                s => s.SetProperty(r => r.ClassificationStatus, ClassificationStatus.Confirmed)
                    .SetProperty(r => r.Course, Course.Dessert)
                    .SetProperty(r => r.Cuisine, "italian"),
                TestContext.Current.CancellationToken);
        }

        var result = await LoadAsync(Products(), Loadable(1, "v2", Course.Starter, "greek"));

        result.RecipesUpdated.ShouldBe(1); // text still refreshed: no Reviewed translation
        var recipe = await RecipeAsync("1");
        recipe.ClassificationStatus.ShouldBe(ClassificationStatus.Confirmed);
        recipe.Course.ShouldBe(Course.Dessert);
        recipe.Cuisine.ShouldBe("italian");
        recipe.Translations.Single(t => t.Lang == Language.Bg).Title.ShouldBe("ORIGINAL-TITLE-1");
        recipe.Translations.Single(t => t.Lang == Language.En).Title.ShouldBe("English title 1 v2");
    }

    [Fact]
    public async Task ASuggestedClassification_IsRefreshedByANewSuggestion()
    {
        await LoadAsync(Products(), Loadable(1, "v1", Course.Main, "bulgarian"));

        await LoadAsync(Products(), Loadable(1, "v2", Course.Starter, "greek"));

        var recipe = await RecipeAsync("1");
        recipe.Course.ShouldBe(Course.Starter);
        recipe.Cuisine.ShouldBe("greek");
        recipe.ClassificationStatus.ShouldBe(ClassificationStatus.Suggested);
    }

    // ------------------------------------------------------------ products

    [Fact]
    public async Task ProductCategory_IsAppliedOnlyWhileUnclassified()
    {
        var recipe = Loadable(1);
        await LoadAsync(Products(ProductCategory.Unclassified), recipe);

        var second = await LoadAsync(Products(ProductCategory.Vegetables), recipe);
        second.ProductsUpdated.ShouldBe(2);
        await using (var db = database.CreateDbContext())
        {
            (await db.Products.Select(p => p.Category).Distinct().ToListAsync(TestContext.Current.CancellationToken)).ShouldBe([ProductCategory.Vegetables]);
        }

        var third = await LoadAsync(Products(ProductCategory.DairyAndEggs), recipe);

        third.ProductsUpdated.ShouldBe(0);
        await using var db2 = database.CreateDbContext();
        (await db2.Products.Select(p => p.Category).Distinct().ToListAsync(TestContext.Current.CancellationToken)).ShouldBe([ProductCategory.Vegetables]);
    }

    [Fact]
    public async Task AReviewedProductTranslation_IsNeverOverwritten_ButADraftIs()
    {
        var recipe = Loadable(1);
        await LoadAsync(Products(enRice: "Rice", enOnion: "Onion"), recipe);
        await using (var db = database.CreateDbContext())
        {
            await db.ProductTranslations
                .Where(t => t.Lang == Language.En && t.Name == "Rice")
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TranslationStatus.Reviewed).SetProperty(t => t.Name, "Reviewed rice"), TestContext.Current.CancellationToken);
        }

        await LoadAsync(Products(enRice: "Machine rice", enOnion: "Machine onion"), recipe);

        await using var verify = database.CreateDbContext();
        var names = await verify.ProductTranslations.Where(t => t.Lang == Language.En).Select(t => t.Name).ToListAsync(TestContext.Current.CancellationToken);
        names.ShouldContain("Reviewed rice");
        names.ShouldContain("Machine onion");
        names.ShouldNotContain("Machine rice");
    }

    [Fact]
    public async Task OnlyProductsUsedByLoadedRecipes_AreWritten()
    {
        List<LoadableProduct> products = [.. Products(), new("неизползван", [], ProductCategory.Pantry, false, null, null)];

        await LoadAsync(products, Loadable(1));

        await using var db = database.CreateDbContext();
        (await db.Products.Select(p => p.ExternalId).ToListAsync(TestContext.Current.CancellationToken)).ShouldBe(["ориз", "лук"], ignoreOrder: true);
    }

    // ------------------------------------------------------------ original source text (no rewrite)

    [Fact]
    public async Task TheBgText_IsTheSourceOriginal_InEveryTable()
    {
        await LoadAsync(Products(), Loadable(1));

        var recipe = await RecipeAsync("1");
        recipe.Translations.Single(t => t.Lang == Language.Bg).Title.ShouldBe("ORIGINAL-TITLE-1");
        var steps = recipe.Steps.OrderBy(s => s.Order).ToList();
        steps[0].Translations.Single(t => t.Lang == Language.Bg).Text.ShouldBe("ORIGINAL-STEP-1-A");
        steps[1].Translations.Single(t => t.Lang == Language.Bg).Text.ShouldBe("ORIGINAL-STEP-1-B");
        recipe.Ingredients.SelectMany(i => i.Translations).Single(t => t.Lang == Language.Bg).Note.ShouldBe("ORIGINAL-NOTE-1");
    }

    [Fact]
    public async Task ARecipeHoldingOldRewrittenBgText_IsReplacedByTheOriginal_AndASecondLoadChangesNothing()
    {
        var original = Loadable(1);
        var rewritten = original with
        {
            Bg = new RecipeContent(
                "[rw] Old rewritten title",
                "[rw] Old rewritten desc",
                ["[rw] Old rewritten step one.", "[rw] Old rewritten step two."],
                ["[rw] Old rewritten note"]),
        };
        await LoadAsync(Products(), rewritten);
        CatalogueLoader.Stamp(rewritten).ShouldNotBe(CatalogueLoader.Stamp(original));

        var first = await LoadAsync(Products(), original);
        var second = await LoadAsync(Products(), original);

        first.RecipesUpdated.ShouldBe(1);
        first.RecipesFrozen.ShouldBe(0);
        second.RecipesInserted.ShouldBe(0);
        second.RecipesUpdated.ShouldBe(0);
        second.RecipesFrozen.ShouldBe(0);
        second.RecipesUnchanged.ShouldBe(1);
        var recipe = await RecipeAsync("1");
        recipe.Translations.Single(t => t.Lang == Language.Bg).Title.ShouldBe("ORIGINAL-TITLE-1");
        recipe.Translations.Single(t => t.Lang == Language.Bg).Description.ShouldBeNull();
        recipe.Steps.SelectMany(s => s.Translations).Where(t => t.Lang == Language.Bg).ShouldAllBe(t => !t.Text.Contains("[rw]"));
        recipe.Ingredients.SelectMany(i => i.Translations).Where(t => t.Lang == Language.Bg).ShouldAllBe(t => t.Note == "ORIGINAL-NOTE-1");
    }

    [Fact]
    public async Task AReviewedRecipeHoldingOldRewrittenBgText_GetsTheOriginalBg_AndKeepsReviewedEnFi()
    {
        var original = Loadable(1);
        var rewritten = original with
        {
            Bg = new RecipeContent("[rw] Old rewritten title", "[rw] desc", ["[rw] one", "[rw] two"], ["[rw] note"]),
        };
        await LoadAsync(Products(), rewritten);
        await using (var db = database.CreateDbContext())
        {
            await db.RecipeTranslations
                .Where(t => t.Lang == Language.En)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, TranslationStatus.Reviewed), TestContext.Current.CancellationToken);
        }

        var result = await LoadAsync(Products(), original);

        result.RecipesFrozen.ShouldBe(1);
        var recipe = await RecipeAsync("1");
        var bg = recipe.Translations.Single(t => t.Lang == Language.Bg);
        bg.Title.ShouldBe("ORIGINAL-TITLE-1");
        bg.Description.ShouldBeNull();
        bg.Status.ShouldBe(TranslationStatus.Source);
        recipe.Steps.SelectMany(s => s.Translations).Where(t => t.Lang == Language.Bg).ShouldAllBe(t => t.Text.StartsWith("ORIGINAL-STEP-1-"));
        recipe.Translations.Single(t => t.Lang == Language.En).Status.ShouldBe(TranslationStatus.Reviewed);
        recipe.Translations.Single(t => t.Lang == Language.En).Title.ShouldBe("English title 1 v1");
    }
}

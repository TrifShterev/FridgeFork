using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Abstractions.Recipes;
using FridgeFork.Application.Recipes.GetRecipe;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Recipes;

/// <summary>
/// <c>RecipeDetailDto.Diets</c>: read from the in-memory <see cref="CatalogueIndex"/> snapshot, in
/// <c>DietCodes.All</c> order, empty (never null, never throwing) when the recipe is not indexed or the index is not loaded.
/// </summary>
public sealed class GetRecipeDietsTests
{
    private sealed class StubReader(params RecipeDetailRecord[] records) : IRecipeDetailReader
    {
        public Task<RecipeDetailRecord?> GetBySlugAsync(string slug, Language language, CancellationToken cancellationToken) =>
            Task.FromResult(records.FirstOrDefault(r => r.Slug == slug));
    }

    private static RecipeDetailRecord Detail(string key) => new(
        R(key),
        key,
        Origin.Catalogue,
        Visibility.Public,
        Course.Main,
        "x",
        30,
        5,
        25,
        Difficulty.Easy,
        4,
        null,
        null,
        new Dictionary<Language, TranslationStatus>
        {
            [Language.Bg] = TranslationStatus.Source,
            [Language.En] = TranslationStatus.Reviewed,
            [Language.Fi] = TranslationStatus.Reviewed,
        },
        new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        new RecipeDetailText(Language.En, key + " en", null, [], []));

    /// <summary>
    /// "plain": one classified product with no traits and flagged Mediterranean (fits all seven diets).
    /// "meaty": a classified Meat product and flagged Mediterranean (everything except vegetarian, vegan, pescatarian).
    /// "unclassified": a product nobody classified and no Mediterranean flag (fits no diet).
    /// </summary>
    private static CatalogueIndex DietedIndex()
    {
        var snapshot = new TestCatalogue()
            .Recipe("plain", Course.Main, "x", ["veg"])
            .Recipe("meaty", Course.Main, "x", ["steak"])
            .Recipe("unclassified", Course.Main, "x", ["mystery"])
            .Snapshot();

        CatalogueProductRow Classify(CatalogueProductRow p) => p.Id switch
        {
            _ when p.Id == P("veg") => p with { IsDietClassified = true },
            _ when p.Id == P("steak") => p with { IsDietClassified = true, DietTraits = ProductDietTraits.Meat },
            _ => p,
        };

        CatalogueRecipeRow Flag(CatalogueRecipeRow r) =>
            r.Id == R("unclassified") ? r : r with { IsMediterranean = true };

        var index = new CatalogueIndex(TimeProvider.System);
        index.Load(new CatalogueSnapshot([.. snapshot.Recipes.Select(Flag)], [.. snapshot.Products.Select(Classify)]));
        return index;
    }

    private static Task<RecipeDetailDto?> HandleAsync(CatalogueIndex index, string slug) =>
        new GetRecipeHandler(new StubReader(Detail("plain"), Detail("meaty"), Detail("unclassified"), Detail("hidden")), index, TestCaller.Guest)
            .HandleAsync(new GetRecipeQuery(slug, null), Language.En, TestContext.Current.CancellationToken);

    [Fact]
    public async Task AnIndexedRecipe_ReturnsEveryDietItFits_InDietCodesAllOrder()
    {
        var dto = await HandleAsync(DietedIndex(), "plain");

        dto.ShouldNotBeNull().Diets.ShouldBe(["vegetarian", "vegan", "glutenFree", "lactoseFree", "keto", "mediterranean", "pescatarian"]);
        dto.Diets.ShouldBe(Application.Common.DietCodes.All);
    }

    [Fact]
    public async Task AnIndexedRecipe_ReturnsOnlyTheDietsItFits_StillInDietCodesAllOrder()
    {
        var dto = await HandleAsync(DietedIndex(), "meaty");

        dto.ShouldNotBeNull().Diets.ShouldBe(["glutenFree", "lactoseFree", "keto", "mediterranean"]);
    }

    [Fact]
    public async Task TheDietsAreTheIndexedOnes()
    {
        var index = DietedIndex();
        var dto = await HandleAsync(index, "meaty");

        dto.ShouldNotBeNull().Diets.ShouldBe(Application.Common.DietCodes.ToCodes(index.Current.RecipesById[R("meaty")].Diets));
    }

    [Fact]
    public async Task ARecipeThatFitsNoDiet_ReturnsAnEmptyList_NotNull()
    {
        var dto = await HandleAsync(DietedIndex(), "unclassified");

        dto.ShouldNotBeNull().Diets.ShouldNotBeNull().ShouldBeEmpty();
    }

    [Fact]
    public async Task ARecipeThatIsNotInTheIndex_ReturnsAnEmptyList()
    {
        // "hidden" is readable from the database but is not in the loaded snapshot.
        var dto = await HandleAsync(DietedIndex(), "hidden");

        dto.ShouldNotBeNull().Diets.ShouldNotBeNull().ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheIndexIsNotLoaded_ReturnsAnEmptyList_AndDoesNotThrow()
    {
        var notLoaded = new CatalogueIndex(TimeProvider.System);
        notLoaded.IsReady.ShouldBeFalse();

        var dto = await HandleAsync(notLoaded, "plain");

        dto.ShouldNotBeNull().Diets.ShouldNotBeNull().ShouldBeEmpty();
        dto.Title.ShouldBe("plain en");
    }

}

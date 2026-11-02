using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Suggestions;

public sealed class DietSuggestionTests
{
    [Fact]
    public async Task LocalEngine_FiltersRecipesAndMenusByEverySelectedDiet()
    {
        var catalogue = new TestCatalogue()
            .Staple("salt")
            .Recipe("plain", Course.Main, "italian", ["tomato"])
            .Recipe("gluten", Course.Main, "italian", ["flour"])
            .Recipe("mediterranean", Course.Main, "greek", ["tomato"]);

        var snapshot = catalogue.Snapshot();
        var products = snapshot.Products
            .Select(product => product with
            {
                IsDietClassified = true,
                DietTraits = product.Id == P("flour") ? ProductDietTraits.Gluten : ProductDietTraits.None,
            })
            .ToList();
        var recipes = snapshot.Recipes
            .Select(recipe => recipe.Slug == "mediterranean" ? recipe with { IsMediterranean = true } : recipe)
            .ToList();
        var index = new CatalogueIndex(TimeProvider.System);
        index.Load(new CatalogueSnapshot(recipes, products));
        var engine = new LocalSuggestionEngine(index, new MatchingEngine(), new MenuBuilder());
        var query = new SuggestionQuery(Language.En, Items("tomato", "flour", "salt"))
        {
            Diets = Diet.Vegetarian | Diet.Mediterranean,
        };

        var response = await engine.SuggestAsync(query, TestContext.Current.CancellationToken);

        response.Recipes.Select(r => r.Slug).ShouldBe(["mediterranean"]);
        response.Menus.ShouldBeEmpty();
    }

    [Fact]
    public async Task LocalEngine_PreservesGateWhenDietRemovesEveryRecipe()
    {
        var catalogue = new TestCatalogue()
            .Staple("salt")
            .Recipe("meat", Course.Main, "italian", ["meat"])
            .Recipe("fish", Course.Main, "italian", ["fish"]);
        var snapshot = catalogue.Snapshot();
        var products = snapshot.Products.Select(product => product with
        {
            IsDietClassified = true,
            DietTraits = product.Id == P("meat") ? ProductDietTraits.Meat : ProductDietTraits.Fish,
        }).ToList();
        var index = new CatalogueIndex(TimeProvider.System);
        index.Load(new CatalogueSnapshot(snapshot.Recipes, products));
        var engine = new LocalSuggestionEngine(index, new MatchingEngine(), new MenuBuilder());

        var response = await engine.SuggestAsync(
            new SuggestionQuery(Language.En, Items("meat", "fish", "salt")) { Diets = Diet.Vegan },
            TestContext.Current.CancellationToken);

        response.Gate.ShouldBe(SuggestionGate.Recipes);
        response.Recipes.ShouldBeEmpty();
        response.Menus.ShouldBeEmpty();
    }
}

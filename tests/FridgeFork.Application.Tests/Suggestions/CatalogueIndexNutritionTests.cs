using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Suggestions;

/// <summary><see cref="CatalogueIndex.ApplyNutrition"/> and <see cref="CatalogueIndex.ApplyNutritionHidden"/>: in-place patches (plan 5.5).</summary>
public sealed class CatalogueIndexNutritionTests
{
    private static CatalogueNutritionRow Row(NutritionStatus status = NutritionStatus.High, decimal? kcal = 960m, bool needsReview = false, bool hidden = false) =>
        new(status, kcal, 40m, 100m, 30m, 4, needsReview, hidden);

    private static (CatalogueIndex Index, CatalogueSnapshot Snapshot) Loaded(CatalogueNutritionRow? soup = null, CatalogueNutritionRow? stew = null)
    {
        var snapshot = new TestCatalogue()
            .Product("tomato")
            .Product("onion")
            .Recipe("soup", Course.Main, "x", ["tomato"])
            .Recipe("stew", Course.Main, "x", ["onion"])
            .Snapshot();
        snapshot = snapshot with
        {
            Recipes = [.. snapshot.Recipes.Select(r => r with { Nutrition = r.Id == R("soup") ? soup : r.Id == R("stew") ? stew : null })],
        };
        var index = new CatalogueIndex(TimeProvider.System);
        index.Load(snapshot);
        return (index, snapshot);
    }

    private static RecipeNutritionPatch Patch(string recipe, NutritionStatus status, decimal? kcal, bool needsReview = false, int servings = 4) =>
        new(R(recipe), status, kcal is null ? null : new NutrientValues(kcal, 10m, 20m, 5m, 1m, 1m, 1m), servings, needsReview);

    [Fact]
    public void Load_ProjectsTheCardNutritionPerServing()
    {
        var (index, _) = Loaded(Row());

        var n = index.Current.RecipesById[R("soup")].Nutrition;
        n.ShouldNotBeNull();
        n.EnergyKcal.ShouldBe(240f);
        n.IsShownOnCards.ShouldBeTrue();
        n.CardEnergyKcal.ShouldBe(240);
        index.Current.RecipesById[R("stew")].Nutrition.ShouldBeNull();
    }

    [Theory]
    [InlineData(NutritionStatus.High, false, false, true)]
    [InlineData(NutritionStatus.Medium, false, false, true)]
    [InlineData(NutritionStatus.Low, false, false, false)]
    [InlineData(NutritionStatus.High, true, false, false)]
    [InlineData(NutritionStatus.High, false, true, false)]
    public void CardsShowOnlyHighAndMedium_NeverHiddenOnes(NutritionStatus status, bool needsReview, bool hidden, bool shown)
    {
        var card = RecipeCardNutrition.From(Row(status, needsReview: needsReview, hidden: hidden));

        card.ShouldNotBeNull();
        card.IsShownOnCards.ShouldBe(shown);
        (card.CardEnergyKcal is not null).ShouldBe(shown);
    }

    [Fact]
    public void AnUnavailableRow_HasNoCardNutrition() =>
        RecipeCardNutrition.From(Row(NutritionStatus.Unavailable, kcal: null)).ShouldBeNull();

    [Fact]
    public void ApplyNutrition_PatchesInPlace_WithoutRebuildingTheIndexVersion()
    {
        var (index, _) = Loaded(Row(NutritionStatus.Medium, 400m));
        var before = index.Current;
        var stewBefore = before.RecipesById[R("stew")].Nutrition;

        var patched = index.ApplyNutrition([Patch("soup", NutritionStatus.High, 1200m)]);

        patched.ShouldBe(1);
        index.Current.ShouldBeSameAs(before);
        index.Current.RecipesById[R("soup")].Nutrition!.EnergyKcal.ShouldBe(300f);
        index.Current.RecipesById[R("soup")].Nutrition!.Status.ShouldBe(NutritionStatus.High);
        index.Current.RecipesById[R("stew")].Nutrition.ShouldBe(stewBefore);
    }

    [Fact]
    public void ApplyNutrition_GivesARecipeWithoutARowItsFirstValues()
    {
        var (index, _) = Loaded();

        index.ApplyNutrition([Patch("stew", NutritionStatus.Medium, 800m)]);

        index.Current.RecipesById[R("stew")].Nutrition!.CardEnergyKcal.ShouldBe(200);
    }

    [Fact]
    public void ApplyNutrition_ToUnavailable_ClearsTheCardValues()
    {
        var (index, _) = Loaded(Row());

        index.ApplyNutrition([Patch("soup", NutritionStatus.Unavailable, null)]);

        index.Current.RecipesById[R("soup")].Nutrition.ShouldBeNull();
    }

    [Fact]
    public void ApplyNutrition_IgnoresUnknownRecipes_AndEmptyLists_AndAnUnloadedIndex()
    {
        var (index, _) = Loaded(Row());

        index.ApplyNutrition([]).ShouldBe(0);
        index.ApplyNutrition([Patch("ghost", NutritionStatus.High, 100m)]).ShouldBe(0);
        new CatalogueIndex(TimeProvider.System).ApplyNutrition([Patch("soup", NutritionStatus.High, 100m)]).ShouldBe(0);
    }

    [Fact]
    public void ApplyNutrition_PatchesTheNeedsReviewFlag()
    {
        var (index, _) = Loaded(Row());

        index.ApplyNutrition([Patch("soup", NutritionStatus.High, 960m, needsReview: true)]);

        var n = index.Current.RecipesById[R("soup")].Nutrition!;
        n.NeedsReview.ShouldBeTrue();
        n.IsShownOnCards.ShouldBeFalse();
    }

    [Fact]
    public void ApplyNutritionHidden_HidesAndUnhides_KeepingTheValues()
    {
        var (index, _) = Loaded(Row());

        index.ApplyNutritionHidden(R("soup"), true).ShouldBeTrue();
        var hidden = index.Current.RecipesById[R("soup")].Nutrition!;
        hidden.HiddenByAdmin.ShouldBeTrue();
        hidden.IsShownOnCards.ShouldBeFalse();
        hidden.EnergyKcal.ShouldBe(240f);

        index.ApplyNutritionHidden(R("soup"), false).ShouldBeTrue();
        index.Current.RecipesById[R("soup")].Nutrition!.IsShownOnCards.ShouldBeTrue();
        index.ApplyNutritionHidden(R("soup"), false).ShouldBeFalse(); // nothing changed
    }

    [Fact]
    public void TheHide_SurvivesALaterPatch()
    {
        var (index, _) = Loaded(Row());
        index.ApplyNutritionHidden(R("soup"), true);

        index.ApplyNutrition([Patch("soup", NutritionStatus.High, 2000m)]);

        var n = index.Current.RecipesById[R("soup")].Nutrition!;
        n.HiddenByAdmin.ShouldBeTrue();
        n.IsShownOnCards.ShouldBeFalse();
        n.EnergyKcal.ShouldBe(500f);
    }

    [Fact]
    public void AHideOnAnUnavailableRecipe_IsRememberedThroughALaterPatchToMedium()
    {
        var (index, _) = Loaded();

        index.ApplyNutritionHidden(R("stew"), true);
        index.Current.RecipesById[R("stew")].Nutrition.ShouldBeNull(); // Unavailable: no card value, but the hide is stored

        index.ApplyNutrition([Patch("stew", NutritionStatus.Medium, 800m)]);

        var n = index.Current.RecipesById[R("stew")].Nutrition!;
        n.HiddenByAdmin.ShouldBeTrue();
        n.IsShownOnCards.ShouldBeFalse();
    }

    [Fact]
    public void AnUnhideOfARecipeWithoutARow_IsANoOp()
    {
        var (index, _) = Loaded();

        index.ApplyNutritionHidden(R("stew"), false).ShouldBeFalse();
        index.ApplyNutritionHidden(R("ghost"), true).ShouldBeFalse();
        new CatalogueIndex(TimeProvider.System).ApplyNutritionHidden(R("stew"), true).ShouldBeFalse();
    }

    [Fact]
    public void APatch_IsNotLostByALaterPartialUpdate()
    {
        var (index, snapshot) = Loaded(Row(NutritionStatus.Medium, 400m));
        index.ApplyNutrition([Patch("soup", NutritionStatus.High, 1200m)]);
        index.ApplyNutritionHidden(R("stew"), true);

        // A partial refresh of an unrelated recipe rebuilds the version from the stored rows.
        index.Apply(new CatalogueSnapshot([snapshot.Recipes.Single(r => r.Id == R("stew"))], []), [R("stew")]);

        index.Current.RecipesById[R("soup")].Nutrition!.EnergyKcal.ShouldBe(300f);
    }
}

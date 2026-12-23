using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Nutrition;
using static FridgeFork.Application.Tests.Nutrition.NutritionTestData;

namespace FridgeFork.Application.Tests.Nutrition;

/// <summary><see cref="NutritionDisplay"/>: the recipe page's display rules (plan 5.4, 9).</summary>
public sealed class NutritionDisplayTests
{
    // 4 servings: per serving 240 kcal, P 12, C 30, F 8.5, fibre 0.075 (below half), sugars 6.
    private static readonly NutrientValues Total = new(960m, 48m, 120.4m, 34m, 0.3m, 24m, 1m);

    private static RecipeNutritionRecord Record(
        NutritionStatus status = NutritionStatus.High,
        NutrientValues? total = null,
        bool needsReview = false,
        bool hidden = false,
        int baseServings = 4,
        int? finalWeight = null,
        decimal? estimatedWeight = null,
        string? excludedJson = null,
        int linesTotal = 5,
        int linesCalculated = 5,
        IReadOnlyList<string>? sources = null) =>
        new(2, status, status == NutritionStatus.Unavailable ? null : total ?? Total, baseServings, excludedJson, linesTotal, linesCalculated, false, needsReview, hidden, Stamp, sources ?? ["fineli"])
        {
            FinalWeightGrams = finalWeight,
            EstimatedFinalWeightGrams = estimatedWeight,
        };

    private static string Name(int position, Guid productId) => $"name-{position}";

    private static RecipeNutritionDto? Page(RecipeNutritionRecord? record, int servings = 4, bool indexable = true, bool seesHidden = false) =>
        NutritionDisplay.ForRecipePage(record, servings, Name, indexable, seesHidden);

    [Fact]
    public void AMissingRow_GivesNull() => Page(null).ShouldBeNull();

    [Fact]
    public void Unavailable_GivesNull_EvenForAdmins()
    {
        Page(Record(NutritionStatus.Unavailable), seesHidden: false).ShouldBeNull();
        Page(Record(NutritionStatus.Unavailable), seesHidden: true).ShouldBeNull();
    }

    [Fact]
    public void ARowWithoutEnergy_GivesNull() =>
        Page(Record(total: new NutrientValues(null, 1m, 1m, 1m, 1m, 1m, 1m))).ShouldBeNull();

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void NeedsReviewOrHidden_GivesNullForThePublic_AndFlaggedValuesForAdmins(bool needsReview, bool hidden)
    {
        var record = Record(needsReview: needsReview, hidden: hidden);

        Page(record, seesHidden: false).ShouldBeNull();

        var admin = Page(record, seesHidden: true);
        admin.ShouldNotBeNull();
        admin.NeedsReview.ShouldBe(needsReview);
        admin.HiddenByAdmin.ShouldBe(hidden);
        admin.PerServing.EnergyKcal.ShouldBe(240);
        admin.JsonLd.ShouldBeNull(); // hidden values never reach the markup
    }

    [Theory]
    [InlineData(NutritionStatus.High)]
    [InlineData(NutritionStatus.Medium)]
    [InlineData(NutritionStatus.Low)]
    public void HighMediumAndLow_AreShownOnThePage(NutritionStatus status)
    {
        var dto = Page(Record(status));

        dto.ShouldNotBeNull();
        dto.Status.ShouldBe(status);
        dto.NeedsReview.ShouldBeFalse();
        dto.HiddenByAdmin.ShouldBeFalse();
    }

    [Theory]
    [InlineData(NutritionStatus.High, true, true, true)]
    [InlineData(NutritionStatus.Medium, true, true, false)]
    [InlineData(NutritionStatus.Low, true, true, false)]
    [InlineData(NutritionStatus.High, false, true, false)] // not indexable
    [InlineData(NutritionStatus.High, true, false, false)] // hidden from the public (admin view)
    public void JsonLd_OnlyForHigh_Indexable_PublicValues(NutritionStatus status, bool indexable, bool isPublic, bool expected)
    {
        var record = Record(status, hidden: !isPublic);

        var dto = Page(record, indexable: indexable, seesHidden: !isPublic);

        dto.ShouldNotBeNull();
        (dto.JsonLd is not null).ShouldBe(expected);
    }

    [Fact]
    public void JsonLd_FormatsCaloriesAndGrams_AndLeavesOutValuesBelowHalf()
    {
        var dto = Page(Record());

        var ld = dto!.JsonLd!;
        ld.Calories.ShouldBe("240 calories");
        ld.ProteinContent.ShouldBe("12 g");
        ld.CarbohydrateContent.ShouldBe("30 g");
        ld.FatContent.ShouldBe("8.5 g");
        ld.FiberContent.ShouldBeNull();
        ld.SugarContent.ShouldBe("6 g");
        ld.ServingSize.ShouldBe("1 serving");
    }

    [Fact]
    public void JsonLd_IsNull_WithoutEnergy() =>
        NutritionDisplay.JsonLd(new NutritionDisplayValuesDto(null, null, null, null, null, null)).ShouldBeNull();

    [Fact]
    public void Rounding_FollowsThePlan_AndFlagsTraces()
    {
        var dto = Page(Record())!;

        dto.PerServing.EnergyKcal.ShouldBe(240);
        dto.PerServing.ProteinG.ShouldBe(new NutritionGramsDto(12m, false));
        dto.PerServing.FatG.ShouldBe(new NutritionGramsDto(8.5m, false));
        dto.PerServing.FibreG.ShouldBe(new NutritionGramsDto(0.5m, true));
    }

    [Fact]
    public void ANutrientThatIsNotKnown_StaysNull_NotZero()
    {
        var dto = Page(Record(total: new NutrientValues(960m, 48m, null, 34m, null, null, null)))!;

        dto.PerServing.CarbohydrateG.ShouldBeNull();
        dto.PerServing.FibreG.ShouldBeNull();
        dto.PerServing.SugarsG.ShouldBeNull();
        dto.JsonLd!.CarbohydrateContent.ShouldBeNull();
    }

    [Theory]
    [InlineData(4, 960, 240)]
    [InlineData(8, 1920, 240)]
    [InlineData(2, 480, 240)]
    [InlineData(1, 240, 240)]
    public void PerServing_StaysFixed_WholeRecipeScalesWithTheServings(int servings, int whole, int perServing)
    {
        var dto = Page(Record(), servings)!;

        dto.PerServing.EnergyKcal.ShouldBe(perServing);
        dto.WholeRecipe.EnergyKcal.ShouldBe(whole);
        dto.WholeRecipeServings.ShouldBe(servings);
        dto.BaseServings.ShouldBe(4);
    }

    [Fact]
    public void ZeroServings_FallBackToTheBaseServings()
    {
        var dto = NutritionDisplay.Build(Record(), 0, Name);

        dto.WholeRecipeServings.ShouldBe(4);
        dto.WholeRecipe.EnergyKcal.ShouldBe(960);
    }

    [Fact]
    public void Per100G_OnlyWithAFinalWeight()
    {
        Page(Record())!.Per100G.ShouldBeNull();
        Page(Record(finalWeight: 0))!.Per100G.ShouldBeNull();

        var dto = Page(Record(finalWeight: 800))!;
        dto.Per100G.ShouldNotBeNull();
        dto.Per100G.EnergyKcal.ShouldBe(120);
    }

    [Theory]
    [InlineData(800, null, 120, Per100GSource.Entered)]
    [InlineData(800, 400.0, 120, Per100GSource.Entered)] // the entered weight beats the stored estimate
    [InlineData(null, 400.0, 240, Per100GSource.Estimated)]
    [InlineData(0, 400.0, 240, Per100GSource.Estimated)]
    public void Per100G_Source_EnteredWins_ElseTheEstimate(int? entered, double? estimate, int kcal, Per100GSource source)
    {
        var dto = Page(Record(finalWeight: entered, estimatedWeight: (decimal?)estimate))!;

        dto.Per100G!.EnergyKcal.ShouldBe(kcal);
        dto.Per100GSource.ShouldBe(source);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(null, 0.0)]
    [InlineData(null, -5.0)]
    [InlineData(0, 0.0)]
    public void Per100G_AndItsSource_AreBothNull_WithoutAUsableWeight(int? entered, double? estimate)
    {
        var dto = Page(Record(finalWeight: entered, estimatedWeight: (decimal?)estimate))!;

        dto.Per100G.ShouldBeNull();
        dto.Per100GSource.ShouldBeNull();
    }

    [Fact]
    public void Per100GSource_IsNull_WhenThereAreNoTotals_EvenWithAWeight()
    {
        var dto = NutritionDisplay.Build(Record(NutritionStatus.Unavailable, finalWeight: 800, estimatedWeight: 400m), 4, Name);

        dto.Per100G.ShouldBeNull();
        dto.Per100GSource.ShouldBeNull();
    }

    [Fact]
    public void ExcludedNames_ComeByPosition_AndOptionalLinesAreSeparate()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new[]
        {
            new { position = 5, productId = Id(1), reason = "noDensity" },
            new { position = 2, productId = Id(1), reason = "noAmount" },
            new { position = 4, productId = Id(2), reason = "optional" },
        });

        var dto = Page(Record(NutritionStatus.Low, excludedJson: json, linesTotal: 6, linesCalculated: 4))!;

        dto.Excluded.Select(e => (e.Position, e.Name, e.Reason)).ShouldBe(
        [
            (2, "name-2", NutritionExclusionReason.NoAmount),
            (5, "name-5", NutritionExclusionReason.NoDensity),
        ]);
        dto.OptionalExcluded.ShouldHaveSingleItem().Name.ShouldBe("name-4");
        dto.ExcludedCount.ShouldBe(2);
    }

    [Fact]
    public void ExcludedCount_UsesTheLineCounts_WhenTheStoredListIsShorter()
    {
        var dto = Page(Record(NutritionStatus.Low, linesTotal: 10, linesCalculated: 4))!;

        dto.ExcludedCount.ShouldBe(6);
        dto.Excluded.ShouldBeEmpty();
    }

    [Fact]
    public void Sources_AreDistinct_TrimmedAndOrdinalOrdered()
    {
        var dto = Page(Record(sources: ["usda-sr", " fineli ", "fineli", "", "admin"]))!;

        dto.Sources.ShouldBe(["admin", "fineli", "usda-sr"]);
    }

    [Fact]
    public void TheAdminView_BuildsEveryValue_WhateverTheFlags()
    {
        var dto = NutritionDisplay.Build(Record(NutritionStatus.Unavailable), 4, Name);

        dto.Status.ShouldBe(NutritionStatus.Unavailable);
        dto.PerServing.EnergyKcal.ShouldBeNull();
        dto.JsonLd.ShouldBeNull();
    }
}

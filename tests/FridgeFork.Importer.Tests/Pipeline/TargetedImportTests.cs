using FridgeFork.Application.Translation;
using FridgeFork.Importer.Mapping;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Support;

namespace FridgeFork.Importer.Tests.Pipeline;

/// <summary>The pure helpers of the <c>import-ids</c> verb. No AI, no database, no network.</summary>
public sealed class TargetedImportTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private Staging NewStaging() => new(_dir.File("stage"));

    /// <summary>A recipe that passes the Quality filter: ingredients, steps, 80+ instruction characters, all names mapped.</summary>
    private static MappedRecipe Good(int id) =>
        Make.Recipe(id, steps: [new string('a', 50), new string('b', 50)]);

    // ------------------------------------------------------------ ParseIds

    [Theory]
    [InlineData("1,2,3", new[] { "1", "2", "3" })]
    [InlineData("1 2 3", new[] { "1", "2", "3" })]
    [InlineData("1, 2 ,3;4", new[] { "1", "2", "3", "4" })]
    [InlineData("  7 ,, 8  ", new[] { "7", "8" })]
    [InlineData("10,9,2", new[] { "2", "9", "10" })]
    public void ParseIds_SplitsOnCommasSpacesAndSemicolons_OrderedNumerically(string raw, string[] expected)
    {
        TargetedImport.ParseIds([raw]).ShouldBe(expected);
    }

    [Fact]
    public void ParseIds_RepeatedTokensAcrossArguments_AreDistinct()
    {
        TargetedImport.ParseIds(["5", "3,5", "3 5 100", "100"]).ShouldBe(["3", "5", "100"]);
    }

    [Fact]
    public void ParseIds_NullOrEmpty_GivesNoIds()
    {
        TargetedImport.ParseIds(null).ShouldBeEmpty();
        TargetedImport.ParseIds([]).ShouldBeEmpty();
        TargetedImport.ParseIds(["", " ,, "]).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1,two,3")]
    [InlineData("-5")]
    [InlineData("1.5")]
    [InlineData("+7")]
    [InlineData("99999999999")]
    public void ParseIds_ANonNumber_ThrowsArgumentException(string raw)
    {
        Should.Throw<ArgumentException>(() => TargetedImport.ParseIds([raw]));
    }

    // ------------------------------------------------------------ ParseCuisine

    [Theory]
    [InlineData("nordic", "Nordic")]
    [InlineData("NORDIC", "Nordic")]
    [InlineData("Nordic", "Nordic")]
    [InlineData("  nordic  ", "Nordic")]
    [InlineData("centraleuropean", "CentralEuropean")]
    [InlineData("SOUTHEASTASIAN", "SoutheastAsian")]
    [InlineData("middleEastern", "MiddleEastern")]
    public void ParseCuisine_IsCaseInsensitive_AndReturnsTheVocabularyCode(string text, string expected)
    {
        TargetedImport.ParseCuisine(text).ShouldBe(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("klingon")]
    [InlineData("Central European")]
    [InlineData("nordics")]
    public void ParseCuisine_UnknownValues_GiveNull(string? text)
    {
        TargetedImport.ParseCuisine(text).ShouldBeNull();
    }

    [Fact]
    public void ParseCuisine_EveryVocabularyCode_RoundTripsInAnyCase()
    {
        foreach (var code in ClassificationVocabulary.Cuisine.All)
        {
            TargetedImport.ParseCuisine(code.ToLowerInvariant()).ShouldBe(code);
            TargetedImport.ParseCuisine(code.ToUpperInvariant()).ShouldBe(code);
        }
    }

    // ------------------------------------------------------------ Resolve

    [Fact]
    public void Resolve_GoodIdsComeBackInSourceOrder_RegardlessOfTheRequestOrder()
    {
        var catalogue = Make.Catalogue(Good(30), Good(5), Good(12));

        var result = TargetedImport.Resolve(catalogue, ["30", "5", "12"]);

        result.Recipes.Select(r => r.ExternalId).ShouldBe(["5", "12", "30"]);
        result.Skipped.ShouldBeEmpty();
    }

    [Fact]
    public void Resolve_AMissingId_IsSkippedWithAReason()
    {
        var result = TargetedImport.Resolve(Make.Catalogue(Good(1)), ["1", "999"]);

        result.Recipes.Select(r => r.ExternalId).ShouldBe(["1"]);
        var skipped = result.Skipped.ShouldHaveSingleItem();
        skipped.Id.ShouldBe("999");
        skipped.Reason.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Resolve_ARecipeWithNoIngredients_IsSkippedWithAReason()
    {
        var empty = Make.Recipe(2, products: [], steps: [new string('a', 50), new string('b', 50)]);

        var result = TargetedImport.Resolve(Make.Catalogue(Good(1), empty), ["1", "2"]);

        result.Recipes.Select(r => r.ExternalId).ShouldBe(["1"]);
        var skipped = result.Skipped.ShouldHaveSingleItem();
        skipped.Id.ShouldBe("2");
        skipped.Reason.ShouldContain("no ingredients");
    }

    [Fact]
    public void Resolve_ARecipeWithAnUnmappedIngredient_IsSkippedWithAReason()
    {
        var unmapped = Good(3) with { UnmappedIngredientLines = 1 };

        var result = TargetedImport.Resolve(Make.Catalogue(Good(1), unmapped), ["1", "3"]);

        result.Recipes.Select(r => r.ExternalId).ShouldBe(["1"]);
        var skipped = result.Skipped.ShouldHaveSingleItem();
        skipped.Id.ShouldBe("3");
        skipped.Reason.ShouldContain("ingredient name not usable");
    }

    [Fact]
    public void Resolve_MixedRequest_SeparatesGoodFromEachKindOfSkip()
    {
        var noIngredients = Make.Recipe(2, products: [], steps: [new string('a', 50), new string('b', 50)]);
        var unmapped = Good(3) with { UnmappedIngredientLines = 2 };
        var catalogue = Make.Catalogue(Good(4), noIngredients, unmapped, Good(1));

        var result = TargetedImport.Resolve(catalogue, ["1", "2", "3", "4", "77"]);

        result.Recipes.Select(r => r.ExternalId).ShouldBe(["1", "4"]);
        result.Skipped.Select(s => s.Id).ShouldBe(["2", "3", "77"]);
        result.Skipped.ShouldAllBe(s => !string.IsNullOrWhiteSpace(s.Reason));
    }

    // ------------------------------------------------------------ ApplyCuisine

    private static ClassifiedRecipe Classified(string key, string cuisine) => new(key, "Main", cuisine, "Easy");

    private static int LineCount(Staging staging) =>
        File.ReadAllLines(staging.ClassifiedRecipes.FilePath).Count(l => !string.IsNullOrWhiteSpace(l));

    [Fact]
    public void ApplyCuisine_AppendsOneLineOnlyForADifferingCuisine()
    {
        var staging = NewStaging();
        staging.ClassifiedRecipes.Append([Classified("1", "Italian"), Classified("2", "Nordic"), Classified("3", "Greek")]);
        var recipes = new[] { Good(1), Good(2), Good(3) };

        var changed = TargetedImport.ApplyCuisine(staging, recipes, "Nordic");

        changed.ShouldBe(2); // recipe 2 already Nordic
        LineCount(staging).ShouldBe(3 + 2);
        var all = staging.ClassifiedRecipes.LoadAll();
        all["1"].Cuisine.ShouldBe("Nordic");
        all["2"].Cuisine.ShouldBe("Nordic");
        all["3"].Cuisine.ShouldBe("Nordic");
    }

    [Fact]
    public void ApplyCuisine_KeepsCourseAndDifficulty_AndTheLastLineWinsInLoadAll()
    {
        var staging = NewStaging();
        staging.ClassifiedRecipes.Append([new ClassifiedRecipe("1", "Dessert", "Italian", "Hard")]);

        TargetedImport.ApplyCuisine(staging, [Good(1)], "Nordic");

        var loaded = staging.ClassifiedRecipes.LoadAll().ShouldHaveSingleItem().Value;
        loaded.Cuisine.ShouldBe("Nordic");
        loaded.Course.ShouldBe("Dessert");
        loaded.Difficulty.ShouldBe("Hard");
        File.ReadAllLines(staging.ClassifiedRecipes.FilePath)[0].ShouldContain("Italian"); // the earlier AI line stays in the file
    }

    [Fact]
    public void ApplyCuisine_ASecondCall_AppendsNothing()
    {
        var staging = NewStaging();
        staging.ClassifiedRecipes.Append([Classified("1", "Italian"), Classified("2", "Greek")]);
        var recipes = new[] { Good(1), Good(2) };
        TargetedImport.ApplyCuisine(staging, recipes, "Nordic").ShouldBe(2);
        var linesAfterFirst = LineCount(staging);

        var second = TargetedImport.ApplyCuisine(staging, recipes, "Nordic");

        second.ShouldBe(0);
        LineCount(staging).ShouldBe(linesAfterFirst);
    }

    [Fact]
    public void ApplyCuisine_RecipesWithNoStagedClassification_AreLeftAlone()
    {
        var staging = NewStaging();
        staging.ClassifiedRecipes.Append([Classified("1", "Italian")]);

        var changed = TargetedImport.ApplyCuisine(staging, [Good(1), Good(2)], "Nordic");

        changed.ShouldBe(1);
        staging.ClassifiedRecipes.LoadAll().Keys.ShouldBe(["1"]);
    }

    [Fact]
    public void ApplyCuisine_OtherRecipesInTheFile_AreUntouched()
    {
        var staging = NewStaging();
        staging.ClassifiedRecipes.Append([Classified("1", "Italian"), Classified("9", "French")]);

        TargetedImport.ApplyCuisine(staging, [Good(1)], "Nordic");

        staging.ClassifiedRecipes.LoadAll()["9"].Cuisine.ShouldBe("French");
    }

    // ------------------------------------------------------------ AddToSelection

    [Fact]
    public void AddToSelection_WithNoExistingFile_StartsOneFromTheIds()
    {
        var result = TargetedImport.AddToSelection(null, ["4", "8"]);

        result.Keys.ShouldBe(["4", "8"]);
        result.Count.ShouldBe(2);
    }

    [Fact]
    public void AddToSelection_IsAppendOnly_KeepsTheOrderAndTheRequestedCount()
    {
        var existing = new SelectionFile(500, ["9", "2", "5"]);

        var result = TargetedImport.AddToSelection(existing, ["7", "1"]);

        result.Keys.ShouldBe(["9", "2", "5", "7", "1"]);
        result.Count.ShouldBe(500);
    }

    [Fact]
    public void AddToSelection_NeverDuplicatesAKey()
    {
        var existing = new SelectionFile(3, ["1", "2", "3"]);

        var result = TargetedImport.AddToSelection(existing, ["2", "4", "4", "1"]);

        result.Keys.ShouldBe(["1", "2", "3", "4"]);
        result.Keys.Distinct().Count().ShouldBe(result.Keys.Count);
    }

    [Fact]
    public void AddToSelection_DoesNotMutateTheExistingSelection()
    {
        var existing = new SelectionFile(2, ["1", "2"]);

        TargetedImport.AddToSelection(existing, ["3"]);

        existing.Keys.ShouldBe(["1", "2"]);
    }
}

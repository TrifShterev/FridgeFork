using FridgeFork.Application.RecipeImages;

namespace FridgeFork.Application.Tests.RecipeImages.PhotoSearch;

/// <summary>The stock-photo search queries of a recipe title (pure, no I/O).</summary>
public sealed class PhotoSearchQueryTests
{
    [Fact]
    public void AMultiWordTitle_GivesTheFullTitle_ThenTheCoreDish()
    {
        PhotoSearchQuery.Build("Stuffed Mushrooms with Fillet and Processed Cheese").ShouldBe(
            ["Stuffed Mushrooms with Fillet and Processed Cheese", "Stuffed Mushrooms"]);
    }

    [Fact]
    public void ATitleThatIsAlreadyTheCoreDish_GivesOneQuery()
    {
        PhotoSearchQuery.Build("Pizza").ShouldBe(["Pizza"]);
        PhotoSearchQuery.Build("Apple Pie").ShouldBe(["Apple Pie"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("()")]
    [InlineData("\"\"")]
    public void ABlankTitle_GivesNoQuery(string? title) => PhotoSearchQuery.Build(title).ShouldBeEmpty();

    [Fact]
    public void QuotesAndBrackets_AreRemovedFromTheFullTitle_TheWordsInsideKept()
    {
        PhotoSearchQuery.Normalise("\"Crispy\" Potato (classic) [old-school] {rustic}").ShouldBe("Crispy Potato classic old-school rustic");
    }

    [Fact]
    public void AnApostropheInsideAWord_IsKept()
    {
        PhotoSearchQuery.Normalise("Grandma's Apple Pie").ShouldBe("Grandma's Apple Pie");
        PhotoSearchQuery.Build("Grandma's Apple Pie").ShouldBe(["Grandma's Apple Pie"]);
    }

    [Fact]
    public void ACurlyApostropheInsideAWord_IsKeptAsAStraightOne()
    {
        PhotoSearchQuery.Normalise("Grandma’s Apple Pie").ShouldBe("Grandma's Apple Pie");
    }

    [Fact]
    public void BracketedText_LeftOutOfTheCoreDish()
    {
        PhotoSearchQuery.Core("\"Grandma's\" Apple Pie (classic) [old]").ShouldBe("Grandma's Apple Pie");
    }

    [Theory]
    [InlineData("Chicken in Garlic Sauce", "Chicken")]
    [InlineData("Chicken IN Garlic Sauce", "Chicken")]
    [InlineData("Beef by the Bowl", "Beef")]
    [InlineData("Rice Under Lid", "Rice")]
    [InlineData("Soup for Kids", "Soup")]
    [InlineData("Pasta à la Carbonara", "Pasta")]
    [InlineData("Pasta À LA Carbonara", "Pasta")]
    [InlineData("Pasta a la Carbonara", "Pasta")]
    [InlineData("Tart on Sunday", "Tart")]
    public void TheJoiningWords_EndTheCoreDish(string title, string core) => PhotoSearchQuery.Core(title).ShouldBe(core);

    [Theory]
    [InlineData("Apple Pie - Grandma Style", "Apple Pie")]
    [InlineData("Apple Pie – Classic", "Apple Pie")]
    [InlineData("Apple Pie — Classic", "Apple Pie")]
    [InlineData("Apple Pie, Classic", "Apple Pie")]
    public void ASpacedDashOrAComma_EndsTheCoreDish(string title, string core) => PhotoSearchQuery.Core(title).ShouldBe(core);

    [Theory]
    [InlineData("Stir-fry Noodles")]
    [InlineData("Withers Pie")]
    [InlineData("Ingredient Soup")]
    [InlineData("Onion-based Sauce")]
    public void AnInWordHyphenOrAWordThatContainsAJoiner_IsNotACut(string title)
    {
        PhotoSearchQuery.Build(title).ShouldBe([title]);
    }

    [Fact]
    public void AnInWordHyphen_KeepsTheHyphenInTheCoreQuery()
    {
        PhotoSearchQuery.Core("Stir-fry Noodles with Egg").ShouldBe("Stir-fry Noodles");
    }

    [Fact]
    public void TheCoreDish_HasAtMostFourWords()
    {
        PhotoSearchQuery.Core("One Two Three Four Five Six").ShouldBe("One Two Three Four");
        PhotoSearchQuery.Build("One Two Three Four Five Six").ShouldBe(["One Two Three Four Five Six", "One Two Three Four"]);
    }

    [Fact]
    public void EveryQuery_IsAtMost100Characters_AndCutAtAWordBoundary()
    {
        var title = string.Join(' ', Enumerable.Range(1, 60).Select(i => "word" + i));

        var queries = PhotoSearchQuery.Build(title);

        queries.Count.ShouldBe(2);
        var full = queries[0];
        full.Length.ShouldBeLessThanOrEqualTo(PhotoSearchQuery.MaxQueryLength);
        title.ShouldStartWith(full);
        title[full.Length].ShouldBe(' ', "the cut must fall between two words");
        queries[1].Length.ShouldBeLessThanOrEqualTo(PhotoSearchQuery.MaxQueryLength);
    }

    [Fact]
    public void ASingleVeryLongWord_IsCutToTheLimitWithoutAnyBoundary()
    {
        var word = new string('x', 150);

        var full = PhotoSearchQuery.Normalise(word);

        full.Length.ShouldBe(PhotoSearchQuery.MaxQueryLength);
    }

    [Fact]
    public void AFullTitleOfExactlyTheLimit_IsKeptWhole()
    {
        var title = new string('a', PhotoSearchQuery.MaxQueryLength);

        PhotoSearchQuery.Normalise(title).ShouldBe(title);
    }

    [Fact]
    public void WhitespaceAndControlCharacters_CollapseToSingleSpaces()
    {
        PhotoSearchQuery.Normalise("  Tomato \t\r\n  Soup\u0007  ").ShouldBe("Tomato Soup");
    }
}

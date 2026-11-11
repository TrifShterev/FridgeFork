using FridgeFork.Application.RecipeImages;

namespace FridgeFork.Application.Tests.RecipeImages.PhotoSearch;

/// <summary>The credit stored on a recipe (<c>Recipe.ImageAttribution</c>, nvarchar(50)): single line, at most 50, never a broken surrogate pair.</summary>
public sealed class StockPhotoAttributionTests
{
    [Fact]
    public void ALongCredit_IsCutToFiftyCharacters()
    {
        var clean = StockPhotoAttribution.Clean(new string('j', 120));

        clean.Length.ShouldBe(StockPhotoAttribution.MaxLength);
    }

    [Fact]
    public void ACutThatWouldSplitASurrogatePair_DropsTheHalfPair()
    {
        // 49 letters then an emoji (two UTF-16 units): the 50-character cut would fall between the two halves.
        var text = new string('a', 49) + "\U0001F373";

        var clean = StockPhotoAttribution.Clean(text);

        clean.ShouldBe(new string('a', 49));
        char.IsHighSurrogate(clean[^1]).ShouldBeFalse();
    }

    [Fact]
    public void AWholeSurrogatePairInsideTheLimit_IsKept()
    {
        var text = new string('a', 10) + "\U0001F373";

        StockPhotoAttribution.Clean(text).ShouldBe(text);
    }

    [Fact]
    public void ControlCharactersAndExtraWhiteSpace_AreRemoved()
    {
        StockPhotoAttribution.Clean("  Jane\u0000\tDoe\r\n  /  Pixabay\u0007 ").ShouldBe("Jane Doe / Pixabay");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \t\r\n")]
    [InlineData("\u0001\u0002")]
    public void ABlankCredit_IsEmpty_AndStorageFallsBackToFoodiesFeed(string? text)
    {
        StockPhotoAttribution.Clean(text).ShouldBeEmpty();
        StockPhotoAttribution.ForStorage(text).ShouldBe("FoodiesFeed");
    }

    [Fact]
    public void ForStorage_KeepsAShortCreditAsIs()
    {
        StockPhotoAttribution.ForStorage("jane / Pixabay").ShouldBe("jane / Pixabay");
    }

    [Fact]
    public void ForStorage_CutsALongCreditToFifty()
    {
        var stored = StockPhotoAttribution.ForStorage(new string('k', 80));

        stored.Length.ShouldBe(StockPhotoAttribution.MaxLength);
    }

    [Fact]
    public void AFoodiesFeedCredit_IsStoredUnchanged()
    {
        StockPhotoAttribution.ForStorage(StockPhotoAttribution.FoodiesFeed).ShouldBe("FoodiesFeed");
    }
}

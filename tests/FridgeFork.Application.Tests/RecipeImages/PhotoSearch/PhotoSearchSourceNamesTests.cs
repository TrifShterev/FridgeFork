using FridgeFork.Application.RecipeImages;

namespace FridgeFork.Application.Tests.RecipeImages.PhotoSearch;

/// <summary>
/// The slug-to-source rule the backfill uses to tell a search source's photo (throttle handling, download cap) from a
/// FoodiesFeed one. Pure.
/// </summary>
public sealed class PhotoSearchSourceNamesTests
{
    [Theory]
    [InlineData("wikimedia-1", "wikimedia")]
    [InlineData("wikimedia-4242", "wikimedia")]
    [InlineData("pixabay-9", "pixabay")]
    public void ASourcePrefixedSlug_NamesItsSource(string slug, string expected)
    {
        PhotoSearchSourceNames.OfSlug(slug).ShouldBe(expected);
    }

    [Theory]
    [InlineData("wikimedia")]
    [InlineData("wikimedia-")]
    [InlineData("pixabay-")]
    [InlineData("foodiesfeed-x")]
    [InlineData("pizza-salami-close-up")]
    [InlineData("wikimediafoo-1")]
    [InlineData("")]
    public void AnySlugWithoutAKnownSourcePrefix_NamesNoSource(string slug)
    {
        PhotoSearchSourceNames.OfSlug(slug).ShouldBeNull();
    }

    [Fact]
    public void ANullSlug_NamesNoSource()
    {
        PhotoSearchSourceNames.OfSlug(null).ShouldBeNull();
    }
}

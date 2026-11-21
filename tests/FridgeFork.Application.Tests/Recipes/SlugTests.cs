using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Tests.Recipes;

/// <summary>Reserved route segments and <see cref="Slug.WithSuffix"/> normalisation.</summary>
public sealed class SlugTests
{
    [Theory]
    [InlineData("browse")]
    [InlineData("facets")]
    [InlineData("sitemap-feed")]
    [InlineData("featured")]
    [InlineData("cuisine")]
    [InlineData("course")]
    [InlineData("search")]
    public void FromTitle_ReservedWord_GetsRecipeSuffix(string title)
    {
        Assert.True(Slug.IsReserved(title));
        Assert.Equal(title + "-recipe", Slug.FromTitle(title));
    }

    [Fact]
    public void FromTitle_ReservedWordAsPartOfLongerTitle_IsUnchanged() =>
        Assert.Equal("browse-all", Slug.FromTitle("Browse all"));

    [Theory]
    [InlineData("x", "epi:12509", "x-epi-12509")]
    [InlineData("x", "EPI:ABC", "x-epi-abc")]
    [InlineData("x", "a  b::c", "x-a-b-c")]
    [InlineData("x", "::a::", "x-a")]
    [InlineData("x", "---", "x-x")]
    [InlineData("x", ":::", "x-x")]
    [InlineData("x", "2", "x-2")]
    public void WithSuffix_NormalisesTheSuffix(string slug, string suffix, string expected) =>
        Assert.Equal(expected, Slug.WithSuffix(slug, suffix));

    [Fact]
    public void WithSuffix_KeepsTheMaxLengthCap_AndOnlySafeCharacters()
    {
        var longSlug = new string('a', Slug.MaxLength);

        var result = Slug.WithSuffix(longSlug, "epi:12509");

        Assert.True(result.Length <= Slug.MaxLength);
        Assert.EndsWith("-epi-12509", result);
        Assert.Matches("^[a-z0-9-]+$", result);
    }

    [Fact]
    public void WithSuffix_TrailingHyphenBeforeTruncation_IsNotDoubled()
    {
        var slug = new string('a', 89) + "-" + new string('b', 10);

        var result = Slug.WithSuffix(slug, "epi:1");

        Assert.DoesNotContain("--", result);
        Assert.True(result.Length <= Slug.MaxLength);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void WithSuffix_BlankSuffix_Throws(string? suffix) =>
        Assert.ThrowsAny<ArgumentException>(() => Slug.WithSuffix("x", suffix!));
}

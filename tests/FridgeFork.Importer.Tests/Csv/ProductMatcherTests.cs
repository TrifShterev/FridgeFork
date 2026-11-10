using FridgeFork.Importer.Csv;

namespace FridgeFork.Importer.Tests.Csv;

/// <summary>Matching the structurer's English product names to the products already in the database.</summary>
public sealed class ProductMatcherTests
{
    private static Guid Id(int n) => new(n, 0, 0, new byte[8]);

    private static readonly Guid Tomato = Id(1);
    private static readonly Guid Plum = Id(2);
    private static readonly Guid Potato = Id(3);

    private static ProductMatcher Matcher() =>
        ProductMatcher.Of(new[]
        {
            (Plum, "Plum", new[] { "tomato" }),          // a synonym that equals another product's name
            (Tomato, "Tomato", Array.Empty<string>()),
            (Potato, "Potato", new[] { "spud" }),
        });

    [Fact]
    public void ANameMatch_BeatsASynonymMatch_WhateverTheOrder()
    {
        Matcher().Match("tomato").ShouldBe(Tomato);
    }

    [Fact]
    public void ASynonym_MatchesWhenNoNameDoes()
    {
        Matcher().Match("spud").ShouldBe(Potato);
    }

    [Theory]
    [InlineData("tomatoes")]   // plural of the name
    [InlineData("Tomatoes")]
    [InlineData("TOMATO")]     // case-insensitive
    [InlineData("  tomato  ")] // trimmed
    [InlineData("Tomato")]
    public void PluralCaseAndSpacing_AreTolerated(string input)
    {
        Matcher().Match(input).ShouldBe(Tomato);
    }

    [Fact]
    public void AnUnknownOrBlankName_MatchesNothing()
    {
        Matcher().Match("dragonfruit").ShouldBeNull();
        Matcher().Match("   ").ShouldBeNull();
    }

    [Fact]
    public void ProductCount_IsTheNumberOfProducts()
    {
        Matcher().ProductCount.ShouldBe(3);
    }

    [Theory]
    [InlineData("tomatoes", "tomato")]
    [InlineData("cherries", "cherry")]
    [InlineData("carrots", "carrot")]
    [InlineData("bean sprouts", "bean sprout")]   // only the last word is singularised
    [InlineData("glass", "glass")]                 // "ss" is not a plural
    [InlineData("hummus", "hummus")]               // "us" is not a plural
    [InlineData("ham", "ham")]                     // too short to change
    [InlineData("olive oil", "olive oil")]
    public void Singular_IsASimpleEnglishSingularOfTheLastWord(string plural, string singular)
    {
        ProductMatcher.Singular(plural).ShouldBe(singular);
    }
}

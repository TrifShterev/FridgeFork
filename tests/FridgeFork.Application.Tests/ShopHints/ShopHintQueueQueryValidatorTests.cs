using FridgeFork.Application.Admin.Retailers;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.ShopHints;

/// <summary>The <c>q</c> rule of the shop-hint queue query: trimmed, at most 100 characters, one line of plain text.</summary>
public sealed class ShopHintQueueQueryValidatorTests
{
    private static readonly ShopHintQueueQueryValidator Validator = new();

    private static bool IsValid(string? q) => Validator.Validate(new ShopHintQueueQuery(Language.Fi, null, null, null, q)).IsValid;

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    [InlineData("tomato")]
    [InlineData("домат")]
    [InlineData("  tomato  ")]
    public void Q_NullBlankOrPlain_IsValid(string? q) => IsValid(q).ShouldBeTrue();

    [Fact]
    public void Q_Of100CharactersAfterTrim_IsValid_EvenWithSurroundingSpaces() =>
        IsValid("  " + new string('a', 100) + "  ").ShouldBeTrue();

    [Fact]
    public void Q_Of101CharactersAfterTrim_IsInvalid() => IsValid(new string('a', 101)).ShouldBeFalse();

    [Theory]
    [InlineData("to\nmato")]
    [InlineData("to\r\nmato")]
    [InlineData("to\tmato")]
    [InlineData("tomato\0")]
    [InlineData("tomato‮")]
    [InlineData("‎tomato")]
    [InlineData("⁦tomato⁩")]
    public void Q_MultiLineControlOrBidi_IsInvalid(string q) => IsValid(q).ShouldBeFalse();
}

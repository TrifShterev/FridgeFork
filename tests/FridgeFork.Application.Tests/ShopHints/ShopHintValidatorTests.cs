using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.ShopHints;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.ShopHints;

/// <summary>Pack bounds, term rules, confidence and key matching of the shop-hint answer validator.</summary>
public sealed class ShopHintValidatorTests
{
    private static ShopHintProductInput Source(string key) =>
        new(key, "Pantry", false, new ShopHintNames("Name " + key, []), null, null);

    private static ShopHintResultPayload Item(string key, string term = "milk", double amount = 1, string unit = "Litre", double confidence = 0.5) =>
        new(key, term, amount, unit, confidence);

    private static AiBatchResult<ShopHint> Validate(IReadOnlyList<string> sent, params ShopHintResultPayload[] answer) =>
        ShopHintValidator.Validate(sent.Select(Source).ToList(), new ShopHintOutputPayload(answer), TranslationLanguage.En);

    private static AiBatchResult<ShopHint> One(ShopHintResultPayload item) => Validate(["k1"], item);

    // ------------------------------------------------------------------ pack bounds

    [Theory]
    [InlineData("Gram", 1, true)]
    [InlineData("Gram", 25000, true)]
    [InlineData("Gram", 0.99, false)]
    [InlineData("Gram", 25000.01, false)]
    [InlineData("Millilitre", 1, true)]
    [InlineData("Millilitre", 25000, true)]
    [InlineData("Millilitre", 25001, false)]
    [InlineData("Kilogram", 0.01, true)]
    [InlineData("Kilogram", 25, true)]
    [InlineData("Kilogram", 0.004, false)]
    [InlineData("Kilogram", 25.01, false)]
    [InlineData("Litre", 0.01, true)]
    [InlineData("Litre", 25, true)]
    [InlineData("Litre", 0.009, true)] // rounds to 0.01
    [InlineData("Litre", 26, false)]
    [InlineData("Piece", 1, true)]
    [InlineData("Piece", 500, true)]
    [InlineData("Piece", 501, false)]
    [InlineData("Piece", 0.5, false)]
    [InlineData("Packet", 1, true)]
    [InlineData("Packet", 100, true)]
    [InlineData("Packet", 101, false)]
    [InlineData("Can", 100, true)]
    [InlineData("Can", 100.5, false)]
    [InlineData("Jar", 1, true)]
    [InlineData("Jar", 101, false)]
    [InlineData("Bottle", 100, true)]
    [InlineData("Bottle", 0.5, false)]
    [InlineData("Bunch", 1, true)]
    [InlineData("Bunch", 101, false)]
    [InlineData("Head", 100, true)]
    [InlineData("Head", 101, false)]
    public void Pack_AtUnderAndOverTheBoundOfEachUnit(string unit, double amount, bool accepted)
    {
        var pack = ShopHintValidator.ParsePack(amount, unit);

        (pack is not null).ShouldBe(accepted);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-0.0001)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.MaxValue)]
    public void Pack_WithAnAmountThatIsNotPositiveFiniteAndSane_IsNull(double amount) =>
        ShopHintValidator.ParsePack(amount, "Gram").ShouldBeNull();

    [Theory]
    [InlineData("gram")]
    [InlineData("GRAM")]
    [InlineData("Spoon")]
    [InlineData("Unspecified")]
    [InlineData("ToTaste")]
    [InlineData("Tablespoon")]
    [InlineData("None")]
    [InlineData("")]
    [InlineData(" Gram")]
    [InlineData(null)]
    public void Pack_WithAnUnknownOrWrongCaseUnit_IsNull(string? unit) =>
        ShopHintValidator.ParsePack(500, unit).ShouldBeNull();

    [Fact]
    public void Pack_NoneWithANonZeroAmount_IsNoPack_AndTheTermIsKept()
    {
        var result = One(Item("k1", amount: 12, unit: "None"));

        var hint = result.Items.ShouldHaveSingleItem();
        hint.TypicalPack.ShouldBeNull();
        hint.ShopSearchTerm.ShouldBe("milk");
        result.Failures.ShouldBeEmpty();
    }

    [Fact]
    public void Pack_NoneWithZero_IsNoPack()
    {
        One(Item("k1", amount: 0, unit: "None")).Items.Single().TypicalPack.ShouldBeNull();
    }

    [Theory]
    [InlineData(1.005, 1.01)]
    [InlineData(1.004, 1.00)]
    [InlineData(2.5, 2.5)]
    [InlineData(0.995, 1.0)]
    [InlineData(499.999, 500.0)]
    public void Pack_AmountIsRoundedToTwoDecimals_AwayFromZero(double amount, double expected)
    {
        var pack = ShopHintValidator.ParsePack(amount, "Gram");

        pack.ShouldNotBeNull();
        pack.Amount.ShouldBe((decimal)expected);
        pack.Unit.ShouldBe(Unit.Gram);
    }

    [Fact]
    public void ARoundingThatLeavesTheBound_IsNull()
    {
        ShopHintValidator.ParsePack(0.994, "Gram").ShouldBeNull();
        ShopHintValidator.ParsePack(0.004, "Kilogram").ShouldBeNull();
    }

    [Fact]
    public void AnInvalidPack_GivesANullPack_ButTheTermIsKept()
    {
        var result = One(Item("k1", term: "oat milk", amount: 9999, unit: "Piece"));

        var hint = result.Items.ShouldHaveSingleItem();
        hint.TypicalPack.ShouldBeNull();
        hint.ShopSearchTerm.ShouldBe("oat milk");
        result.Failures.ShouldBeEmpty();
    }

    [Fact]
    public void AValidPack_IsKeptWithItsUnit()
    {
        var hint = One(Item("k1", amount: 500, unit: "Gram")).Items.Single();

        hint.TypicalPack.ShouldBe(new ShopHintPack(500m, Unit.Gram));
        hint.Language.ShouldBe(TranslationLanguage.En);
        hint.Key.ShouldBe("k1");
        hint.Confidence.ShouldBe(0.5);
    }

    // ------------------------------------------------------------------ term

    [Theory]
    [InlineData(1)]
    [InlineData(80)]
    public void Term_OfOneToEightyCharacters_IsAccepted(int length)
    {
        var term = new string('a', length);

        ShopHintValidator.CheckTerm(term, out var normalized).ShouldBeNull();
        normalized.ShouldBe(term);
    }

    [Fact]
    public void Term_OfEightyOneCharacters_IsRejected() =>
        ShopHintValidator.CheckTerm(new string('a', 81), out _).ShouldNotBeNull();

    [Fact]
    public void Term_WithSurroundingAndRepeatedSpaces_IsTrimmedAndCollapsed()
    {
        ShopHintValidator.CheckTerm("  oat   milk  ", out var term).ShouldBeNull();

        term.ShouldBe("oat milk");
    }

    [Fact]
    public void Term_Of80CharactersAfterCollapse_IsAccepted_EvenWhenTheRawTextIsLonger()
    {
        // 39 + 3 spaces + 38 = 80 once the run of spaces collapses to one; the raw text is 80 + 2 = 82 characters.
        var raw = new string('a', 39) + "   " + new string('b', 40);
        var collapsed = new string('a', 39) + " " + new string('b', 40);
        collapsed.Length.ShouldBe(80);

        ShopHintValidator.CheckTerm(raw, out var term).ShouldBeNull();

        term.ShouldBe(collapsed);
    }

    [Fact]
    public void Term_Of81CharactersAfterCollapse_IsRejected()
    {
        var raw = new string('a', 40) + "  " + new string('b', 40);

        ShopHintValidator.CheckTerm(raw, out _).ShouldNotBeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t \t")]
    [InlineData("milk\nbread")]
    [InlineData("milk\r\nbread")]
    [InlineData("milk\tbread")]
    [InlineData("milk\0")]
    [InlineData("<b>milk</b>")]
    [InlineData("milk > cream")]
    [InlineData("http://shop.example/milk")]
    [InlineData("https://shop.example")]
    [InlineData("see www.shop.example")]
    [InlineData("WWW.SHOP.EXAMPLE")]
    [InlineData("milk\u202e")] // right-to-left override
    [InlineData("\u200emilk")] // left-to-right mark
    [InlineData("\u2066milk\u2069")] // isolates
    public void Term_ThatIsEmptyMultiLineControlMarkupLinkOrBidi_IsRejected(string? value)
    {
        var error = ShopHintValidator.CheckTerm(value, out var term);

        error.ShouldNotBeNull();
        term.ShouldBeNull();
    }

    [Fact]
    public void AnEntryWithABadTerm_FailsAsInvalidOutput_AndIsNotAccepted()
    {
        var result = One(Item("k1", term: "<b>milk</b>"));

        result.Items.ShouldBeEmpty();
        var failure = result.Failures.ShouldHaveSingleItem();
        failure.Key.ShouldBe("k1");
        failure.Reason.ShouldBe(AiFailureReason.InvalidOutput);
    }

    // ------------------------------------------------------------------ confidence

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(0.5)]
    public void Confidence_FromZeroToOne_IsAccepted(double confidence) =>
        One(Item("k1", confidence: confidence)).Items.ShouldHaveSingleItem().Confidence.ShouldBe(confidence);

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Confidence_OutsideZeroToOneOrNotANumber_IsInvalidOutput(double confidence)
    {
        var result = One(Item("k1", confidence: confidence));

        result.Items.ShouldBeEmpty();
        result.Failures.ShouldHaveSingleItem().Reason.ShouldBe(AiFailureReason.InvalidOutput);
    }

    // ------------------------------------------------------------------ keys

    [Fact]
    public void AnInventedKey_IsIgnored_AndTheRealKeyIsMissingFromOutput()
    {
        var result = Validate(["k1"], Item("invented"));

        result.Items.ShouldBeEmpty();
        var failure = result.Failures.ShouldHaveSingleItem();
        failure.Key.ShouldBe("k1");
        failure.Reason.ShouldBe(AiFailureReason.MissingFromOutput);
    }

    [Fact]
    public void AnInventedKeyBesideARealOne_DoesNotLeakIntoTheResult()
    {
        var result = Validate(["k1"], Item("k1"), Item("invented"));

        result.Items.ShouldHaveSingleItem().Key.ShouldBe("k1");
        result.Failures.ShouldBeEmpty();
    }

    [Fact]
    public void ADuplicateKey_IsDuplicateInOutput_AndNeitherCopyIsAccepted()
    {
        var result = Validate(["k1", "k2"], Item("k1", term: "first"), Item("k2"), Item("k1", term: "second"));

        result.Items.Select(i => i.Key).ShouldBe(["k2"]);
        var failure = result.Failures.ShouldHaveSingleItem();
        failure.Key.ShouldBe("k1");
        failure.Reason.ShouldBe(AiFailureReason.DuplicateInOutput);
    }

    [Fact]
    public void AnswerOrderDoesNotMatter_AndItemsComeBackInSentOrder()
    {
        var result = Validate(["k1", "k2", "k3"], Item("k3"), Item("k1"), Item("k2"));

        result.Items.Select(i => i.Key).ShouldBe(["k1", "k2", "k3"]);
    }

    [Fact]
    public void NoItemIsProducedForAnIdThatWasNotSent()
    {
        var result = Validate(["k1", "k2"], Item("k1"), Item("k2"), Item("k3"), Item("k4"));

        result.Items.Select(i => i.Key).ShouldBe(["k1", "k2"]);
        result.Failures.ShouldBeEmpty();
    }

    [Fact]
    public void AMissingEntry_IsMissingFromOutput_ForEachUnansweredKey()
    {
        var result = Validate(["k1", "k2", "k3"], Item("k2"));

        result.Failures.Select(f => (f.Key, f.Reason)).ShouldBe(
            [("k1", AiFailureReason.MissingFromOutput), ("k3", AiFailureReason.MissingFromOutput)]);
    }

    [Fact]
    public void KeyMatchingIsCaseSensitive()
    {
        var result = Validate(["Abc"], Item("abc"));

        result.Items.ShouldBeEmpty();
        result.Failures.ShouldHaveSingleItem().Reason.ShouldBe(AiFailureReason.MissingFromOutput);
    }

    [Fact]
    public void AnEmptyAnswer_FailsEveryKey()
    {
        Validate(["k1", "k2"]).Failures.Count.ShouldBe(2);
    }
}

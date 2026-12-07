using FridgeFork.Application.Translation.Allergens;
using FridgeFork.Application.Translation;

namespace FridgeFork.Application.Tests.Allergens;

/// <summary>The validator that turns a parsed AI answer into drafts: repairs what is repairable, rejects the rest.</summary>
public sealed class ProductAllergenValidatorTests
{
    private static ProductAllergenInput In(string key) => new(key, "Name " + key);

    private static ProductAllergenResultPayload Out(string key, string[]? allergens, string confidence = "high", string reason = "r") =>
        new(key, allergens!, confidence, reason);

    private static AiBatchResult<ProductAllergenDraft> Run(ProductAllergenInput[] sources, params ProductAllergenResultPayload[] items) =>
        ProductAllergenValidator.Validate(sources, new ProductAllergenOutputPayload(items));

    [Fact]
    public void UnknownCodes_AreDropped_TheRestIsKept()
    {
        var draft = Run([In("a")], Out("a", ["milk", "unobtainium", "MILK"])).Items.ShouldHaveSingleItem();

        draft.Allergens.ShouldBe(["milk"]);
        draft.Confidence.ShouldBe("high");
    }

    [Theory]
    [InlineData("gluten")]
    [InlineData("nuts")]
    public void BareCategory_BecomesEmpty_WithLowConfidence(string code)
    {
        var draft = Run([In("a")], Out("a", [code])).Items.ShouldHaveSingleItem();

        draft.Allergens.ShouldBeEmpty();
        draft.Confidence.ShouldBe("low");
    }

    [Fact]
    public void BareCategory_KeepsTheOtherCodes()
    {
        var draft = Run([In("a")], Out("a", ["milk", "gluten"])).Items.ShouldHaveSingleItem();

        draft.Allergens.ShouldBe(["milk"]);
        draft.Confidence.ShouldBe("low");
    }

    [Fact]
    public void DetailCodes_AddTheirCategory()
    {
        var items = Run([In("a"), In("b")], Out("a", ["wheat"]), Out("b", ["almond"])).Items;

        items.Single(i => i.Key == "a").Allergens.ShouldBe(["gluten", "wheat"]);
        items.Single(i => i.Key == "b").Allergens.ShouldBe(["nuts", "almond"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("medium")]
    [InlineData("HIGH")]
    [InlineData(null)]
    public void MissingOrOddConfidence_BecomesLow(string? confidence) =>
        Run([In("a")], Out("a", [], confidence!)).Items.Single().Confidence.ShouldBe("low");

    [Fact]
    public void LongReason_IsCutToTwoHundred_AndOneLine()
    {
        var draft = Run([In("a")], Out("a", [], reason: new string('x', 300))).Items.Single();
        draft.Reason.Length.ShouldBeLessThanOrEqualTo(200);

        var multiline = Run([In("a")], Out("a", [], reason: "line one\nline two")).Items.Single();
        multiline.Reason.ShouldNotContain("\n");
    }

    [Fact]
    public void DuplicateCodes_AreMerged_AndOrderIsTheVocabularyOrder()
    {
        var draft = Run([In("a")], Out("a", ["sesame", "milk", "milk", "eggs"])).Items.Single();

        draft.Allergens.ShouldBe(["eggs", "milk", "sesame"]);
    }

    [Fact]
    public void NullAllergens_IsAFailure()
    {
        var result = Run([In("a")], Out("a", null));

        result.Items.ShouldBeEmpty();
        result.Failures.ShouldHaveSingleItem().Key.ShouldBe("a");
    }

    [Fact]
    public void MissingKey_IsAFailure()
    {
        var result = Run([In("a"), In("b")], Out("a", []));

        result.Items.Select(i => i.Key).ShouldBe(["a"]);
        result.Failures.ShouldHaveSingleItem().Key.ShouldBe("b");
    }

    [Fact]
    public void DuplicateKey_IsAFailure()
    {
        var result = Run([In("a")], Out("a", []), Out("a", ["milk"]));

        result.Items.ShouldBeEmpty();
        result.Failures.ShouldNotBeEmpty();
    }

    [Fact]
    public void ExtraKey_IsIgnored_NeverInvented()
    {
        var result = Run([In("a")], Out("a", []), Out("zzz", ["milk"]));

        result.Items.Select(i => i.Key).ShouldBe(["a"]);
        result.Failures.ShouldBeEmpty();
    }
}

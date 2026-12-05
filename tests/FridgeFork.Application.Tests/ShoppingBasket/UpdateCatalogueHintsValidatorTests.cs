using FluentValidation.Results;
using FridgeFork.Application.Admin.Retailers;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.ShoppingBasket;

/// <summary>Rules of the combined catalogue-hints edit (<c>PUT /admin/products/{id}/catalogue-hints</c>).</summary>
public sealed class UpdateCatalogueHintsValidatorTests
{
    private static string[] Properties(ValidationResult result) => [.. result.Errors.Select(e => e.PropertyName).Distinct()];

    private static ValidationResult Check(
        LanguageCatalogueHintsRequest? bg = null,
        LanguageCatalogueHintsRequest? en = null,
        LanguageCatalogueHintsRequest? fi = null,
        QuantityDto? pack = null,
        bool removePack = false,
        bool approve = false) =>
        new UpdateCatalogueHintsRequestValidator().Validate(new UpdateCatalogueHintsRequest(bg, en, fi, pack, removePack, approve));

    private static LanguageCatalogueHintsRequest Lang(string? name = null, string? term = null, bool remove = false) => new(name, term, remove);

    // ---------------------------------------------------------------- names

    [Theory]
    [InlineData(1, true)]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public void Name_Length_1To100(int length, bool valid) =>
        Check(en: Lang(name: new string('n', length))).IsValid.ShouldBe(valid);

    [Fact]
    public void Name_IsTrimmedBeforeTheLengthCheck()
    {
        Check(en: Lang(name: " " + new string('n', 100) + " ")).IsValid.ShouldBeTrue();
        Check(en: Lang(name: " " + new string('n', 101) + " ")).IsValid.ShouldBeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    [InlineData("a\nb")]
    [InlineData("a\r\nb")]
    [InlineData("a\0b")]
    [InlineData("a\u0007b")]
    [InlineData("a‮b")]
    [InlineData("‎milk")]
    [InlineData("⁦milk⁩")]
    public void Name_BlankMultiLineControlOrBidi_IsRejected(string name) =>
        Properties(Check(fi: Lang(name: name))).ShouldContain("fi.Name");

    [Fact]
    public void Name_NullLeavesTheNameAlone() => Check(en: Lang(term: "tomato")).IsValid.ShouldBeTrue();

    // ---------------------------------------------------------------- terms

    [Theory]
    [InlineData(1, true)]
    [InlineData(80, true)]
    [InlineData(81, false)]
    public void Term_Length_1To80(int length, bool valid) =>
        Check(bg: Lang(term: new string('t', length))).IsValid.ShouldBe(valid);

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("a\nb")]
    [InlineData("a‮b")]
    public void Term_BlankMultiLineOrBidi_IsRejected(string term) =>
        Properties(Check(bg: Lang(term: term))).ShouldContain("bg.ShopSearchTerm");

    [Fact]
    public void Term_TogetherWithRemove_IsInvalid() =>
        Properties(Check(en: Lang(term: "x", remove: true))).ShouldContain("en.RemoveShopSearchTerm");

    [Fact]
    public void Remove_Alone_IsFine() => Check(en: Lang(remove: true)).IsValid.ShouldBeTrue();

    // ---------------------------------------------------------------- pack (same rules as ReviewShopHints)

    [Fact]
    public void Pack_Valid_IsAccepted() => Check(pack: new QuantityDto(Unit.Gram, 500)).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData(Unit.Gram, 0)]
    [InlineData(Unit.Gram, -1)]
    [InlineData(Unit.Gram, 100001)]
    public void Pack_AmountOutOfRange_IsInvalid(Unit unit, double amount) =>
        Properties(Check(pack: new QuantityDto(unit, (decimal)amount))).ShouldContain("typicalPack.amount");

    [Fact]
    public void Pack_Range_IsInvalid() =>
        Properties(Check(pack: new QuantityDto(Unit.Gram, 1, 2))).ShouldContain("typicalPack.amountMax");

    [Fact]
    public void Pack_NoAmount_IsInvalid() =>
        Properties(Check(pack: new QuantityDto(Unit.Gram, null))).ShouldContain("typicalPack.amount");

    [Theory]
    [InlineData(Unit.ToTaste)]
    [InlineData(Unit.Unspecified)]
    [InlineData((Unit)99)]
    public void Pack_NotARealUnit_IsInvalid(Unit unit) =>
        Properties(Check(pack: new QuantityDto(unit, 1))).ShouldContain("typicalPack.unit");

    [Fact]
    public void Pack_TogetherWithRemove_IsInvalid() =>
        Properties(Check(pack: new QuantityDto(Unit.Gram, 1), removePack: true)).ShouldContain("RemoveTypicalPack");

    [Fact]
    public void RemovePack_Alone_IsFine() => Check(removePack: true).IsValid.ShouldBeTrue();

    // ---------------------------------------------------------------- nothing to do

    [Fact]
    public void EmptyBody_NamesApprove() => Properties(Check()).ShouldBe(["approve"]);

    [Fact]
    public void EmptyLanguageObject_WithoutApprove_NamesApprove() => Properties(Check(bg: Lang())).ShouldBe(["approve"]);

    [Fact]
    public void EmptyLanguageObject_WithApprove_IsValid() => Check(en: Lang(), approve: true).IsValid.ShouldBeTrue();

    [Fact]
    public void ApproveAlone_IsValid() => Check(approve: true).IsValid.ShouldBeTrue();

    // ---------------------------------------------------------------- command

    [Fact]
    public void Command_NeedsProductLanguageAndBody()
    {
        var validator = new UpdateCatalogueHintsCommandValidator();
        var body = new UpdateCatalogueHintsRequest(null, null, null, null, false, true);

        validator.Validate(new UpdateCatalogueHintsCommand(Guid.NewGuid(), Language.Fi, body)).IsValid.ShouldBeTrue();
        validator.Validate(new UpdateCatalogueHintsCommand(Guid.Empty, Language.Fi, body)).IsValid.ShouldBeFalse();
        validator.Validate(new UpdateCatalogueHintsCommand(Guid.NewGuid(), (Language)99, body)).IsValid.ShouldBeFalse();
    }
}

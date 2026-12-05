using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Admin.Retailers;
using FridgeFork.Application.Common;
using FridgeFork.Application.ShoppingBasket;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;

namespace FridgeFork.Application.Tests.ShoppingBasket;

/// <summary>Every validator added by the Smart Shopping Basket. Property names are the C# paths; the API camel-cases them.</summary>
public sealed class ShoppingBasketValidatorTests
{
    private static string[] Properties(ValidationResult result) => [.. result.Errors.Select(e => e.PropertyName).Distinct()];

    private static readonly ShoppingBasketOptions AnyHost = new();

    // ---------------------------------------------------------------- shopper-facing

    [Theory]
    [InlineData(null, true)]
    [InlineData("FI", true)]
    [InlineData("fi", true)]
    [InlineData("F", false)]
    [InlineData("FIN", false)]
    [InlineData("F1", false)]
    [InlineData("", false)]
    [InlineData(" FI", false)]
    [InlineData("FI\n", false)]
    public void ListRetailers_Country(string? country, bool valid) =>
        new ListShopRetailersQueryValidator().Validate(new ListShopRetailersQuery(country)).IsValid.ShouldBe(valid, country);

    [Theory]
    [InlineData("s-kaupat", true)]
    [InlineData("S-Kaupat", true)]
    [InlineData("a", true)]
    [InlineData("a1-b2-c3", true)]
    [InlineData("", false)]
    [InlineData("-a", false)]
    [InlineData("a-", false)]
    [InlineData("a--b", false)]
    [InlineData("a b", false)]
    [InlineData("a_b", false)]
    [InlineData("ä", false)]
    [InlineData("a/../b", false)]
    [InlineData("a\n", false)]
    public void GetBasket_RetailerCode(string code, bool valid)
    {
        new GetShoppingBasketQueryValidator().Validate(new GetShoppingBasketQuery(code)).IsValid.ShouldBe(valid, code);
        new SetShoppingPreferenceRequestValidator().Validate(new SetShoppingPreferenceRequest(code)).IsValid.ShouldBe(valid, code);
    }

    [Fact]
    public void RetailerCode_IsLimitedToFortyCharacters()
    {
        var validator = new GetShoppingBasketQueryValidator();

        validator.Validate(new GetShoppingBasketQuery(new string('a', 40))).IsValid.ShouldBeTrue();
        validator.Validate(new GetShoppingBasketQuery(new string('a', 41))).IsValid.ShouldBeFalse();
        new SetShoppingPreferenceRequestValidator().Validate(new SetShoppingPreferenceRequest(new string('a', 41))).IsValid.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- admin retailers

    [Theory]
    [InlineData(null, true)]
    [InlineData("bg", true)]
    [InlineData("BGR", false)]
    public void AdminList_Country(string? country, bool valid) =>
        new AdminRetailerListQueryValidator().Validate(new AdminRetailerListQuery(country)).IsValid.ShouldBe(valid);

    [Fact]
    public void RetailerId_MustNotBeEmpty()
    {
        new RetailerIdQueryValidator().Validate(new RetailerIdQuery(Guid.NewGuid())).IsValid.ShouldBeTrue();
        Properties(new RetailerIdQueryValidator().Validate(new RetailerIdQuery(Guid.Empty))).ShouldBe(["RetailerId"]);
    }

    private static RetailerWriteRequest Write(
        string code = "shop-1",
        string name = "Shop",
        string country = "FI",
        string home = "https://shop.e2e.test",
        string search = "https://shop.e2e.test/search?q={q}",
        string? product = null,
        int? sort = null,
        RetailerKind kind = RetailerKind.Consumer,
        RetailerVisibility visibility = RetailerVisibility.Public,
        Language language = Language.Fi) =>
        new(code, name, country, kind, visibility, true, sort, home, search, product, language);

    private static ValidationResult ValidateWrite(RetailerWriteRequest request, ShoppingBasketOptions? options = null) =>
        new RetailerWriteRequestValidator(options ?? AnyHost).Validate(request);

    [Fact]
    public void Write_AValidRequest_Passes()
    {
        ValidateWrite(Write()).IsValid.ShouldBeTrue();
        ValidateWrite(Write(product: "https://shop.e2e.test/p/{q}", sort: 10_000)).IsValid.ShouldBeTrue();
        ValidateWrite(Write(sort: 0)).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("", "Code")]
    [InlineData("-a", "Code")]
    [InlineData("a--b", "Code")]
    [InlineData("a b", "Code")]
    public void Write_BadCode(string code, string property) => Properties(ValidateWrite(Write(code: code))).ShouldContain(property);

    [Fact]
    public void Write_CodeOverFortyCharacters_IsRefused() => Properties(ValidateWrite(Write(code: new string('a', 41)))).ShouldContain("Code");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("two\nlines")]
    public void Write_BadName(string name) => Properties(ValidateWrite(Write(name: name))).ShouldContain("Name");

    [Fact]
    public void Write_NameLength_IsEightyAfterTrimming()
    {
        ValidateWrite(Write(name: new string('n', 80))).IsValid.ShouldBeTrue();
        ValidateWrite(Write(name: "  " + new string('n', 80) + "  ")).IsValid.ShouldBeTrue();
        Properties(ValidateWrite(Write(name: new string('n', 81)))).ShouldContain("Name");
    }

    [Theory]
    [InlineData("")]
    [InlineData("F")]
    [InlineData("FIN")]
    [InlineData("F1")]
    public void Write_BadCountry(string country) => Properties(ValidateWrite(Write(country: country))).ShouldContain("CountryCode");

    [Fact]
    public void Write_SortOrderRange()
    {
        Properties(ValidateWrite(Write(sort: -1))).ShouldContain("SortOrder");
        Properties(ValidateWrite(Write(sort: 10_001))).ShouldContain("SortOrder");
    }

    [Fact]
    public void Write_UndefinedEnums_AreRefused()
    {
        var result = ValidateWrite(Write(kind: (RetailerKind)9, visibility: (RetailerVisibility)9, language: (Language)99));

        Properties(result).ShouldBe(["Kind", "Visibility", "SearchLanguage"], ignoreOrder: true);
    }

    [Theory]
    [InlineData("http://shop.e2e.test")]
    [InlineData("https://user:pw@shop.e2e.test")]
    [InlineData("https://shop.e2e.test/#x")]
    [InlineData("shop.e2e.test")]
    [InlineData("")]
    public void Write_BadHome(string home) => Properties(ValidateWrite(Write(home: home))).ShouldContain("HomeUrl");

    [Fact]
    public void Write_HomeOutsideTheAllowlist_IsRefused_AndTheTemplateIsNotBlamedTwice()
    {
        var options = new ShoppingBasketOptions { AllowedHostSuffixes = ["s-kaupat.fi"] };

        Properties(ValidateWrite(Write(), options)).ShouldContain("HomeUrl");
        ValidateWrite(Write(home: "https://www.s-kaupat.fi", search: "https://www.s-kaupat.fi/haku?q={q}"), options).IsValid.ShouldBeTrue();
        Properties(ValidateWrite(Write(home: "https://evil-s-kaupat.fi", search: "https://evil-s-kaupat.fi/haku?q={q}"), options)).ShouldContain("HomeUrl");
    }

    [Theory]
    [InlineData("https://shop.e2e.test/search")]
    [InlineData("https://shop.e2e.test/search?q={q}&r={q}")]
    [InlineData("https://other.e2e.test/search?q={q}")]
    [InlineData("http://shop.e2e.test/search?q={q}")]
    [InlineData("https://shop.e2e.test/search?q={q}#x")]
    [InlineData("https://shop.e2e.test/search?q={x}")]
    public void Write_BadSearchTemplate(string template) =>
        Properties(ValidateWrite(Write(search: template))).ShouldContain("SearchUrlTemplate");

    [Theory]
    [InlineData("https://shop.e2e.test/p")]
    [InlineData("https://other.e2e.test/p/{q}")]
    [InlineData("https://shop.e2e.test/{q}/p")]
    public void Write_BadProductTemplate(string template) =>
        Properties(ValidateWrite(Write(product: template))).ShouldContain("ProductUrlTemplate");

    [Fact]
    public void Write_ABlankProductTemplate_IsNoTemplate() => ValidateWrite(Write(product: "  ")).IsValid.ShouldBeTrue();

    [Fact]
    public void Update_NeedsAnIdAndABody()
    {
        var validator = new UpdateRetailerCommandValidator();

        validator.Validate(new UpdateRetailerCommand(Guid.NewGuid(), Write())).IsValid.ShouldBeTrue();
        Properties(validator.Validate(new UpdateRetailerCommand(Guid.Empty, Write()))).ShouldBe(["RetailerId"]);
        Properties(validator.Validate(new UpdateRetailerCommand(Guid.NewGuid(), null!))).ShouldBe(["Body"]);
    }

    // ---------------------------------------------------------------- grants

    private static ValidationResult ValidateGrant(string? email = null, Guid? user = null, Guid? org = null, string? note = null) =>
        new AddRetailerGrantRequestValidator().Validate(new AddRetailerGrantRequest(email, user, org, note));

    [Fact]
    public void Grant_ExactlyOneTarget_IsValid()
    {
        ValidateGrant(email: "a@example.test").IsValid.ShouldBeTrue();
        ValidateGrant(user: Guid.NewGuid()).IsValid.ShouldBeTrue();
        ValidateGrant(org: Guid.NewGuid()).IsValid.ShouldBeTrue();
        ValidateGrant(org: Guid.NewGuid(), note: "customer no. 42").IsValid.ShouldBeTrue();
    }

    [Fact]
    public void Grant_NoTarget_OrTwoTargets_IsRefused_NamingTarget()
    {
        Properties(ValidateGrant()).ShouldBe(["target"]);
        Properties(ValidateGrant(email: "  ")).ShouldBe(["target"]);
        Properties(ValidateGrant(email: "a@example.test", user: Guid.NewGuid())).ShouldBe(["target"]);
        Properties(ValidateGrant(user: Guid.NewGuid(), org: Guid.NewGuid())).ShouldBe(["target"]);
        Properties(ValidateGrant(email: "a@example.test", user: Guid.NewGuid(), org: Guid.NewGuid())).ShouldBe(["target"]);
    }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("a@")]
    [InlineData("a@b.c\nd")]
    public void Grant_BadEmail(string email) => Properties(ValidateGrant(email: email)).ShouldContain("UserEmail");

    [Fact]
    public void Grant_EmailOver256_IsRefused() =>
        Properties(ValidateGrant(email: new string('a', 250) + "@b.test")).ShouldContain("UserEmail");

    [Fact]
    public void Grant_EmptyGuids_AreRefused()
    {
        Properties(ValidateGrant(user: Guid.Empty)).ShouldContain("UserId");
        Properties(ValidateGrant(org: Guid.Empty)).ShouldContain("OrganizationId");
    }

    [Fact]
    public void Grant_NoteLimit_IsTwoHundred_OneLine()
    {
        ValidateGrant(org: Guid.NewGuid(), note: new string('n', 200)).IsValid.ShouldBeTrue();
        Properties(ValidateGrant(org: Guid.NewGuid(), note: new string('n', 201))).ShouldContain("Note");
        Properties(ValidateGrant(org: Guid.NewGuid(), note: "a\nb")).ShouldContain("Note");
    }

    [Fact]
    public void GrantCommand_AndRevokeCommand_NeedIds()
    {
        new AddRetailerGrantCommandValidator().Validate(new AddRetailerGrantCommand(Guid.NewGuid(), new AddRetailerGrantRequest("a@b.test", null, null, null))).IsValid.ShouldBeTrue();
        Properties(new AddRetailerGrantCommandValidator().Validate(new AddRetailerGrantCommand(Guid.Empty, null!))).ShouldBe(["RetailerId", "Body"], ignoreOrder: true);
        new RevokeRetailerGrantCommandValidator().Validate(new RevokeRetailerGrantCommand(Guid.NewGuid(), Guid.NewGuid())).IsValid.ShouldBeTrue();
        Properties(new RevokeRetailerGrantCommandValidator().Validate(new RevokeRetailerGrantCommand(Guid.Empty, Guid.Empty))).ShouldBe(["RetailerId", "GrantId"], ignoreOrder: true);
    }

    [Fact]
    public void Grant_ToString_NeverShowsTheEmail()
    {
        new AddRetailerGrantRequest("secret@example.test", null, null, null).ToString().ShouldNotContain("secret");
        new RetailerGrantDto(Guid.NewGuid(), Guid.NewGuid(), null, "secret@example.test", null, null, DateTimeOffset.UtcNow, Guid.NewGuid(), null)
            .ToString().ShouldNotContain("secret");
    }

    // ---------------------------------------------------------------- organization options

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("acme", 1, true)]
    [InlineData("acme", 50, true)]
    [InlineData("acme", 0, false)]
    [InlineData("acme", 51, false)]
    [InlineData("acme", -3, false)]
    [InlineData("a\nb", null, false)]
    public void OrganizationOptions_Query(string? q, int? limit, bool valid) =>
        new RetailerOrganizationOptionsQueryValidator().Validate(new RetailerOrganizationOptionsQuery(q, limit)).IsValid.ShouldBe(valid);

    [Fact]
    public void OrganizationOptions_TextLimit_IsOneHundred()
    {
        var validator = new RetailerOrganizationOptionsQueryValidator();

        validator.Validate(new RetailerOrganizationOptionsQuery(new string('a', 100), null)).IsValid.ShouldBeTrue();
        validator.Validate(new RetailerOrganizationOptionsQuery(new string('a', 101), null)).IsValid.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- shop hints

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(100_000, 100, true)]
    [InlineData(0, 25, false)]
    [InlineData(100_001, 25, false)]
    [InlineData(1, 0, false)]
    [InlineData(1, 101, false)]
    public void HintQueue_PageAndSize(int page, int size, bool valid) =>
        new ShopHintQueueQueryValidator().Validate(new ShopHintQueueQuery(Language.Fi, null, page, size)).IsValid.ShouldBe(valid);

    [Fact]
    public void HintQueue_DefaultsAndEnums()
    {
        var validator = new ShopHintQueueQueryValidator();

        validator.Validate(new ShopHintQueueQuery(Language.Fi, null, null, null)).IsValid.ShouldBeTrue();
        validator.Validate(new ShopHintQueueQuery(Language.Fi, ShopHintStatus.Reviewed, 1, 25)).IsValid.ShouldBeTrue();
        validator.Validate(new ShopHintQueueQuery((Language)99, null, null, null)).IsValid.ShouldBeFalse();
        validator.Validate(new ShopHintQueueQuery(Language.Fi, (ShopHintStatus)9, null, null)).IsValid.ShouldBeFalse();
    }

    private static ValidationResult Review(
        string? term = null,
        bool removeTerm = false,
        QuantityDto? pack = null,
        bool removePack = false,
        bool approve = false) =>
        new ReviewShopHintsRequestValidator().Validate(new ReviewShopHintsRequest(Language.Fi, term, removeTerm, pack, removePack, approve));

    [Fact]
    public void Review_NeedsToAskForSomething_NamingApprove()
    {
        Properties(Review()).ShouldBe(["approve"]);
        Review(approve: true).IsValid.ShouldBeTrue();
        Review(term: "maito").IsValid.ShouldBeTrue();
        Review(removeTerm: true).IsValid.ShouldBeTrue();
        Review(removePack: true).IsValid.ShouldBeTrue();
        Review(pack: new QuantityDto(Unit.Gram, 500)).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void Review_Term_Rules()
    {
        Properties(Review(term: "  ")).ShouldContain("ShopSearchTerm");
        Properties(Review(term: "a\nb")).ShouldContain("ShopSearchTerm");
        Review(term: new string('t', 80)).IsValid.ShouldBeTrue();
        Review(term: " " + new string('t', 80) + " ").IsValid.ShouldBeTrue();
        Properties(Review(term: new string('t', 81))).ShouldContain("ShopSearchTerm");
    }

    [Fact]
    public void Review_TermAndRemoveTerm_TogetherAreRefused() =>
        Properties(Review(term: "maito", removeTerm: true)).ShouldContain("RemoveShopSearchTerm");

    [Fact]
    public void Review_PackAndRemovePack_TogetherAreRefused() =>
        Properties(Review(pack: new QuantityDto(Unit.Gram, 500), removePack: true)).ShouldContain("RemoveTypicalPack");

    [Theory]
    [InlineData(Unit.Gram, 500, null, true)]
    [InlineData(Unit.Piece, 6, null, true)]
    [InlineData(Unit.Gram, 100_000, null, true)]
    [InlineData(Unit.Gram, 0, null, false)]
    [InlineData(Unit.Gram, -5, null, false)]
    [InlineData(Unit.Gram, 100_001, null, false)]
    [InlineData(Unit.Gram, null, null, false)]
    [InlineData(Unit.Gram, 200, 400, false)]
    [InlineData(Unit.ToTaste, 1, null, false)]
    [InlineData(Unit.Unspecified, 1, null, false)]
    public void Review_Pack(Unit unit, int? amount, int? max, bool valid)
    {
        var pack = new QuantityDto(unit, amount is null ? null : (decimal)amount, max is null ? null : (decimal)max);

        Review(pack: pack).IsValid.ShouldBe(valid, string.Join(",", Review(pack: pack).Errors.Select(e => e.PropertyName + ":" + e.ErrorMessage)));
    }

    [Fact]
    public void Review_Pack_PropertyNamesAreDotted()
    {
        Properties(Review(pack: new QuantityDto(Unit.Gram, 0))).ShouldContain("typicalPack.amount");
        Properties(Review(pack: new QuantityDto(Unit.ToTaste, 1))).ShouldContain("typicalPack.unit");
        Properties(Review(pack: new QuantityDto(Unit.Gram, 1, 2))).ShouldContain("typicalPack.amountMax");
    }

    [Fact]
    public void ReviewCommand_NeedsIdAndBody()
    {
        var body = new ReviewShopHintsRequest(Language.Fi, null, false, null, false, true);

        new ReviewShopHintsCommandValidator().Validate(new ReviewShopHintsCommand(Guid.NewGuid(), body)).IsValid.ShouldBeTrue();
        Properties(new ReviewShopHintsCommandValidator().Validate(new ReviewShopHintsCommand(Guid.Empty, null!))).ShouldBe(["ProductId", "Body"], ignoreOrder: true);
    }
}

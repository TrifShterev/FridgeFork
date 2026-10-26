using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Common;
using FridgeFork.Application.Products.SearchProducts;
using FridgeFork.Application.Recipes.GetRecipe;
using FridgeFork.Application.Suggestions;
using FridgeFork.Application.Suggestions.Local.GetSuggestions;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Tests.Validation;

/// <summary>FluentValidation rules of the guest use cases. Property names are the C# paths; the API camel-cases them.</summary>
public sealed class GuestValidatorTests
{
    private static readonly Guid SomeProduct = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    private static string[] Properties(ValidationResult result) => [.. result.Errors.Select(e => e.PropertyName).Distinct()];

    // ---- QuantityDtoValidator

    public static TheoryData<QuantityDto> ValidQuantities => new()
    {
        new QuantityDto(Unit.Gram, 200m),
        new QuantityDto(Unit.Gram, 0m),
        new QuantityDto(Unit.Gram, QuantityDtoValidator.MaxAmount),
        new QuantityDto(Unit.Tablespoon, 2m, 3m),
        new QuantityDto(Unit.Tablespoon, 2m, 2m),
        new QuantityDto(Unit.ToTaste),
        new QuantityDto(Unit.Unspecified),
        new QuantityDto(Unit.Piece, 0.5m),
    };

    [Theory]
    [MemberData(nameof(ValidQuantities))]
    public void QuantityDto_Valid(QuantityDto quantity) =>
        new QuantityDtoValidator().Validate(quantity).IsValid.ShouldBeTrue();

    public static TheoryData<QuantityDto, string> InvalidQuantities => new()
    {
        { new QuantityDto(Unit.Gram, -1m), "Amount" },
        { new QuantityDto(Unit.Gram, QuantityDtoValidator.MaxAmount + 1), "Amount" },
        { new QuantityDto(Unit.Gram, null, 5m), "AmountMax" },
        { new QuantityDto(Unit.Gram, 5m, 4m), "AmountMax" },
        { new QuantityDto(Unit.Gram, 5m, QuantityDtoValidator.MaxAmount + 1), "AmountMax" },
        { new QuantityDto(Unit.Gram, 5m, -1m), "AmountMax" },
        { new QuantityDto(Unit.ToTaste, 1m), "Amount" },
        { new QuantityDto((Unit)999, 1m), "Unit" },
    };

    [Theory]
    [MemberData(nameof(InvalidQuantities))]
    public void QuantityDto_Invalid_NamesTheOffendingProperty(QuantityDto quantity, string property)
    {
        var result = new QuantityDtoValidator().Validate(quantity);

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldContain(property);
    }

    [Fact]
    public void QuantityDto_ErrorMessages_AreNotEmpty() =>
        new QuantityDtoValidator().Validate(new QuantityDto(Unit.Gram, -1m)).Errors.ShouldAllBe(e => !string.IsNullOrWhiteSpace(e.ErrorMessage));

    [Fact]
    public void QuantityDto_FromDomainQuantity_CopiesAllFields()
    {
        var dto = QuantityDto.From(Quantity.Range(2, 3, Unit.Tablespoon));

        dto.ShouldBe(new QuantityDto(Unit.Tablespoon, 2m, 3m));
    }

    // ---- SuggestionsRequestValidator

    private static SuggestionsRequest Request(params FridgeItemDto[] items) => new() { Items = items };

    private static FridgeItemDto[] Many(int count) => [.. Enumerable.Range(1, count).Select(i => new FridgeItemDto(new Guid(i, 0, 0, new byte[8])))];

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(99)]
    [InlineData(100)]
    public void Suggestions_UpToOneHundredItems_AreValid(int count) =>
        new SuggestionsRequestValidator().Validate(Request(Many(count))).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData(101)]
    [InlineData(500)]
    public void Suggestions_MoreThanOneHundredItems_AreInvalid_OnTheItemsProperty(int count)
    {
        var result = new SuggestionsRequestValidator().Validate(Request(Many(count)));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["Items"]);
    }

    [Fact]
    public void Suggestions_NullItems_AreInvalid()
    {
        var result = new SuggestionsRequestValidator().Validate(new SuggestionsRequest { Items = null! });

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldContain("Items");
    }

    [Fact]
    public void Suggestions_EmptyProductId_IsInvalid_WithTheIndexedPath()
    {
        var request = Request(new FridgeItemDto(SomeProduct), new FridgeItemDto(Guid.Empty));

        var result = new SuggestionsRequestValidator().Validate(request);

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["Items[1].ProductId"]);
    }

    [Fact]
    public void Suggestions_InvalidQuantity_IsReportedUnderTheItemsQuantityPath()
    {
        var request = Request(
            new FridgeItemDto(SomeProduct, new QuantityDto(Unit.Gram, 100m)),
            new FridgeItemDto(SomeProduct, new QuantityDto(Unit.Gram, -5m)),
            new FridgeItemDto(SomeProduct, new QuantityDto(Unit.Gram, 5m, 1m)));

        var result = new SuggestionsRequestValidator().Validate(request);

        Properties(result).ShouldBe(["Items[1].Quantity.Amount", "Items[2].Quantity.AmountMax"], ignoreOrder: true);
    }

    [Fact]
    public void Suggestions_ItemWithoutAQuantity_IsValid() =>
        new SuggestionsRequestValidator().Validate(Request(new FridgeItemDto(SomeProduct))).IsValid.ShouldBeTrue();

    [Fact]
    public void Suggestions_ManyBadItems_ReportAllOfThem()
    {
        var request = Request(new FridgeItemDto(Guid.Empty), new FridgeItemDto(Guid.Empty));

        Properties(new SuggestionsRequestValidator().Validate(request)).ShouldBe(["Items[0].ProductId", "Items[1].ProductId"], ignoreOrder: true);
    }

    [Fact]
    public void SuggestionRules_MaxFridgeItems_IsOneHundred() =>
        SuggestionRules.MaxFridgeItems.ShouldBe(100);

    // ---- SearchProductsQueryValidator

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("chee")]
    [InlineData("öljy")]
    public void SearchProducts_ShortSearchText_IsValid(string? search) =>
        new SearchProductsQueryValidator().Validate(new SearchProductsQuery(search, null, null)).IsValid.ShouldBeTrue();

    [Fact]
    public void SearchProducts_SearchOfFiftyCharacters_IsValid_AndFiftyOneIsNot()
    {
        var validator = new SearchProductsQueryValidator();

        validator.Validate(new SearchProductsQuery(new string('a', 50), null, null)).IsValid.ShouldBeTrue();
        var result = validator.Validate(new SearchProductsQuery(new string('a', 51), null, null));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["Search"]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(50)]
    public void SearchProducts_LimitFromOneToFifty_IsValid(int limit) =>
        new SearchProductsQueryValidator().Validate(new SearchProductsQuery(null, null, limit)).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(51)]
    [InlineData(1000)]
    public void SearchProducts_LimitOutsideOneToFifty_IsInvalid(int limit)
    {
        var result = new SearchProductsQueryValidator().Validate(new SearchProductsQuery(null, null, limit));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["Limit"]);
    }

    [Fact]
    public void SearchProducts_NullLimit_IsValid_AndDefaultsToTwenty()
    {
        new SearchProductsQueryValidator().Validate(new SearchProductsQuery("a", null, null)).IsValid.ShouldBeTrue();
        SearchProductsQueryValidator.DefaultLimit.ShouldBe(20);
        SearchProductsQueryValidator.MaxLimit.ShouldBe(50);
        SearchProductsQueryValidator.MaxSearchLength.ShouldBe(50);
    }

    [Fact]
    public void SearchProducts_UndefinedCategory_IsInvalid_AndKnownOnesAreValid()
    {
        var validator = new SearchProductsQueryValidator();

        validator.Validate(new SearchProductsQuery(null, (ProductCategory)99, null)).IsValid.ShouldBeFalse();
        foreach (var category in Enum.GetValues<ProductCategory>())
        {
            validator.Validate(new SearchProductsQuery(null, category, null)).IsValid.ShouldBeTrue();
        }
    }

    // ---- GetRecipeQueryValidator

    [Theory]
    [InlineData("tomato-soup")]
    [InlineData("a")]
    [InlineData("7")]
    [InlineData("a1-b2-c3")]
    [InlineData("shopska-salata")]
    public void GetRecipe_ValidSlugs(string slug) =>
        new GetRecipeQueryValidator().Validate(new GetRecipeQuery(slug, null)).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Tomato-Soup")]
    [InlineData("tomato--soup")]
    [InlineData("-tomato")]
    [InlineData("tomato-")]
    [InlineData("tomato soup")]
    [InlineData("tomato_soup")]
    [InlineData("tomato/soup")]
    [InlineData("tomato.soup")]
    [InlineData("шопска-салата")]
    [InlineData("tömato")]
    [InlineData("<script>")]
    public void GetRecipe_InvalidSlugs(string slug)
    {
        var result = new GetRecipeQueryValidator().Validate(new GetRecipeQuery(slug, null));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["Slug"]);
    }

    [Fact]
    public void GetRecipe_SlugOfOneHundredCharacters_IsValid_AndOneHundredAndOneIsNot()
    {
        var validator = new GetRecipeQueryValidator();

        validator.Validate(new GetRecipeQuery(new string('a', Slug.MaxLength), null)).IsValid.ShouldBeTrue();
        validator.Validate(new GetRecipeQuery(new string('a', Slug.MaxLength + 1), null)).IsValid.ShouldBeFalse();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(50)]
    public void GetRecipe_ServingsFromOneToFifty_AreValid(int servings) =>
        new GetRecipeQueryValidator().Validate(new GetRecipeQuery("soup", servings)).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    [InlineData(51)]
    [InlineData(10_000)]
    public void GetRecipe_ServingsOutsideOneToFifty_AreInvalid(int servings)
    {
        var result = new GetRecipeQueryValidator().Validate(new GetRecipeQuery("soup", servings));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe(["Servings"]);
    }

    [Fact]
    public void GetRecipe_NullServings_IsValid() =>
        new GetRecipeQueryValidator().Validate(new GetRecipeQuery("soup", null)).IsValid.ShouldBeTrue();

    // ---- language codes (used by the API's language resolution)

    [Theory]
    [InlineData("bg", Language.Bg)]
    [InlineData("en", Language.En)]
    [InlineData("fi", Language.Fi)]
    [InlineData("EN", Language.En)]
    [InlineData(" fi ", Language.Fi)]
    [InlineData("en-GB", Language.En)]
    [InlineData("en_US", Language.En)]
    [InlineData("fi-FI", Language.Fi)]
    [InlineData("bg-BG", Language.Bg)]
    public void LanguageCodes_TryParse_AcceptsCodesAndRegionTags(string code, Language expected)
    {
        LanguageCodes.TryParse(code, out var language).ShouldBeTrue();
        language.ShouldBe(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("de")]
    [InlineData("de-DE")]
    [InlineData("english")]
    [InlineData("-en")]
    [InlineData("*")]
    public void LanguageCodes_TryParse_RejectsUnsupportedValues_AndFallsBackToBulgarian(string? code)
    {
        LanguageCodes.TryParse(code, out var language).ShouldBeFalse();
        language.ShouldBe(Language.Bg);
    }

    [Fact]
    public void LanguageCodes_All_IsBgEnFi_AndCodesRoundTrip()
    {
        LanguageCodes.All.ShouldBe([Language.Bg, Language.En, Language.Fi]);
        LanguageCodes.Default.ShouldBe(Language.Bg);
        LanguageCodes.All.Select(l => l.ToCode()).ShouldBe(["bg", "en", "fi"]);
    }
}

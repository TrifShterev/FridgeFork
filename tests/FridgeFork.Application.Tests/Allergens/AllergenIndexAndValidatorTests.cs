using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Admin.Allergens;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Allergens;

/// <summary>Only confirmed allergens may be in the in-memory catalogue; the admin validators.</summary>
public sealed class AllergenIndexAndValidatorTests
{
    [Fact]
    public void AnUnconfirmedRow_WithFlags_IsIndexedAsNone()
    {
        var index = new TestCatalogue()
            .Product("oats")
            .Allergens("oats", Allergen.Gluten | Allergen.Oats, confirmed: false)
            .Recipe("porridge", Course.Main, "x", ["oats"])
            .Index();

        var product = index.Current.Products[P("oats")];
        product.Allergens.ShouldBe(Allergen.None);
        product.IsAllergenConfirmed.ShouldBeFalse();
    }

    [Fact]
    public void AConfirmedRow_KeepsItsFlags()
    {
        var index = new TestCatalogue()
            .Product("milk")
            .Allergens("milk", Allergen.Milk, confirmed: true)
            .Recipe("x", Course.Main, "x", ["milk"])
            .Index();

        index.Current.Products[P("milk")].Allergens.ShouldBe(Allergen.Milk);
        index.Current.Products[P("milk")].IsAllergenConfirmed.ShouldBeTrue();
    }

    [Fact]
    public void ApplyProductAllergens_ConfirmsInMemory_AndDropsOnUnconfirm_LeavingOthersAlone()
    {
        var index = new TestCatalogue().Products("milk", "egg").Recipe("x", Course.Main, "x", ["milk", "egg"]).Index();

        index.ApplyProductAllergens(P("milk"), Allergen.Milk, isConfirmed: true);
        index.Current.Products[P("milk")].Allergens.ShouldBe(Allergen.Milk);
        index.Current.Products[P("milk")].IsAllergenConfirmed.ShouldBeTrue();
        index.Current.Products[P("egg")].IsAllergenConfirmed.ShouldBeFalse();

        index.ApplyProductAllergens(P("milk"), Allergen.Milk, isConfirmed: false);
        index.Current.Products[P("milk")].Allergens.ShouldBe(Allergen.None);
        index.Current.Products[P("milk")].IsAllergenConfirmed.ShouldBeFalse();
    }

    [Fact]
    public void ApplyProductAllergens_ForAnUnknownProduct_IsIgnored()
    {
        var index = new TestCatalogue().Products("milk").Recipe("x", Course.Main, "x", ["milk"]).Index();

        Should.NotThrow(() => index.ApplyProductAllergens(Guid.NewGuid(), Allergen.Milk, true));
    }

    // ---------------------------------------------------------------- validators

    private static string[] Split(string csv) => csv.Length == 0 ? [] : csv.Split(',');

    private static bool Valid(params string[]? codes) =>
        new ConfirmProductAllergensRequestValidator().Validate(new ConfirmProductAllergensRequest(codes)).IsValid;

    [Theory]
    [InlineData("")]
    [InlineData("milk")]
    [InlineData("gluten,rye")]
    [InlineData("wheat")]
    [InlineData("nuts,walnut,eggs")]
    public void Confirm_AcceptsValidSets(string csv) => Valid(Split(csv)).ShouldBeTrue();

    [Theory]
    [InlineData("gluten")]
    [InlineData("nuts")]
    [InlineData("nuts,milk")]
    [InlineData("unobtainium")]
    [InlineData("Milk")]
    public void Confirm_RejectsInvalidSets(string csv) => Valid(Split(csv)).ShouldBeFalse();

    [Fact]
    public void Confirm_RejectsNull_AndMoreThan64Codes()
    {
        Valid(null).ShouldBeFalse();
        Valid("").ShouldBeFalse();
        Valid([.. Enumerable.Repeat("milk", 65)]).ShouldBeFalse();
        Valid([.. Enumerable.Repeat("milk", 64)]).ShouldBeTrue();
    }

    [Fact]
    public void Confirm_ErrorsAreOnTheAllergensKey()
    {
        var result = new ConfirmProductAllergensRequestValidator().Validate(new ConfirmProductAllergensRequest(["gluten"]));

        result.Errors.Select(e => e.PropertyName).Distinct().ShouldBe(["allergens"]);
    }

    private static bool QueryValid(AllergenReviewQueueQuery q) => new AllergenReviewQueueQueryValidator().Validate(q).IsValid;

    [Fact]
    public void Queue_DefaultsAreValid() => QueryValid(new(null, null, null, null, null, null)).ShouldBeTrue();

    [Theory]
    [InlineData(0, 25, false)]
    [InlineData(1, 0, false)]
    [InlineData(1, 101, false)]
    [InlineData(1, 100, true)]
    [InlineData(100_001, 25, false)]
    [InlineData(2, 1, true)]
    public void Queue_PagingBounds(int page, int pageSize, bool valid) =>
        QueryValid(new(null, null, null, null, page, pageSize)).ShouldBe(valid);

    [Fact]
    public void Queue_SearchTextBounds()
    {
        QueryValid(new(null, null, new string('a', 100), null, null, null)).ShouldBeTrue();
        QueryValid(new(null, null, new string('a', 101), null, null, null)).ShouldBeFalse();
        QueryValid(new(null, null, "50%_off", null, null, null)).ShouldBeTrue();
        QueryValid(new(null, null, "a\nb", null, null, null)).ShouldBeFalse();
    }

    [Fact]
    public void Queue_RejectsUndefinedEnums()
    {
        QueryValid(new((AllergenReviewStatusFilter)99, null, null, null, null, null)).ShouldBeFalse();
        QueryValid(new(null, (AllergenConfidenceFilter)99, null, null, null, null)).ShouldBeFalse();
        QueryValid(new(null, null, null, (AllergenReviewSort)99, null, null)).ShouldBeFalse();
    }
}

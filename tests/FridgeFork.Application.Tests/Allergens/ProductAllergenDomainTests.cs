using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Tests.Allergens;

/// <summary>The allergen state machine on <see cref="Product"/>.</summary>
public sealed class ProductAllergenDomainTests
{
    private static readonly DateTime At = new(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);

    private static Product NewProduct() => new();

    [Fact]
    public void NewProduct_IsUnclassified_WithNoAllergens()
    {
        var product = NewProduct();

        product.AllergenStatus.ShouldBe(ClassificationStatus.Unclassified);
        product.Allergens.ShouldBe(Allergen.None);
    }

    [Fact]
    public void Suggest_SetsSuggested_Normalizes_AndKeepsTheNote()
    {
        var product = NewProduct();

        product.SuggestAllergens(Allergen.Almond, "low", "almond flour").ShouldBeTrue();

        product.AllergenStatus.ShouldBe(ClassificationStatus.Suggested);
        product.Allergens.ShouldBe(Allergen.Nuts | Allergen.Almond);
        product.AllergenDraftConfidence.ShouldBe("low");
        product.AllergenDraftReason.ShouldBe("almond flour");
    }

    [Fact]
    public void Suggest_OverwritesAnEarlierSuggestion()
    {
        var product = NewProduct();
        product.SuggestAllergens(Allergen.Milk);

        product.SuggestAllergens(Allergen.Eggs).ShouldBeTrue();

        product.Allergens.ShouldBe(Allergen.Eggs);
    }

    [Fact]
    public void Suggest_RefusesWhenConfirmed()
    {
        var product = NewProduct();
        product.ConfirmAllergens(Allergen.Milk, Guid.NewGuid(), At);

        product.SuggestAllergens(Allergen.Fish, "high", "x").ShouldBeFalse();

        product.Allergens.ShouldBe(Allergen.Milk);
        product.AllergenStatus.ShouldBe(ClassificationStatus.Confirmed);
    }

    [Fact]
    public void Confirm_SetsStatusReviewerAndTime()
    {
        var product = NewProduct();
        var reviewer = Guid.NewGuid();

        product.ConfirmAllergens(Allergen.Eggs, reviewer, At);

        product.AllergenStatus.ShouldBe(ClassificationStatus.Confirmed);
        product.AllergensReviewedBy.ShouldBe(reviewer);
        product.AllergensReviewedAt.ShouldBe(At);
        product.Allergens.ShouldBe(Allergen.Eggs);
    }

    [Fact]
    public void Confirm_AcceptsANullReviewer_AndNormalizesADetailOnlyValue()
    {
        var product = NewProduct();

        product.ConfirmAllergens(Allergen.Walnut, null, At);

        product.AllergensReviewedBy.ShouldBeNull();
        product.Allergens.ShouldBe(Allergen.Nuts | Allergen.Walnut);
    }

    [Fact]
    public void Confirm_NoneIsAValidConfirmation()
    {
        var product = NewProduct();
        product.SuggestAllergens(Allergen.Milk);

        product.ConfirmAllergens(Allergen.None, null, At);

        product.AllergenStatus.ShouldBe(ClassificationStatus.Confirmed);
        product.Allergens.ShouldBe(Allergen.None);
    }

    [Theory]
    [InlineData(1L << 60)]
    [InlineData(1L << 14)]
    public void Confirm_ThrowsOnUndefinedBits(long bits)
    {
        var product = NewProduct();

        Should.Throw<ArgumentException>(() => product.ConfirmAllergens((Allergen)bits, null, At));

        product.AllergenStatus.ShouldBe(ClassificationStatus.Unclassified);
    }

    [Fact]
    public void Confirm_OverwritesSuggested_AndKeepsTheDraftNote()
    {
        var product = NewProduct();
        product.SuggestAllergens(Allergen.Oats, "low", "maybe oats");

        product.ConfirmAllergens(Allergen.Oats | Allergen.Wheat, Guid.NewGuid(), At);

        product.Allergens.ShouldBe(Allergen.Gluten | Allergen.Oats | Allergen.Wheat);
        product.AllergenDraftConfidence.ShouldBe("low");
        product.AllergenDraftReason.ShouldBe("maybe oats");
    }
}

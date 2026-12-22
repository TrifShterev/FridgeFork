using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Admin.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Tests.Nutrition.Review;

public sealed class NutritionReviewValidatorTests
{
    private static readonly Guid Id = Guid.Parse("11111111-0000-0000-0000-000000000001");

    private static string V(int bytes) => Convert.ToBase64String(new byte[bytes]);

    // ---- rowVersion ----

    [Theory]
    [InlineData(null, true)]
    [InlineData("AAAAAAAAB9A=", true)]
    [InlineData("AQ==", true)]
    [InlineData("", false)]
    [InlineData("not base64!", false)]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==", false)]
    public void RowVersion_NullOrBase64(string? value, bool ok) =>
        new NutritionReviewCommandValidator().Validate(new NutritionReviewCommand(Id, value)).IsValid.ShouldBe(ok);

    [Fact]
    public void RowVersion_Is16BytesAtMost()
    {
        var validator = new NutritionReviewCommandValidator();

        validator.Validate(new NutritionReviewCommand(Id, V(16))).IsValid.ShouldBeTrue();
        validator.Validate(new NutritionReviewCommand(Id, V(17))).IsValid.ShouldBeFalse();
        validator.Validate(new NutritionReviewCommand(Id, V(0))).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void EmptyProductId_IsInvalid() =>
        new NutritionReviewCommandValidator().Validate(new NutritionReviewCommand(Guid.Empty, null)).IsValid.ShouldBeFalse();

    // ---- density 0.05..3, four decimals ----

    [Theory]
    [InlineData(0.05, true)]
    [InlineData(3, true)]
    [InlineData(0.9999, true)]
    [InlineData(0.0499, false)]
    [InlineData(3.0001, false)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(0.12345, false)]
    public void Density_Range_And_FourDecimals(double value, bool ok) =>
        new SetNutritionDensityCommandValidator().Validate(new SetNutritionDensityCommand(Id, new SetNutritionDensityRequest(null, (decimal)value))).IsValid.ShouldBe(ok);

    [Fact]
    public void Density_NullRemovesIt_AndABadVersionFails()
    {
        var validator = new SetNutritionDensityCommandValidator();

        validator.Validate(new SetNutritionDensityCommand(Id, new SetNutritionDensityRequest(null, null))).IsValid.ShouldBeTrue();
        validator.Validate(new SetNutritionDensityCommand(Id, new SetNutritionDensityRequest("%%", 1m))).Errors.Single().PropertyName.ShouldBe("rowVersion");
    }

    // ---- unit weights ----

    [Theory]
    [InlineData(0.01, true)]
    [InlineData(20000, true)]
    [InlineData(12.345, true)]
    [InlineData(0.009, false)]
    [InlineData(20000.001, false)]
    [InlineData(0, false)]
    [InlineData(-5, false)]
    [InlineData(1.2345, false)]
    public void UnitWeight_Grams_Range_And_ThreeDecimals(double grams, bool ok) =>
        new SaveNutritionUnitWeightCommandValidator()
            .Validate(new SaveNutritionUnitWeightCommand(Id, Unit.Piece, new SaveNutritionUnitWeightRequest(null, (decimal)grams))).IsValid.ShouldBe(ok);

    [Theory]
    [InlineData(Unit.Piece, true)]
    [InlineData(Unit.Clove, true)]
    [InlineData(Unit.Teaspoon, true)]
    [InlineData(Unit.Pinch, true)]
    [InlineData(Unit.Gram, false)]
    [InlineData(Unit.Kilogram, false)]
    [InlineData(Unit.Unspecified, false)]
    [InlineData((Unit)9999, false)]
    public void UnitWeight_Unit_IsNeverAMassUnit(Unit unit, bool ok)
    {
        new SaveNutritionUnitWeightCommandValidator().Validate(new SaveNutritionUnitWeightCommand(Id, unit, new SaveNutritionUnitWeightRequest(null, 5m))).IsValid.ShouldBe(ok);
        new DeleteNutritionUnitWeightCommandValidator().Validate(new DeleteNutritionUnitWeightCommand(Id, unit, null)).IsValid.ShouldBe(ok);
    }

    [Fact]
    public void UnitWeight_NullGrams_MeansConfirmTheStoredOne() =>
        new SaveNutritionUnitWeightCommandValidator().Validate(new SaveNutritionUnitWeightCommand(Id, Unit.Piece, new SaveNutritionUnitWeightRequest(null, null))).IsValid.ShouldBeTrue();

    // ---- bulk ----

    private static ConfirmNutritionBulkItem Item(Guid id, string? v = null) => new(id, v);

    private static ConfirmNutritionBulkRequest Bulk(int n) =>
        new([.. Enumerable.Range(1, n).Select(i => Item(new Guid(i, 0, 0, new byte[8])))]);

    [Fact]
    public void Bulk_1To100Items()
    {
        var validator = new ConfirmNutritionBulkRequestValidator();

        validator.Validate(Bulk(1)).IsValid.ShouldBeTrue();
        validator.Validate(Bulk(100)).IsValid.ShouldBeTrue();
        validator.Validate(Bulk(101)).Errors.Single().PropertyName.ShouldBe("items");
        validator.Validate(Bulk(0)).Errors.Single().PropertyName.ShouldBe("items");
        validator.Validate(new ConfirmNutritionBulkRequest(null)).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void Bulk_DuplicatesBadIdsAndBadVersions()
    {
        var validator = new ConfirmNutritionBulkRequestValidator();

        var dup = validator.Validate(new ConfirmNutritionBulkRequest([Item(Id), Item(Id)]));
        dup.Errors.Single().ErrorMessage.ShouldContain(Id.ToString());
        validator.Validate(new ConfirmNutritionBulkRequest([Item(Guid.Empty)])).IsValid.ShouldBeFalse();
        validator.Validate(new ConfirmNutritionBulkRequest([Item(Id, "bad!")])).IsValid.ShouldBeFalse();
        validator.Validate(new ConfirmNutritionBulkRequest([Item(Id, V(8))])).IsValid.ShouldBeTrue();
    }

    // ---- confirm all (by filter) ----

    private static ConfirmNutritionAllRequest All(
        NutritionConfirmAllScope? scope = NutritionConfirmAllScope.Suggested, string? source = null, string? q = null, int? limit = null) =>
        new(scope, Source: source, Q: q, Limit: limit);

    [Fact]
    public void ConfirmAll_ScopeIsRequiredAndKnown()
    {
        var validator = new ConfirmNutritionAllRequestValidator();

        validator.Validate(All(null)).IsValid.ShouldBeFalse();
        validator.Validate(All((NutritionConfirmAllScope)7)).IsValid.ShouldBeFalse();
        validator.Validate(All(NutritionConfirmAllScope.Suggested)).IsValid.ShouldBeTrue();
        validator.Validate(All(NutritionConfirmAllScope.All)).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void ConfirmAll_UnknownFilterEnumsAreInvalid()
    {
        var validator = new ConfirmNutritionAllRequestValidator();
        var scope = NutritionConfirmAllScope.All;

        validator.Validate(new ConfirmNutritionAllRequest(scope, Status: (NutritionReviewStatusFilter)99)).IsValid.ShouldBeFalse();
        validator.Validate(new ConfirmNutritionAllRequest(scope, Method: (NutritionMethodFilter)99)).IsValid.ShouldBeFalse();
        validator.Validate(new ConfirmNutritionAllRequest(scope, Confidence: (NutritionConfidenceFilter)99)).IsValid.ShouldBeFalse();
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(200, true)]
    [InlineData(500, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(501, false)]
    public void ConfirmAll_LimitIs1To500(int? limit, bool ok) =>
        new ConfirmNutritionAllRequestValidator().Validate(All(limit: limit)).IsValid.ShouldBe(ok);

    [Theory]
    [InlineData("fineli", true)]
    [InlineData("usda-sr", true)]
    [InlineData("  ", true)]
    [InlineData(null, true)]
    [InlineData("Fineli", false)]
    [InlineData("bad source", false)]
    [InlineData("a;drop", false)]
    public void ConfirmAll_SourceIsACodeOrBlank(string? source, bool ok) =>
        new ConfirmNutritionAllRequestValidator().Validate(All(source: source)).IsValid.ShouldBe(ok);

    [Fact]
    public void ConfirmAll_SearchIsOnePlainLineOfAtMost100Characters()
    {
        var validator = new ConfirmNutritionAllRequestValidator();

        validator.Validate(All(q: "apple")).IsValid.ShouldBeTrue();
        validator.Validate(All(q: "   ")).IsValid.ShouldBeTrue();
        validator.Validate(All(q: new string('a', 100))).IsValid.ShouldBeTrue();
        validator.Validate(All(q: new string('a', 101))).IsValid.ShouldBeFalse();
        validator.Validate(All(q: "two\nlines")).IsValid.ShouldBeFalse();
    }

    // ---- preview ----

    private static PreviewNutritionCommand Preview(PreviewNutritionRequest body) => new(Id, Language.En, body);

    private static PreviewNutritionRequest Body(
        Guid? food = null, bool? noMatch = null, bool? confirm = null, decimal? density = null, IReadOnlyList<PreviewUnitWeightDto>? weights = null) =>
        new(food, noMatch, confirm, null, density, weights);

    [Fact]
    public void Preview_AtMostOneOfFoodNoMatchConfirm()
    {
        var validator = new PreviewNutritionCommandValidator();

        validator.Validate(Preview(Body())).IsValid.ShouldBeTrue();
        validator.Validate(Preview(Body(food: Id))).IsValid.ShouldBeTrue();
        validator.Validate(Preview(Body(noMatch: true))).IsValid.ShouldBeTrue();
        validator.Validate(Preview(Body(confirm: true))).IsValid.ShouldBeTrue();
        validator.Validate(Preview(Body(food: Id, noMatch: true))).IsValid.ShouldBeFalse();
        validator.Validate(Preview(Body(noMatch: true, confirm: true))).IsValid.ShouldBeFalse();
        validator.Validate(Preview(Body(food: Id, confirm: true))).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void Preview_AnEmptyFoodId_IsRejectedOnFoodId_ButNullAndARealIdAreValid()
    {
        var validator = new PreviewNutritionCommandValidator();

        var empty = validator.Validate(Preview(Body(food: Guid.Empty)));

        empty.IsValid.ShouldBeFalse();
        var error = empty.Errors.ShouldHaveSingleItem();
        error.PropertyName.ShouldEndWith("FoodId", Case.Insensitive);
        error.ErrorCode.ShouldBe("NotEqualValidator");
        validator.Validate(Preview(Body(food: null))).IsValid.ShouldBeTrue();
        validator.Validate(Preview(Body(food: Guid.NewGuid()))).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void Preview_DensityAndUnitWeights()
    {
        var validator = new PreviewNutritionCommandValidator();
        var twenty = Enumerable.Range(0, 20).Select(_ => new PreviewUnitWeightDto(Unit.Piece, 1m)).ToArray();

        validator.Validate(Preview(Body(density: 0.04m))).IsValid.ShouldBeFalse();
        validator.Validate(Preview(Body(density: 1m))).IsValid.ShouldBeTrue();
        validator.Validate(Preview(Body(weights: [new(Unit.Piece, 5m), new(Unit.Clove, 3m)]))).IsValid.ShouldBeTrue();
        validator.Validate(Preview(Body(weights: [new(Unit.Piece, 5m), new(Unit.Piece, 6m)]))).IsValid.ShouldBeFalse();
        validator.Validate(Preview(Body(weights: [new(Unit.Gram, 5m)]))).IsValid.ShouldBeFalse();
        validator.Validate(Preview(Body(weights: [new(Unit.Piece, 0m)]))).IsValid.ShouldBeFalse();
        validator.Validate(Preview(Body(weights: [new(Unit.Piece, 20001m)]))).IsValid.ShouldBeFalse();
        validator.Validate(Preview(Body(weights: [.. Enumerable.Range(0, 21).Select(_ => new PreviewUnitWeightDto(Unit.Piece, 1m))]))).IsValid.ShouldBeFalse();
        twenty.Length.ShouldBe(20);
    }

    // ---- default amount per line, 0.1..1000, two decimals ----

    [Theory]
    [InlineData(0.1, true)]
    [InlineData(1000, true)]
    [InlineData(25.5, true)]
    [InlineData(0.09, false)]
    [InlineData(1000.01, false)]
    [InlineData(12.345, false)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    public void DefaultAmount_Range_And_TwoDecimals(double value, bool ok)
    {
        new SetNutritionDefaultAmountCommandValidator().Validate(new SetNutritionDefaultAmountCommand(Id, new SetNutritionDefaultAmountRequest(null, (decimal)value))).IsValid.ShouldBe(ok);
        new PreviewNutritionCommandValidator().Validate(Preview(new PreviewNutritionRequest(null, null, null, null, null, null, (decimal)value))).IsValid.ShouldBe(ok);
    }

    [Fact]
    public void DefaultAmount_NullIsValid_AndABadVersionOrEmptyIdFails()
    {
        var validator = new SetNutritionDefaultAmountCommandValidator();

        validator.Validate(new SetNutritionDefaultAmountCommand(Id, new SetNutritionDefaultAmountRequest(null, null))).IsValid.ShouldBeTrue();
        validator.Validate(new SetNutritionDefaultAmountCommand(Id, new SetNutritionDefaultAmountRequest("%%", 5m))).Errors.Single().PropertyName.ShouldBe("rowVersion");
        validator.Validate(new SetNutritionDefaultAmountCommand(Guid.Empty, new SetNutritionDefaultAmountRequest(null, 5m))).IsValid.ShouldBeFalse();
        new PreviewNutritionCommandValidator().Validate(Preview(new PreviewNutritionRequest(null, null, null, null, null, null, null))).IsValid.ShouldBeTrue();
    }

    // ---- queries ----

    [Theory]
    [InlineData("fineli", true)]
    [InlineData("usda-sr", true)]
    [InlineData("Fineli", false)]
    [InlineData("a b", false)]
    [InlineData("", false)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", false)]
    public void Queue_SourceCode(string source, bool ok) =>
        new NutritionReviewQueueQueryValidator().Validate(new NutritionReviewQueueQuery(null, null, null, source, null, null, null, null, null)).IsValid.ShouldBe(ok);

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(100000, 100, true)]
    [InlineData(0, 25, false)]
    [InlineData(100001, 25, false)]
    [InlineData(1, 0, false)]
    [InlineData(1, 101, false)]
    public void Queue_Paging(int page, int size, bool ok) =>
        new NutritionReviewQueueQueryValidator().Validate(new NutritionReviewQueueQuery(null, null, null, null, null, null, null, page, size)).IsValid.ShouldBe(ok);

    [Fact]
    public void Queue_SearchTextIsAtMost100AndEnumsAreChecked()
    {
        var validator = new NutritionReviewQueueQueryValidator();

        validator.Validate(new NutritionReviewQueueQuery(null, null, null, null, null, null, new string('x', 100), null, null)).IsValid.ShouldBeTrue();
        validator.Validate(new NutritionReviewQueueQuery(null, null, null, null, null, null, new string('x', 101), null, null)).IsValid.ShouldBeFalse();
        validator.Validate(new NutritionReviewQueueQuery((NutritionReviewStatusFilter)99, null, null, null, null, null, null, null, null)).IsValid.ShouldBeFalse();
    }

    [Theory]
    [InlineData("ab", true)]
    [InlineData("a", false)]
    [InlineData("", false)]
    [InlineData(" a ", false)]
    [InlineData(null, false)]
    public void FoodSearch_QueryLength(string? q, bool ok) =>
        new NutritionFoodSearchQueryValidator().Validate(new NutritionFoodSearchQuery(q, null, null, null, null, null)).IsValid.ShouldBe(ok);

    [Fact]
    public void FoodSearch_PagingAndLength()
    {
        var validator = new NutritionFoodSearchQueryValidator();

        validator.Validate(new NutritionFoodSearchQuery(new string('x', 101), null, null, null, null, null)).IsValid.ShouldBeFalse();
        validator.Validate(new NutritionFoodSearchQuery("apple", null, null, null, 1, 50)).IsValid.ShouldBeTrue();
        validator.Validate(new NutritionFoodSearchQuery("apple", null, null, null, 1, 51)).IsValid.ShouldBeFalse();
        validator.Validate(new NutritionFoodSearchQuery("apple", null, null, null, 10_001, 10)).IsValid.ShouldBeFalse();
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(5000, true)]
    [InlineData(0, false)]
    [InlineData(5001, false)]
    public void Stats_Top(int top, bool ok) =>
        new NutritionReviewStatsQueryValidator().Validate(new NutritionReviewStatsQuery(top)).IsValid.ShouldBe(ok);

    [Fact]
    public void Negligible_And_ChangeFood_Validate_VersionAndFood()
    {
        new SetNutritionNegligibleCommandValidator().Validate(new SetNutritionNegligibleCommand(Id, new SetNutritionNegligibleRequest("zz!", true))).IsValid.ShouldBeFalse();
        new ChangeNutritionFoodCommandValidator().Validate(new ChangeNutritionFoodCommand(Id, new ChangeNutritionFoodRequest(null, Guid.Empty))).IsValid.ShouldBeFalse();
        new ChangeNutritionFoodCommandValidator().Validate(new ChangeNutritionFoodCommand(Id, new ChangeNutritionFoodRequest(null, Id))).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("AAAAAAAAB9A=", true)]
    [InlineData("AAAAAAAAB9A", false)]
    public void RowVersion_RoundTripsAndRejectsUnpadded(string value, bool ok)
    {
        NutritionRowVersion.TryDecode(value, out var bytes).ShouldBe(ok);
        if (ok)
        {
            NutritionRowVersion.Encode(bytes).ShouldBe(value);
        }
    }
    // ---- dish type and yield group ----

    [Theory]
    [InlineData(null, true)]
    [InlineData(DishType.Oven, true)]
    [InlineData(DishType.Soup, true)]
    [InlineData((DishType)0, false)]
    [InlineData((DishType)99, false)]
    public void DishType_NullOrAKnownValue(DishType? value, bool ok)
    {
        var request = new SetRecipeDishTypeRequest(value);

        new SetRecipeDishTypeRequestValidator().Validate(request).IsValid.ShouldBe(ok);
        new SetRecipeDishTypeCommandValidator().Validate(new SetRecipeDishTypeCommand(Id, Language.En, request)).IsValid.ShouldBe(ok);
    }

    [Fact]
    public void DishTypeCommand_NeedsARecipeId() =>
        new SetRecipeDishTypeCommandValidator()
            .Validate(new SetRecipeDishTypeCommand(Guid.Empty, Language.En, new SetRecipeDishTypeRequest(null)))
            .IsValid.ShouldBeFalse();

    [Theory]
    [InlineData(null, true)]
    [InlineData(YieldGroup.NoChange, true)]
    [InlineData(YieldGroup.RedMeat, true)]
    [InlineData((YieldGroup)999, false)]
    [InlineData((YieldGroup)(-1), false)]
    public void YieldGroup_NullOrAKnownValue(YieldGroup? value, bool ok)
    {
        var result = new SetNutritionYieldGroupCommandValidator()
            .Validate(new SetNutritionYieldGroupCommand(Id, new SetNutritionYieldGroupRequest(value)));

        result.IsValid.ShouldBe(ok);
        if (!ok)
        {
            result.Errors.Single().PropertyName.ShouldBe("yieldGroup");
        }
    }
}

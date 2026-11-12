using System.Globalization;
using FluentValidation.Results;
using FridgeFork.Application.Common;
using FridgeFork.Application.MyFridge;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.MyFridge;

/// <summary>FluentValidation rules of the fridge requests. Property names are the C# paths; the API camel-cases them.</summary>
public sealed class FridgeValidatorTests
{
    private static Guid Id(int n) => new(n, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]);

    private static AddFridgeItemDto Item(int n, DateOnly? expiresOn = null, QuantityDto? quantity = null) =>
        new(Id(n), quantity, expiresOn);

    private static ValidationResult ValidateAdd(params AddFridgeItemDto[] items) =>
        new AddFridgeItemsRequestValidator(FridgeClock.Today).Validate(new AddFridgeItemsRequest(items));

    private static ValidationResult ValidateUpdate(Guid productId, UpdateFridgeItemRequest body) =>
        new UpdateFridgeItemCommandValidator(FridgeClock.Today).Validate(new UpdateFridgeItemCommand(productId, body));

    private static string[] Properties(ValidationResult result) => [.. result.Errors.Select(e => e.PropertyName).Distinct()];

    private static DateOnly D(string text) => DateOnly.Parse(text, CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- the bounds

    [Fact]
    public void Bounds_AreTheDocumentedOnes()
    {
        FridgeRules.MinExpiresOn.ShouldBe(new DateOnly(2000, 1, 1));
        FridgeRules.MaxExpiresOnYearsAhead.ShouldBe(10);
        FridgeRules.MaxExpiresOn(FridgeClock.Today).ShouldBe(new DateOnly(2036, 11, 12));
        FridgeRules.MaxItemsPerRequest.ShouldBe(100);
        FridgeOptions.DefaultMaxItems.ShouldBe(100);
    }

    // ---------------------------------------------------------------- AddFridgeItemsRequest

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void Add_OneToAHundredDistinctItems_AreValid(int count)
    {
        var items = Enumerable.Range(1, count).Select(n => Item(n)).ToArray();
        ValidateAdd(items).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void Add_AnEmptyList_IsInvalidOnItems()
    {
        var result = ValidateAdd();
        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldContain("Items");
    }

    [Fact]
    public void Add_OneHundredAndOne_IsInvalidOnItems()
    {
        var result = ValidateAdd([.. Enumerable.Range(1, 101).Select(n => Item(n))]);
        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldContain("Items");
    }

    [Fact]
    public void Add_TheSameProductTwice_IsInvalid()
    {
        var result = ValidateAdd(Item(1), Item(2), Item(1));
        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldContain("Items");
    }

    [Fact]
    public void Add_AnEmptyProductId_IsInvalidOnTheItemsProductId()
    {
        var result = ValidateAdd(new AddFridgeItemDto(Guid.Empty));
        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName.Contains("ProductId", StringComparison.Ordinal) && e.PropertyName.Contains("[0]", StringComparison.Ordinal));
    }

    [Fact]
    public void Add_ANullItem_IsInvalid()
    {
        var result = new AddFridgeItemsRequestValidator(FridgeClock.Today)
            .Validate(new AddFridgeItemsRequest([null!]));
        result.IsValid.ShouldBeFalse();
    }

    [Fact]
    public void Add_ANegativeQuantity_IsInvalid() =>
        ValidateAdd(Item(1, quantity: new QuantityDto(Unit.Gram, Amount: -1m))).IsValid.ShouldBeFalse();

    [Fact]
    public void Add_AQuantityAboveTheMaximum_IsInvalid() =>
        ValidateAdd(Item(1, quantity: new QuantityDto(Unit.Gram, Amount: QuantityDtoValidator.MaxAmount + 1))).IsValid.ShouldBeFalse();

    [Fact]
    public void Add_AValidQuantityAndRange_IsValid() =>
        ValidateAdd(Item(1, quantity: new QuantityDto(Unit.Gram, 2m, 3m))).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData("1999-12-31", false)]
    [InlineData("2000-01-01", true)]
    [InlineData("2026-11-12", true)]
    [InlineData("2036-11-12", true)]
    [InlineData("2036-11-13", false)]
    public void Add_ExpiresOn_IsBetween2000AndTenYearsAhead(string date, bool valid) =>
        ValidateAdd(Item(1, expiresOn: D(date))).IsValid.ShouldBe(valid);

    [Fact]
    public void Add_NoExpiry_IsValid() => ValidateAdd(Item(1, expiresOn: null)).IsValid.ShouldBeTrue();

    [Fact]
    public void Add_AnExpiryOutOfRange_IsReportedOnItsItem()
    {
        var result = ValidateAdd(Item(1), Item(2, expiresOn: D("1990-01-01")));
        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName.Contains("ExpiresOn", StringComparison.Ordinal) && e.PropertyName.Contains("[1]", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- UpdateFridgeItemCommand

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    public void Update_EachSingleChange_IsValid(bool quantity, bool clearQuantity, bool expiry, bool clearExpiry)
    {
        var body = new UpdateFridgeItemRequest(
            Quantity: quantity ? new QuantityDto(Unit.Piece, 2m) : null,
            ClearQuantity: clearQuantity,
            ExpiresOn: expiry ? new DateOnly(2027, 1, 1) : null,
            ClearExpiresOn: clearExpiry);

        ValidateUpdate(Id(1), body).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void Update_AnEmptyBody_IsRejected()
    {
        var result = ValidateUpdate(Id(1), new UpdateFridgeItemRequest());
        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldContain("body");
    }

    [Fact]
    public void Update_QuantityWithClearQuantity_IsRejected()
    {
        var result = ValidateUpdate(Id(1), new UpdateFridgeItemRequest(new QuantityDto(Unit.Piece, 2m), ClearQuantity: true));
        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldContain("clearQuantity");
    }

    [Fact]
    public void Update_ExpiresOnWithClearExpiresOn_IsRejected()
    {
        var result = ValidateUpdate(Id(1), new UpdateFridgeItemRequest(ExpiresOn: new DateOnly(2027, 1, 1), ClearExpiresOn: true));
        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldContain("clearExpiresOn");
    }

    [Theory]
    [InlineData("1999-12-31", false)]
    [InlineData("2000-01-01", true)]
    [InlineData("2036-11-12", true)]
    [InlineData("2036-11-13", false)]
    public void Update_ExpiresOn_IsBoundedLikeAdd(string date, bool valid) =>
        ValidateUpdate(Id(1), new UpdateFridgeItemRequest(ExpiresOn: D(date))).IsValid.ShouldBe(valid);

    [Fact]
    public void Update_AnEmptyProductId_IsRejected() =>
        ValidateUpdate(Guid.Empty, new UpdateFridgeItemRequest(ClearQuantity: true)).IsValid.ShouldBeFalse();

    [Fact]
    public void Update_ANullBody_IsRejected() =>
        new UpdateFridgeItemCommandValidator(FridgeClock.Today)
            .Validate(new UpdateFridgeItemCommand(Id(1), null!)).IsValid.ShouldBeFalse();

    // ---------------------------------------------------------------- FridgeItemCommand

    [Fact]
    public void Remove_AProductId_IsRequired()
    {
        new FridgeItemCommandValidator().Validate(new FridgeItemCommand(Id(1))).IsValid.ShouldBeTrue();
        new FridgeItemCommandValidator().Validate(new FridgeItemCommand(Guid.Empty)).IsValid.ShouldBeFalse();
    }
}

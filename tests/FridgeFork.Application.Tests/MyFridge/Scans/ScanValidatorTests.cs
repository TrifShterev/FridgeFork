using FluentValidation;
using FridgeFork.Application.Common;
using FridgeFork.Application.MyFridge;
using FridgeFork.Application.MyFridge.Scans;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.MyFridge.Scans;

/// <summary>The SnapMyFridge request rules: the Idempotency-Key, the photo, the confirm body and the query bounds.</summary>
public sealed class ScanValidatorTests
{
    private static readonly FixedNow Clock = new(new DateTimeOffset(2026, 11, 12, 9, 0, 0, TimeSpan.Zero));

    private static ScanFridgePhotoCommand Photo(string? key = null, long length = 3) =>
        new(new MemoryStream([1, 2, 3]), length, key);

    private static ConfirmScanCommandValidator ConfirmValidator() => new(Clock);

    private static ConfirmScanCommand Confirm(params ConfirmScanItem[] items) => new(Guid.NewGuid(), new ConfirmScanRequest(items));

    private static ConfirmScanItem Item(Guid? detection = null, Guid? product = null, QuantityDto? quantity = null, DateOnly? expires = null) =>
        new(detection, product ?? Guid.NewGuid(), quantity, expires);

    private static void ShouldPass<T>(IValidator<T> validator, T model)
    {
        var result = validator.Validate(model);
        result.IsValid.ShouldBeTrue(string.Join("; ", result.Errors.Select(e => $"{e.PropertyName}: {e.ErrorMessage}")));
    }

    private static void ShouldFailOn<T>(IValidator<T> validator, T model, string field)
    {
        var result = validator.Validate(model);
        result.Errors.Select(e => e.PropertyName).ShouldContain(field);
    }

    private static void ShouldFail<T>(IValidator<T> validator, T model) =>
        validator.Validate(model).IsValid.ShouldBeFalse();

    // ---------------------------------------------------------------- Idempotency-Key

    [Theory]
    [InlineData("a")]
    [InlineData("!")]
    [InlineData("~")]
    [InlineData("2f1c-scan_key.v2")]
    public void AKeyOfPrintableAsciiBetweenOneAndSixtyFourCharacters_IsValid(string key) =>
        ScanFridgePhotoCommandValidator.IsValidKey(key).ShouldBeTrue();

    [Fact]
    public void AKeyOfSixtyFourCharacters_IsValid_AndSixtyFiveIsNot()
    {
        ScanFridgePhotoCommandValidator.IsValidKey(new string('k', 64)).ShouldBeTrue();
        ScanFridgePhotoCommandValidator.IsValidKey(new string('k', 65)).ShouldBeFalse();
        SnapFridgeRules.MaxClientKeyLength.ShouldBe(64);
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("tab\there")]
    [InlineData("new\nline")]
    [InlineData("café")]
    [InlineData("del\u007f")]
    [InlineData("emoji\U0001F95A")]
    public void AKeyWithAnEmptyValueOrANonPrintableOrNonAsciiCharacter_IsInvalid(string key) =>
        ScanFridgePhotoCommandValidator.IsValidKey(key).ShouldBeFalse();

    [Fact]
    public void AMissingKey_IsFine()
    {
        ShouldPass(new ScanFridgePhotoCommandValidator(), Photo(key: null));
    }

    [Fact]
    public void AnInvalidKey_IsRejectedOnTheHeaderName()
    {
        ShouldFailOn(new ScanFridgePhotoCommandValidator(), Photo(key: new string('k', 65)), "Idempotency-Key");
        ShouldFailOn(new ScanFridgePhotoCommandValidator(), Photo(key: "bad key"), "Idempotency-Key");
    }

    [Fact]
    public void AnEmptyFile_IsRejected()
    {
        ShouldFailOn(new ScanFridgePhotoCommandValidator(), Photo(length: 0), "file");
    }

    // ---------------------------------------------------------------- the confirm body

    [Fact]
    public void AHundredItems_AreAccepted()
    {
        var items = Enumerable.Range(0, 100).Select(_ => Item()).ToArray();

        ShouldPass(ConfirmValidator(), Confirm(items));
    }

    [Fact]
    public void ACallWithMoreThanAHundredItems_IsRejected()
    {
        var items = Enumerable.Range(0, 101).Select(_ => Item()).ToArray();

        ShouldFailOn(ConfirmValidator(), Confirm(items), "items");
    }

    [Fact]
    public void AnEmptyConfirm_EverythingRejected_IsAccepted()
    {
        ShouldPass(ConfirmValidator(), Confirm());
    }

    [Fact]
    public void TheSameProductTwice_IsRejected()
    {
        var product = Guid.NewGuid();

        ShouldFailOn(ConfirmValidator(), Confirm(Item(product: product), Item(product: product)), "items");
    }

    [Fact]
    public void TheSameDetectionTwice_IsRejected()
    {
        var detection = Guid.NewGuid();

        ShouldFailOn(ConfirmValidator(), Confirm(Item(detection, Guid.NewGuid()), Item(detection, Guid.NewGuid())), "items");
    }

    [Fact]
    public void TwoUserAddedItems_WithoutADetection_AreNotDuplicatesOfEachOther()
    {
        // A user-added product has no detection id; two of them are fine as long as the products differ.
        ShouldPass(ConfirmValidator(), Confirm(Item(), Item()));
    }

    [Fact]
    public void AnEmptyProductId_IsRejected()
    {
        ShouldFail(ConfirmValidator(), Confirm(Item(product: Guid.Empty)));
    }

    [Fact]
    public void ANullItem_IsRejected()
    {
        var command = new ConfirmScanCommand(Guid.NewGuid(), new ConfirmScanRequest([null!]));

        ShouldFail(ConfirmValidator(), command);
    }

    [Fact]
    public void AnExpiryDateBeforeTheCatalogueStarts_OrMoreThanTenYearsAhead_IsRejected()
    {
        ShouldFail(ConfirmValidator(), Confirm(Item(expires: new DateOnly(1999, 12, 31))));
        ShouldFail(ConfirmValidator(), Confirm(Item(expires: new DateOnly(2036, 11, 13))));
        ShouldPass(ConfirmValidator(), Confirm(Item(expires: new DateOnly(2026, 11, 20))));
    }

    [Fact]
    public void AQuantityOutOfRange_IsRejected()
    {
        ShouldFail(ConfirmValidator(), Confirm(Item(quantity: new QuantityDto(Unit.Gram, -1))));
        ShouldPass(ConfirmValidator(), Confirm(Item(quantity: new QuantityDto(Unit.Gram, 200))));
    }

    // ---------------------------------------------------------------- the queries

    [Theory]
    [InlineData(1, 20, false)]
    [InlineData(1, 50, false)]
    [InlineData(10_000, 20, false)]
    [InlineData(0, 20, true)]
    [InlineData(1, 51, true)]
    [InlineData(1, 0, true)]
    [InlineData(10_001, 20, true)]
    public void TheHistoryPageBounds_ArePageOneToTenThousandAndPageSizeOneToFifty(int page, int pageSize, bool invalid)
    {
        var validator = new ListScansQueryValidator();
        var query = new ListScansQuery(page, pageSize);

        if (invalid)
        {
            ShouldFail(validator, query);
        }
        else
        {
            ShouldPass(validator, query);
        }
    }

    [Fact]
    public void AnEmptyScanId_IsRejected()
    {
        ShouldFail(new ScanIdQueryValidator(), new ScanIdQuery(Guid.Empty));
    }

    [Theory]
    [InlineData(0, 25, true)]
    [InlineData(91, 25, true)]
    [InlineData(30, 0, true)]
    [InlineData(30, 101, true)]
    [InlineData(1, 1, false)]
    [InlineData(90, 100, false)]
    public void TheStatsWindowAndTopBounds_AreOneToNinetyDaysAndOneToAHundredLabels(int days, int top, bool invalid)
    {
        var validator = new FridgeScanStatsQueryValidator();
        var query = new FridgeScanStatsQuery(days, top);

        if (invalid)
        {
            ShouldFail(validator, query);
        }
        else
        {
            ShouldPass(validator, query);
        }
    }

    /// <summary>A clock that always answers the same instant.</summary>
    private sealed class FixedNow(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

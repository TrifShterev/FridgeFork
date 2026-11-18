using FridgeFork.Application.Users;
using FridgeFork.Application.Users.Legal;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Tests.Users.Legal;

/// <summary>
/// The rules of <c>POST /me/legal-acceptance</c> that need no state: the version in force, the document list shape and
/// the enum values. The pending set itself is checked by the handler (see <see cref="AcceptLegalDocumentsHandlerTests"/>).
/// Codes: a wrong or missing version carries <c>legal-version-mismatch</c>; duplicates, too many documents and a missing
/// list are plain <c>validation</c> (no code).
/// </summary>
public sealed class AcceptLegalDocumentsValidatorTests
{
    private static readonly AcceptLegalDocumentsRequestValidator Validator = new();

    private static AcceptLegalDocumentsRequest Request(params ConsentKind[] documents) =>
        new(LegalDocuments.CurrentVersion, documents);

    private static IReadOnlyList<FluentValidation.Results.ValidationFailure> FailuresOn(string property, AcceptLegalDocumentsRequest request) =>
        [.. Validator.Validate(request).Errors.Where(e => e.PropertyName.StartsWith(property, StringComparison.Ordinal))];

    /// <summary>
    /// FluentValidation fills <c>ErrorCode</c> with its own default when a rule names none, so "no code" means "not one of the
    /// two legal codes" (the API only surfaces those two as <c>code</c>; see <c>ValidationCodes</c>).
    /// </summary>
    private static bool IsALegalCode(string? code) =>
        code is LegalProblemCodes.VersionMismatch or LegalProblemCodes.DocumentsMismatch;

    [Fact]
    public void AValidRequest_Passes() =>
        Validator.Validate(Request(ConsentKind.Terms, ConsentKind.Privacy)).IsValid.ShouldBeTrue();

    [Fact]
    public void AnEmptyList_PassesThisRule_TheHandlerDecidesWhetherItMatches() =>
        Validator.Validate(Request()).IsValid.ShouldBeTrue();

    [Fact]
    public void AllFourDocumentsInAnyOrder_Pass() =>
        Validator.Validate(Request(ConsentKind.Privacy, ConsentKind.Conduct, ConsentKind.Terms, ConsentKind.ContentLicence)).IsValid.ShouldBeTrue();

    // ---------------------------------------------------------------- version

    [Theory]
    [InlineData("2026-11-06")]
    [InlineData("2026-11-13")]
    [InlineData("2026-11-13.3")]
    [InlineData("2026-11-13.2 ")]
    [InlineData("2026-11-13.2.")]
    [InlineData("2026-11-13.2x")]
    public void AVersionThatIsNotInForce_IsRefused_WithTheVersionCode(string version)
    {
        var failures = FailuresOn("Version", new AcceptLegalDocumentsRequest(version, [ConsentKind.Terms]));

        failures.Count.ShouldBe(1);
        failures[0].ErrorCode.ShouldBe(LegalProblemCodes.VersionMismatch);
    }

    [Fact]
    public void AnEmptyVersion_IsRefused_WithTheVersionCode()
    {
        // Contract (endpoint docs): anything other than the current version is 400 validation with code legal-version-mismatch.
        var failures = FailuresOn("Version", new AcceptLegalDocumentsRequest(string.Empty, [ConsentKind.Terms]));

        failures.ShouldNotBeEmpty();
        failures.ShouldAllBe(f => f.ErrorCode == LegalProblemCodes.VersionMismatch);
    }

    [Fact]
    public void AMissingVersion_IsRefused_WithTheVersionCode()
    {
        var failures = FailuresOn("Version", new AcceptLegalDocumentsRequest(null!, [ConsentKind.Terms]));

        failures.ShouldNotBeEmpty();
        failures.ShouldAllBe(f => f.ErrorCode == LegalProblemCodes.VersionMismatch);
    }

    [Fact]
    public void TheCurrentVersion_IsAccepted()
    {
        Validator.Validate(new AcceptLegalDocumentsRequest(LegalDocuments.CurrentVersion, [ConsentKind.Terms])).IsValid.ShouldBeTrue();
    }

    // ---------------------------------------------------------------- documents

    [Fact]
    public void ADuplicatedDocument_IsRefused_WithoutACode()
    {
        var failures = FailuresOn("Documents", Request(ConsentKind.Terms, ConsentKind.Terms));

        failures.Count.ShouldBe(1);
        IsALegalCode(failures[0].ErrorCode).ShouldBeFalse("a duplicate is plain validation");
    }

    [Fact]
    public void MoreThanFourDocuments_AreRefused_WithoutACode()
    {
        var failures = FailuresOn("Documents", Request(ConsentKind.Terms, ConsentKind.Conduct, ConsentKind.ContentLicence, ConsentKind.Privacy, ConsentKind.Terms));

        failures.ShouldNotBeEmpty();
        failures.ShouldAllBe(f => !IsALegalCode(f.ErrorCode));
    }

    [Fact]
    public void ANullDocumentList_IsRefused_WithoutACode()
    {
        var failures = FailuresOn("Documents", new AcceptLegalDocumentsRequest(LegalDocuments.CurrentVersion, null!));

        failures.ShouldNotBeEmpty();
        failures.ShouldAllBe(f => !IsALegalCode(f.ErrorCode));
    }

    [Fact]
    public void AnUndefinedDocumentValue_IsRefused()
    {
        var failures = FailuresOn("Documents", Request((ConsentKind)99));

        failures.ShouldNotBeEmpty();
    }
}

using System.Text.Json;
using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Application.Common;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Tests.Spins;
using FridgeFork.Application.Users;
using FridgeFork.Application.Users.Legal;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Tests.Users.Legal;

/// <summary>
/// <c>AcceptLegalDocumentsHandler</c>: nothing pending is a no-op; the documents must be exactly the pending set (else a
/// validation failure with <c>legal-documents-mismatch</c>); the accepted documents are recorded at the current version
/// and the clock's time, and audited without personal data. The gate (<see cref="LegalAcceptanceGate"/>) answers pending or not.
/// </summary>
public sealed class AcceptLegalDocumentsHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 14, 9, 30, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static IEnumerable<AcceptedConsent> AllAt(string version) =>
        LegalDocuments.AllConsents.Select(kind => new AcceptedConsent(kind, version, Now.UtcDateTime));

    private static (AcceptLegalDocumentsHandler Handler, FakeLegalConsents Consents, RecordingLegalAudit Audit) Build(
        IEnumerable<AcceptedConsent> accepted,
        TestCaller? caller = null)
    {
        var consents = new FakeLegalConsents(accepted);
        var audit = new RecordingLegalAudit();
        var handler = new AcceptLegalDocumentsHandler(consents, audit, caller ?? TestCaller.At(RoleLevel.User), new FixedUtcClock(Now));
        return (handler, consents, audit);
    }

    private static AcceptLegalDocumentsRequest Request(params ConsentKind[] documents) =>
        new(LegalDocuments.CurrentVersion, documents);

    private static async Task<ValidationException> MismatchAsync(AcceptLegalDocumentsHandler handler, AcceptLegalDocumentsRequest request)
    {
        var failure = await Should.ThrowAsync<ValidationException>(() => handler.HandleAsync(request, Token));
        return failure;
    }

    // ---------------------------------------------------------------- nothing pending

    [Fact]
    public async Task NothingPending_IsANoOp_WithNoRowsAndNoAudit()
    {
        var (handler, consents, audit) = Build(AllAt(LegalDocuments.CurrentVersion));

        await handler.HandleAsync(Request(ConsentKind.Terms), Token);

        consents.Recorded.ShouldBeEmpty();
        audit.Entries.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- the pending set must match

    [Fact]
    public async Task ASubsetOfThePendingSet_IsRefused_WithTheMismatchCode()
    {
        var (handler, consents, audit) = Build([]); // all four pending

        var failure = await MismatchAsync(handler, Request(ConsentKind.Terms));

        var error = failure.Errors.ShouldHaveSingleItem();
        error.PropertyName.ShouldBe("documents");
        error.ErrorCode.ShouldBe(LegalProblemCodes.DocumentsMismatch);
        consents.Recorded.ShouldBeEmpty();
        audit.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task ASupersetOfThePendingSet_IsRefused_WithTheMismatchCode()
    {
        // Terms and Privacy are pending; accepting all four is more than was asked.
        var (handler, consents, _) = Build(AllAt("2026-11-06"));

        var failure = await MismatchAsync(handler, Request(ConsentKind.Terms, ConsentKind.Conduct, ConsentKind.ContentLicence, ConsentKind.Privacy));

        failure.Errors.ShouldHaveSingleItem().ErrorCode.ShouldBe(LegalProblemCodes.DocumentsMismatch);
        consents.Recorded.ShouldBeEmpty();
    }

    [Fact]
    public async Task ADifferentSetOfTheSameSize_IsRefused_WithTheMismatchCode()
    {
        // Terms and Privacy are pending; Conduct and Privacy is the wrong pair.
        var (handler, consents, _) = Build(AllAt("2026-11-06"));

        var failure = await MismatchAsync(handler, Request(ConsentKind.Conduct, ConsentKind.Privacy));

        failure.Errors.ShouldHaveSingleItem().ErrorCode.ShouldBe(LegalProblemCodes.DocumentsMismatch);
        consents.Recorded.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- success

    [Fact]
    public async Task TheExactPendingSet_IsRecordedAtTheCurrentVersion_WithTheClockTime()
    {
        var (handler, consents, _) = Build(AllAt("2026-11-06"));

        await handler.HandleAsync(Request(ConsentKind.Privacy, ConsentKind.Terms), Token);

        var recorded = consents.Recorded.ShouldHaveSingleItem();
        recorded.UserId.ShouldBe(TestCaller.DefaultUserId);
        recorded.Version.ShouldBe(LegalDocuments.CurrentVersion);
        recorded.AcceptedAtUtc.ShouldBe(Now.UtcDateTime);
        recorded.Documents.ShouldBe([ConsentKind.Terms, ConsentKind.Privacy]);
    }

    [Fact]
    public async Task TheAcceptance_IsAudited_WithTheVersionAndDocuments_AndNoPersonalData()
    {
        var (handler, _, audit) = Build(AllAt("2026-11-06"));

        await handler.HandleAsync(Request(ConsentKind.Terms, ConsentKind.Privacy), Token);

        var entry = audit.Entries.ShouldHaveSingleItem();
        entry.Action.ShouldBe(AuditActions.LegalAccepted);
        entry.ActorId.ShouldBe(TestCaller.DefaultUserId);
        entry.TargetType.ShouldBe("User");
        entry.TargetId.ShouldBe(TestCaller.DefaultUserId.ToString());
        entry.DetailsJson.ShouldNotBeNull();
        entry.DetailsJson.ShouldNotContain("@");

        using var details = JsonDocument.Parse(entry.DetailsJson);
        details.RootElement.GetProperty("version").GetString().ShouldBe(LegalDocuments.CurrentVersion);
        details.RootElement.GetProperty("documents").EnumerateArray().Select(e => e.GetString()).ShouldBe(["terms", "privacy"]);
    }

    [Fact]
    public async Task AFirstAcceptance_OfAnAccountWithNoRows_RecordsAllFour()
    {
        var (handler, consents, _) = Build([]);

        await handler.HandleAsync(Request(ConsentKind.Terms, ConsentKind.Conduct, ConsentKind.ContentLicence, ConsentKind.Privacy), Token);

        consents.Recorded.ShouldHaveSingleItem().Documents.ShouldBe(LegalDocuments.AllConsents);
    }

    // ---------------------------------------------------------------- the caller

    [Fact]
    public async Task AGuest_IsRefused_BeforeAnythingIsRecorded()
    {
        var (handler, consents, audit) = Build([], TestCaller.Guest);

        await Should.ThrowAsync<AccessDeniedException>(() => handler.HandleAsync(Request(ConsentKind.Terms), Token));

        consents.Recorded.ShouldBeEmpty();
        audit.Entries.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- the gate

    [Fact]
    public async Task TheGate_IsPending_WhileADocumentWaits()
    {
        var gate = new LegalAcceptanceGate(new FakeLegalConsents(AllAt("2026-11-06")));

        (await gate.IsPendingAsync(TestCaller.DefaultUserId, Token)).ShouldBeTrue();
    }

    [Fact]
    public async Task TheGate_IsNotPending_WhenEverythingIsAccepted()
    {
        var gate = new LegalAcceptanceGate(new FakeLegalConsents(AllAt(LegalDocuments.CurrentVersion)));

        (await gate.IsPendingAsync(TestCaller.DefaultUserId, Token)).ShouldBeFalse();
    }
}

/// <summary>An in-memory <see cref="IUserConsents"/>: answers the rows it was given and records every acceptance.</summary>
internal sealed class FakeLegalConsents(IEnumerable<AcceptedConsent> accepted) : IUserConsents
{
    private readonly List<AcceptedConsent> _rows = [.. accepted];

    public List<RecordedAcceptance> Recorded { get; } = [];

    public Task<IReadOnlyList<AcceptedConsent>> GetAcceptedAsync(Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AcceptedConsent>>([.. _rows]);

    public Task RecordAsync(Guid userId, IReadOnlyList<ConsentKind> documents, string version, DateTime acceptedAtUtc, CancellationToken cancellationToken)
    {
        Recorded.Add(new RecordedAcceptance(userId, [.. documents], version, acceptedAtUtc));
        return Task.CompletedTask;
    }
}

/// <summary>One call of <see cref="FakeLegalConsents.RecordAsync"/>.</summary>
internal sealed record RecordedAcceptance(Guid UserId, IReadOnlyList<ConsentKind> Documents, string Version, DateTime AcceptedAtUtc);

/// <summary>An in-memory audit writer: keeps every entry.</summary>
internal sealed class RecordingLegalAudit : IAuditLogWriter
{
    public List<AuditEntry> Entries { get; } = [];

    public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
    {
        Entries.Add(entry);
        return Task.CompletedTask;
    }
}

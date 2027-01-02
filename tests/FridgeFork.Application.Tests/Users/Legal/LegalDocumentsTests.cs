using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Users;

namespace FridgeFork.Application.Tests.Users.Legal;

/// <summary>
/// The legal change log and the pending-document rule (<see cref="LegalDocuments.PendingFor"/>): the version in force, and
/// for each document the newest change it received versus the newest version the account accepted. Pure: no database.
/// </summary>
public sealed class LegalDocumentsTests
{
    private const string Old = "2026-11-06";
    private const string PrivacyChange = "2026-11-13";
    private const string Current = LegalDocuments.CurrentVersion;

    private static readonly ConsentKind[] Everything = [ConsentKind.Terms, ConsentKind.Conduct, ConsentKind.ContentLicence, ConsentKind.Privacy];

    private static AcceptedConsent Row(ConsentKind kind, string version) => new(kind, version, DateTime.UtcNow);

    private static List<AcceptedConsent> AllAt(string version) => [.. Everything.Select(kind => Row(kind, version))];

    // ---------------------------------------------------------------- the change log

    [Fact]
    public void AllConsents_ListsTheFourDocumentsInTheSignUpOrder() =>
        LegalDocuments.AllConsents.ShouldBe(Everything);

    [Fact]
    public void TheCurrentVersion_IsTheLastEntryOfTheHistory() =>
        LegalDocuments.History[^1].Version.ShouldBe(LegalDocuments.CurrentVersion);

    [Fact]
    public void TheHistory_HasUniqueVersions_OfAtMostTwentyCharacters()
    {
        var versions = LegalDocuments.History.Select(h => h.Version).ToList();

        versions.Distinct(StringComparer.Ordinal).Count().ShouldBe(versions.Count);
        versions.ShouldAllBe(version => version.Length <= 20, "DocumentVersion is a 20-character column");
    }

    // ---------------------------------------------------------------- PendingFor

    [Fact]
    public void NoRows_MeansEveryDocumentIsPending()
    {
        LegalDocuments.PendingFor(null).ShouldBe(Everything);
        LegalDocuments.PendingFor([]).ShouldBe(Everything);
    }

    [Fact]
    public void EverythingAtTheCurrentVersion_MeansNothingIsPending() =>
        LegalDocuments.PendingFor(AllAt(Current)).ShouldBeEmpty();

    [Fact]
    public void EverythingAtThePrivacyChange_MeansTermsAndPrivacyArePending()
    {
        // Terms (2026-11-13.2, 2026-11-19) and Privacy (2026-11-19, 2026-11-26) changed since; Conduct and Content licence did not.
        LegalDocuments.PendingFor(AllAt(PrivacyChange)).ShouldBe([ConsentKind.Terms, ConsentKind.Privacy]);
    }

    [Fact]
    public void TheCurrentVersion_IsTheDocumentedOne_AndChangedPrivacyOnly()
    {
        LegalDocuments.CurrentVersion.ShouldBe("2027-01-02");
        LegalDocuments.History[^1].Documents.ShouldBe([ConsentKind.Privacy]);
    }

    [Fact]
    public void EverythingAtTheBusinessPlansVersion_MeansOnlyPrivacyIsPending()
    {
        LegalDocuments.PendingFor(AllAt("2026-12-13")).ShouldBe([ConsentKind.Privacy]);
    }

    [Fact]
    public void EverythingAtTheCompanyAccountsVersion_TermsAndPrivacyArePending()
    {
        LegalDocuments.PendingFor(AllAt("2026-11-19")).ShouldBe([ConsentKind.Terms, ConsentKind.Privacy]);
    }

    [Fact]
    public void EverythingAtThePlansVersion_MeansTermsAndPrivacyArePending()
    {
        LegalDocuments.PendingFor(AllAt("2026-11-13.2")).ShouldBe([ConsentKind.Terms, ConsentKind.Privacy]);
    }

    [Fact]
    public void EverythingAtTheFirstVersion_MeansTermsAndPrivacyArePending()
    {
        LegalDocuments.PendingFor(AllAt(Old)).ShouldBe([ConsentKind.Terms, ConsentKind.Privacy]);
    }

    [Fact]
    public void AnUnknownVersion_CountsAsAcceptingNothing()
    {
        LegalDocuments.PendingFor(AllAt("2026-10-01")).ShouldBe(Everything);
    }

    [Fact]
    public void AMixOfVersions_IsJudgedPerDocument()
    {
        // Terms accepted the current text; the other three only the first version, so only Privacy changed since.
        var accepted = new List<AcceptedConsent>
        {
            Row(ConsentKind.Terms, Current),
            Row(ConsentKind.Conduct, Old),
            Row(ConsentKind.ContentLicence, Old),
            Row(ConsentKind.Privacy, Old),
        };

        LegalDocuments.PendingFor(accepted).ShouldBe([ConsentKind.Privacy]);
    }

    [Fact]
    public void TheNewestAcceptedVersionCounts_Whatever_TheRowOrder()
    {
        var newestFirst = new List<AcceptedConsent> { Row(ConsentKind.Terms, Current), Row(ConsentKind.Terms, Old) };
        var newestLast = new List<AcceptedConsent> { Row(ConsentKind.Terms, Old), Row(ConsentKind.Terms, Current) };

        LegalDocuments.PendingFor(newestFirst).ShouldNotContain(ConsentKind.Terms);
        LegalDocuments.PendingFor(newestLast).ShouldNotContain(ConsentKind.Terms);
    }

    [Fact]
    public void AnUnknownVersionNextToTheCurrentOne_DoesNotHideTheCurrentAcceptance()
    {
        var accepted = new List<AcceptedConsent> { Row(ConsentKind.Terms, "2026-10-01"), Row(ConsentKind.Terms, Current) };

        LegalDocuments.PendingFor(accepted).ShouldNotContain(ConsentKind.Terms);
    }

    [Fact]
    public void ThePendingDocuments_FollowTheAllConsentsOrder_WhateverTheRowOrder()
    {
        // Every document has a row at the first version (rows reversed): only Terms and Privacy changed since.
        var reversed = AllAt(Old).AsEnumerable().Reverse().ToList();

        LegalDocuments.PendingFor(reversed).ShouldBe([ConsentKind.Terms, ConsentKind.Privacy]);
    }

    // ---------------------------------------------------------------- PendingLegalFor

    [Fact]
    public void PendingLegalFor_IsNull_WhenNothingIsPending()
    {
        LegalDocuments.PendingLegalFor(AllAt(Current)).ShouldBeNull();
    }

    [Fact]
    public void PendingLegalFor_NamesTheCurrentVersionAndTheWaitingDocuments()
    {
        var pending = LegalDocuments.PendingLegalFor(AllAt(Old));

        pending.ShouldNotBeNull();
        pending.Version.ShouldBe(LegalDocuments.CurrentVersion);
        pending.Documents.ShouldBe([ConsentKind.Terms, ConsentKind.Privacy]);
    }

    [Fact]
    public void PendingLegalFor_ForAnAccountWithNoRows_ListsAllFour()
    {
        var pending = LegalDocuments.PendingLegalFor(null);

        pending.ShouldNotBeNull();
        pending.Documents.ShouldBe(Everything);
    }
}

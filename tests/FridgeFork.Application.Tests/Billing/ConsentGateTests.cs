using FridgeFork.Application.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Billing;

/// <summary>The compensation rule gates: any one failing gate means no deduction (full refund).</summary>
public sealed class ConsentGateTests
{
    private static WithdrawalGates AllTrue() => new(true, true, true, true, true, true, true, true);

    [Fact]
    public void WhenEveryGateHolds_TheDeductionMayBeUsed() => AllTrue().AllPass.ShouldBeTrue();

    [Theory]
    [InlineData("OptionEnabled")]
    [InlineData("ConsentFound")]
    [InlineData("ConsentTicked")]
    [InlineData("ConsentBeforeServiceStart")]
    [InlineData("NotPreTicked")]
    [InlineData("WordingApproved")]
    [InlineData("ConfirmationSent")]
    [InlineData("ServiceStarted")]
    public void AnySingleFailingGate_BlocksTheDeduction(string failing)
    {
        var g = AllTrue();
        var gates = failing switch
        {
            "OptionEnabled" => g with { OptionEnabled = false },
            "ConsentFound" => g with { ConsentFound = false },
            "ConsentTicked" => g with { ConsentTicked = false },
            "ConsentBeforeServiceStart" => g with { ConsentBeforeServiceStart = false },
            "NotPreTicked" => g with { NotPreTicked = false },
            "WordingApproved" => g with { WordingApproved = false },
            "ConfirmationSent" => g with { ConfirmationSent = false },
            _ => g with { ServiceStarted = false },
        };

        gates.AllPass.ShouldBeFalse();
    }

    [Fact]
    public void CompensationMayApply_NeedsTheOption_ANotPreTickedBox_AndAnApprovedWording()
    {
        string[] approved = [ConsentWording.CurrentVersion];
        ConsentWording.CompensationMayApply(new WithdrawalOptions { ProportionateCompensationEnabled = true, StartNowDefaultTicked = false, ApprovedConsentWordingVersions = approved }).ShouldBeTrue();
        ConsentWording.CompensationMayApply(new WithdrawalOptions { ProportionateCompensationEnabled = false, StartNowDefaultTicked = false, ApprovedConsentWordingVersions = approved }).ShouldBeFalse("option off");
        ConsentWording.CompensationMayApply(new WithdrawalOptions { ProportionateCompensationEnabled = true, StartNowDefaultTicked = true, ApprovedConsentWordingVersions = approved }).ShouldBeFalse("pre-ticked");
        ConsentWording.CompensationMayApply(new WithdrawalOptions { ProportionateCompensationEnabled = true, StartNowDefaultTicked = false, ApprovedConsentWordingVersions = ["old"] }).ShouldBeFalse("unapproved wording");
        ConsentWording.CompensationMayApply(new WithdrawalOptions()).ShouldBeFalse("the defaults");
    }

    [Fact]
    public void TheBoxText_HasTheCompensationSentenceOnlyWhenItMayApply()
    {
        foreach (var language in Enum.GetValues<Language>())
        {
            var without = ConsentWording.Text(language, false);
            var with = ConsentWording.Text(language, true);
            with.ShouldStartWith(without);
            with.Length.ShouldBeGreaterThan(without.Length);
        }
    }

    [Fact]
    public void TheWordingHash_Is64LowerHexChars_AndChangesWithTheText()
    {
        var a = ConsentWording.Hash("a");
        a.Length.ShouldBe(64);
        a.ShouldBe(a.ToLowerInvariant());
        ConsentWording.Hash("b").ShouldNotBe(a);
        ConsentWording.Hash("a").ShouldBe(a);
    }

    [Fact]
    public void TheRenewalLinkWording_IsNotTheCurrentBoxWording() =>
        ConsentWording.RenewalLinkVersion.ShouldNotBe(ConsentWording.CurrentVersion);
}

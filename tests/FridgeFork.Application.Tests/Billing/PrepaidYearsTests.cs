using FridgeFork.Application.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Billing;

/// <summary><see cref="PrepaidYears"/>: what a prepaid year is by the clock, before the hourly job records it.</summary>
public sealed class PrepaidYearsTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);

    private static Subscription Year(
        SubscriptionStatus status = SubscriptionStatus.PendingStart, int startsInMinutes = -1, BillingTier tier = BillingTier.Pro) => new()
    {
        Id = Guid.NewGuid(),
        UserId = Guid.NewGuid(),
        Status = status,
        RenewalMode = RenewalMode.Prepaid,
        Tier = tier,
        ContractConcludedAt = Now.AddMonths(-1),
        ServiceStartsAt = Now.AddMinutes(startsInMinutes),
    };

    private static SubscriptionPayment Paid(Subscription s, decimal refunded = 0m) => new()
    {
        Id = Guid.NewGuid(),
        SubscriptionId = s.Id,
        IsInitial = true,
        PeriodStart = s.ServiceStartsAt!.Value,
        PeriodEnd = s.ServiceStartsAt!.Value.AddYears(1),
        AmountGross = 100m,
        RefundedAmount = refunded,
    };

    [Theory]
    [InlineData(-1, 0, true)]
    [InlineData(0, 0, true)]     // exactly the start
    [InlineData(1, 0, false)]    // not yet
    [InlineData(-1, 40, true)]   // a partial refund
    [InlineData(-1, 100, false)] // refunded in full
    public void HasStarted_ByTheClockAndTheMoney(int startsInMinutes, int refunded, bool expected)
    {
        var year = Year(startsInMinutes: startsInMinutes);

        PrepaidYears.HasStarted(year, Paid(year, refunded), Now).ShouldBe(expected);
    }

    [Theory]
    [InlineData(SubscriptionStatus.Withdrawn)]
    [InlineData(SubscriptionStatus.Ended)]
    [InlineData(SubscriptionStatus.Active)]
    [InlineData(SubscriptionStatus.Trialing)]
    public void HasStarted_OnlyFromPendingStart(SubscriptionStatus status)
    {
        var year = Year(status);

        PrepaidYears.HasStarted(year, Paid(year), Now).ShouldBeFalse();
    }

    [Fact]
    public void HasStarted_NeverUnpaid_ForAnOrganization_ForAutoRenew_OrWhenTheYearIsOver()
    {
        var unpaid = Year();
        var company = Year();
        company.OrganizationId = Guid.NewGuid();
        var renewing = Year();
        renewing.RenewalMode = RenewalMode.AutoRenew;
        var old = Year(startsInMinutes: -60 * 24 * 400);

        PrepaidYears.HasStarted(unpaid, null, Now).ShouldBeFalse();
        PrepaidYears.HasStarted(company, Paid(company), Now).ShouldBeFalse();
        PrepaidYears.HasStarted(renewing, Paid(renewing), Now).ShouldBeFalse();
        PrepaidYears.HasStarted(old, Paid(old), Now).ShouldBeFalse();
    }

    [Fact]
    public void StateOf_AStartedYear_IsActiveWithThePaidPeriod()
    {
        var year = Year();
        var payment = Paid(year);

        PrepaidYears.StateOf(year, payment, Now)
            .ShouldBe(new SubscriptionState(SubscriptionStatus.Active, year.ServiceStartsAt, payment.PeriodStart, payment.PeriodEnd));
    }

    [Fact]
    public void StateOf_AnOverOrRefundedYear_IsEnded()
    {
        var over = Year(SubscriptionStatus.Active);
        over.CurrentPeriodEnd = Now;
        var refunded = Year();

        PrepaidYears.IsOver(over, Now).ShouldBeTrue();
        PrepaidYears.StateOf(over, null, Now).Status.ShouldBe(SubscriptionStatus.Ended);
        PrepaidYears.StateOf(refunded, Paid(refunded, 100m), Now).Status.ShouldBe(SubscriptionStatus.Ended);
    }

    [Fact]
    public void StartedPlan_TakesTheYearThatStartedLast()
    {
        var earlier = Year(startsInMinutes: -100, tier: BillingTier.Premium);
        var later = Year(startsInMinutes: -1, tier: BillingTier.Pro);

        var plan = PrepaidYears.StartedPlan([(earlier, Paid(earlier)), (later, Paid(later))], Now);

        plan.ShouldBe(new PrepaidPlan(RoleLevel.Pro, later.ServiceStartsAt!.Value.AddYears(1)));
        PrepaidYears.StartedPlan([(Year(startsInMinutes: 5), null)], Now).ShouldBeNull();
    }
}

using FridgeFork.Application.Billing;
using FridgeFork.Application.Common;
using FridgeFork.Domain.Billing;

namespace FridgeFork.Application.Tests.Billing;

/// <summary>
/// A free trial's status by the clock (<see cref="PrepaidYears.StateOf"/>), whatever the row still says, and the base URL of
/// the e-mail links that open the API.
/// </summary>
public sealed class TrialStateAndApiUrlTests
{
    private static readonly DateTime Now = new(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);

    private static Subscription Trial(RenewalMode mode, int endsInDays) => new()
    {
        Id = Guid.NewGuid(),
        UserId = Guid.NewGuid(),
        Status = SubscriptionStatus.Trialing,
        RenewalMode = mode,
        ContractConcludedAt = Now.AddDays(endsInDays - 7),
        TrialEndsAt = Now.AddDays(endsInDays),
        CurrentPeriodEnd = Now.AddDays(endsInDays),
    };

    private static SubscriptionPayment YearAfter(Subscription s) => new()
    {
        Id = Guid.NewGuid(),
        SubscriptionId = s.Id,
        IsInitial = true,
        AmountGross = 49.99m,
        PeriodStart = s.TrialEndsAt!.Value,
        PeriodEnd = s.TrialEndsAt!.Value.AddYears(1),
    };

    [Theory]
    [InlineData(RenewalMode.AutoRenew, 1, false, SubscriptionStatus.Trialing)]
    [InlineData(RenewalMode.AutoRenew, -1, false, SubscriptionStatus.Active)] // no invoice reported yet
    [InlineData(RenewalMode.Prepaid, 1, false, SubscriptionStatus.Trialing)]
    [InlineData(RenewalMode.Prepaid, -1, false, SubscriptionStatus.Ended)]    // not paid
    [InlineData(RenewalMode.Prepaid, -1, true, SubscriptionStatus.Active)]    // paid, the row not saved yet
    public void AfterItsEnd_ATrialIsNeverTrialing(RenewalMode mode, int endsInDays, bool paid, SubscriptionStatus expected)
    {
        var trial = Trial(mode, endsInDays);

        var state = PrepaidYears.StateOf(trial, paid ? YearAfter(trial) : null, Now);

        state.Status.ShouldBe(expected);
        trial.Status.ShouldBe(SubscriptionStatus.Trialing, "the stored row is not touched");
    }

    [Theory]
    [InlineData("https://api.example.test/", "https://web.example.test", "https://api.example.test")]
    [InlineData(null, "https://web.example.test/", "https://web.example.test")]
    [InlineData("  ", "https://web.example.test", "https://web.example.test")]
    [InlineData(null, null, null)]
    public void TheApiBaseUrl_IsTheApis_ElseTheWebs(string? api, string? web, string? expected) =>
        new AppOptions { PublicApiBaseUrl = api, PublicWebBaseUrl = web }.NormalizedApiBaseUrl().ShouldBe(expected);

    [Theory]
    [InlineData("api.example.test")]
    [InlineData("ftp://api.example.test")]
    [InlineData("https://api.example.test/?a=1")]
    [InlineData("https://user@api.example.test")]
    [InlineData("https://api.example.test/#x")]
    public void AnInvalidApiBaseUrl_IsRefused(string url) => AppOptions.IsValidBaseUrl(url).ShouldBeFalse();
}

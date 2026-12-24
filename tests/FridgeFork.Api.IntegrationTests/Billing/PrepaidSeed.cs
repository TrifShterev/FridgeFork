using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Domain.Billing;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>Writes a prepaid year straight into the database, at any point of its life.</summary>
internal static class PrepaidSeed
{
    /// <summary>A prepaid year starting at <paramref name="startUtc"/>; with its payment unless <paramref name="paid"/> is false.</summary>
    public static async Task<Guid> AddYearAsync(
        SqlServerFixture database,
        Guid userId,
        BillingTier tier,
        SubscriptionStatus status,
        DateTime startUtc,
        bool paid = true,
        decimal refunded = 0m,
        Guid? organizationId = null)
    {
        var token = TestContext.Current.CancellationToken;
        var started = status != SubscriptionStatus.PendingStart;
        var subscription = new Subscription
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Provider = PaymentProvider.Fake,
            ProviderCheckoutId = "cs_seed_" + Guid.NewGuid().ToString("N"),
            RenewalMode = RenewalMode.Prepaid,
            PaymentMethodType = PaymentMethodType.Card,
            Tier = tier,
            Period = BillingPeriod.Yearly,
            Status = status,
            ContractConcludedAt = startUtc.AddDays(-20),
            ServiceStartsAt = startUtc,
            ServiceStartedAt = started ? startUtc : null,
            CurrentPeriodStart = started ? startUtc : null,
            CurrentPeriodEnd = started ? startUtc.AddYears(1) : null,
            OrganizationId = organizationId,
        };
        await using var db = database.CreateDbContext();
        db.Subscriptions.Add(subscription);
        if (paid)
        {
            db.SubscriptionPayments.Add(new SubscriptionPayment
            {
                Id = Guid.NewGuid(),
                SubscriptionId = subscription.Id,
                ProviderPaymentRef = "pi_seed_" + Guid.NewGuid().ToString("N"),
                PeriodStart = startUtc,
                PeriodEnd = startUtc.AddYears(1),
                PaidAt = startUtc.AddDays(-20),
                AmountNet = 80m,
                Vat = 20m,
                AmountGross = 100m,
                RefundedAmount = refunded,
                IsInitial = true,
            });
        }

        await db.SaveChangesAsync(token);
        return subscription.Id;
    }
}

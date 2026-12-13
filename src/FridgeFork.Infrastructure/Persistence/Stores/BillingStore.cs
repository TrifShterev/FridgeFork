using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// <see cref="IBillingStore"/> on EF Core. Reads are no-tracking; every write commits on its own and leaves nothing tracked,
/// so detached copies can travel through the handlers and come back to <c>Update*Async</c>.
/// </summary>
public sealed class BillingStore(FridgeForkDbContext db) : IBillingStore
{
    private static readonly SubscriptionStatus[] CurrentStatuses =
        [SubscriptionStatus.PendingStart, SubscriptionStatus.Trialing, SubscriptionStatus.Active, SubscriptionStatus.CancelAtPeriodEnd];

    // ------------------------------------------------------------------ Subscriptions

    public Task<Subscription?> GetSubscriptionAsync(Guid subscriptionId, CancellationToken cancellationToken) =>
        db.Subscriptions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == subscriptionId, cancellationToken);

    public Task<Subscription?> FindCurrentSubscriptionAsync(Guid userId, CancellationToken cancellationToken) =>
        db.Subscriptions.AsNoTracking()
            .Where(s => s.UserId == userId && CurrentStatuses.Contains(s.Status))
            .OrderByDescending(s => s.ContractConcludedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<Subscription>> ListSubscriptionsAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.Subscriptions.AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderByDescending(s => s.ContractConcludedAt)
            .ToListAsync(cancellationToken);

    public Task<Subscription?> FindByProviderSubscriptionIdAsync(PaymentProvider provider, string providerSubscriptionId, CancellationToken cancellationToken) =>
        db.Subscriptions.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Provider == provider && s.ProviderSubscriptionId == providerSubscriptionId, cancellationToken);

    public Task<Subscription?> FindByProviderCheckoutIdAsync(PaymentProvider provider, string providerCheckoutId, CancellationToken cancellationToken) =>
        db.Subscriptions.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Provider == provider && s.ProviderCheckoutId == providerCheckoutId, cancellationToken);

    public Task<string?> FindProviderCustomerIdAsync(Guid userId, PaymentProvider provider, CancellationToken cancellationToken) =>
        db.Subscriptions.AsNoTracking()
            .Where(s => s.UserId == userId && s.Provider == provider && s.ProviderCustomerId != null)
            .OrderByDescending(s => s.ContractConcludedAt)
            .Select(s => s.ProviderCustomerId)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<AddedRow<Subscription>> AddSubscriptionIfNewAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        if (subscription.ProviderCheckoutId is { } checkoutId)
        {
            var existing = await FindByProviderCheckoutIdAsync(subscription.Provider, checkoutId, cancellationToken);
            if (existing is not null)
            {
                return new AddedRow<Subscription>(existing, false);
            }
        }

        else if (subscription.ProviderSubscriptionId is { } providerSubId)
        {
            // Organization rows have no checkout id: deduplicate by the provider subscription id.
            var existing = await FindByProviderSubscriptionIdAsync(subscription.Provider, providerSubId, cancellationToken);
            if (existing is not null)
            {
                return new AddedRow<Subscription>(existing, false);
            }
        }

        db.Subscriptions.Add(subscription);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            db.Entry(subscription).State = EntityState.Detached;
            return new AddedRow<Subscription>(subscription, true);
        }
        catch (DbUpdateException ex) when (IsUnique(ex) && (subscription.ProviderCheckoutId is not null || subscription.ProviderSubscriptionId is not null))
        {
            // Lost the race on the unique key: return the winner's row.
            db.Entry(subscription).State = EntityState.Detached;
            var winner = subscription.ProviderCheckoutId is not null
                ? await FindByProviderCheckoutIdAsync(subscription.Provider, subscription.ProviderCheckoutId, cancellationToken)
                : await FindByProviderSubscriptionIdAsync(subscription.Provider, subscription.ProviderSubscriptionId!, cancellationToken);
            if (winner is null) { throw; }
            return new AddedRow<Subscription>(winner, false);
        }
    }

    public Task UpdateSubscriptionAsync(Subscription subscription, CancellationToken cancellationToken) =>
        UpdateAsync(db.Subscriptions, subscription, "Subscription", cancellationToken);

    public async Task<IReadOnlyList<Subscription>> ListPrepaidDueToStartAsync(DateTime nowUtc, int max, CancellationToken cancellationToken) =>
        await db.Subscriptions.AsNoTracking()
            .Where(s => s.Status == SubscriptionStatus.PendingStart
                && s.RenewalMode == RenewalMode.Prepaid
                && s.ServiceStartsAt != null && s.ServiceStartsAt <= nowUtc
                && db.SubscriptionPayments.Any(p => p.SubscriptionId == s.Id))
            .OrderBy(s => s.ServiceStartsAt)
            .Take(max)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Subscription>> ListPrepaidEndingAsync(DateTime fromUtc, DateTime toUtc, int max, CancellationToken cancellationToken) =>
        await db.Subscriptions.AsNoTracking()
            .Where(s => s.Status == SubscriptionStatus.Active
                && s.RenewalMode == RenewalMode.Prepaid
                && s.CurrentPeriodEnd != null && s.CurrentPeriodEnd >= fromUtc && s.CurrentPeriodEnd < toUtc)
            .OrderBy(s => s.CurrentPeriodEnd)
            .Take(max)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Subscription>> ListOrganizationSubscriptionsAsync(Guid organizationId, CancellationToken cancellationToken) =>
        await db.Subscriptions.AsNoTracking()
            .Where(s => s.OrganizationId == organizationId)
            .OrderByDescending(s => s.ContractConcludedAt)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Subscription>> ListPrepaidTrialsAsync(DateTime fromUtc, DateTime toUtc, int max, CancellationToken cancellationToken) =>
        await db.Subscriptions.AsNoTracking()
            .Where(s => s.Status == SubscriptionStatus.Trialing
                && s.RenewalMode == RenewalMode.Prepaid
                && s.TrialEndsAt != null && s.TrialEndsAt >= fromUtc && s.TrialEndsAt < toUtc)
            .OrderBy(s => s.TrialEndsAt)
            .Take(max)
            .ToListAsync(cancellationToken);

    // ------------------------------------------------------------------ Payments

    public async Task<AddedRow<SubscriptionPayment>> AddPaymentIfNewAsync(SubscriptionPayment payment, CancellationToken cancellationToken)
    {
        if (payment.ProviderInvoiceId is { } invoiceId)
        {
            var existing = await FindPaymentByProviderInvoiceIdAsync(invoiceId, cancellationToken);
            if (existing is not null)
            {
                return new AddedRow<SubscriptionPayment>(existing, false);
            }
        }

        db.SubscriptionPayments.Add(payment);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            db.Entry(payment).State = EntityState.Detached;
            return new AddedRow<SubscriptionPayment>(payment, true);
        }
        catch (DbUpdateException ex) when (IsUnique(ex) && payment.ProviderInvoiceId is not null)
        {
            db.Entry(payment).State = EntityState.Detached;
            var winner = await FindPaymentByProviderInvoiceIdAsync(payment.ProviderInvoiceId!, cancellationToken);
            if (winner is null) { throw; }
            return new AddedRow<SubscriptionPayment>(winner, false);
        }
    }

    public Task<SubscriptionPayment?> GetPaymentAsync(Guid paymentId, CancellationToken cancellationToken) =>
        db.SubscriptionPayments.AsNoTracking().FirstOrDefaultAsync(p => p.Id == paymentId, cancellationToken);

    public Task<SubscriptionPayment?> FindPaymentByProviderInvoiceIdAsync(string providerInvoiceId, CancellationToken cancellationToken) =>
        db.SubscriptionPayments.AsNoTracking().FirstOrDefaultAsync(p => p.ProviderInvoiceId == providerInvoiceId, cancellationToken);

    public Task<SubscriptionPayment?> FindPaymentByProviderRefAsync(string providerPaymentRef, CancellationToken cancellationToken) =>
        db.SubscriptionPayments.AsNoTracking()
            .Where(p => p.ProviderPaymentRef == providerPaymentRef)
            .OrderByDescending(p => p.PaidAt)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<SubscriptionPayment>> ListPaymentsAsync(Guid subscriptionId, CancellationToken cancellationToken) =>
        await db.SubscriptionPayments.AsNoTracking()
            .Where(p => p.SubscriptionId == subscriptionId)
            .OrderByDescending(p => p.PaidAt)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<SubscriptionPayment>> ListPaymentsForUserAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.SubscriptionPayments.AsNoTracking()
            .Where(p => db.Subscriptions.Any(s => s.Id == p.SubscriptionId && s.UserId == userId))
            .OrderByDescending(p => p.PaidAt)
            .ToListAsync(cancellationToken);

    public Task<SubscriptionPayment?> FindInitialPaymentAsync(Guid subscriptionId, CancellationToken cancellationToken) =>
        db.SubscriptionPayments.AsNoTracking()
            .Where(p => p.SubscriptionId == subscriptionId && p.IsInitial)
            .OrderBy(p => p.PaidAt)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<bool> HasPaymentsAsync(Guid subscriptionId, CancellationToken cancellationToken) =>
        db.SubscriptionPayments.AsNoTracking().AnyAsync(p => p.SubscriptionId == subscriptionId, cancellationToken);

    // ------------------------------------------------------------------ Consents

    public async Task AddConsentAsync(ImmediateStartConsent consent, CancellationToken cancellationToken)
    {
        db.ImmediateStartConsents.Add(consent);
        await db.SaveChangesAsync(cancellationToken);
        db.Entry(consent).State = EntityState.Detached;
    }

    public Task<ImmediateStartConsent?> GetConsentAsync(Guid consentId, CancellationToken cancellationToken) =>
        db.ImmediateStartConsents.AsNoTracking().FirstOrDefaultAsync(c => c.Id == consentId, cancellationToken);

    public Task<ImmediateStartConsent?> FindConsentByCheckoutIdAsync(string checkoutId, CancellationToken cancellationToken) =>
        db.ImmediateStartConsents.AsNoTracking()
            .Where(c => c.CheckoutId == checkoutId)
            .OrderByDescending(c => c.ConsentedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<ImmediateStartConsent?> FindConsentForSubscriptionAsync(Guid subscriptionId, CancellationToken cancellationToken) =>
        db.ImmediateStartConsents.AsNoTracking()
            .Where(c => c.SubscriptionId == subscriptionId)
            .OrderByDescending(c => c.ConsentedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task SetConsentCheckoutIdAsync(Guid consentId, string checkoutId, CancellationToken cancellationToken) =>
        await db.ImmediateStartConsents
            .Where(c => c.Id == consentId && c.CheckoutId == null)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.CheckoutId, checkoutId), cancellationToken);

    public async Task LinkConsentAsync(Guid consentId, Guid subscriptionId, CancellationToken cancellationToken) =>
        await db.ImmediateStartConsents
            .Where(c => c.Id == consentId)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.SubscriptionId, (Guid?)subscriptionId), cancellationToken);

    public async Task MarkConfirmationSentAsync(Guid consentId, DateTime sentAtUtc, CancellationToken cancellationToken) =>
        await db.ImmediateStartConsents
            .Where(c => c.Id == consentId && c.ConfirmationSentAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.ConfirmationSentAt, (DateTime?)sentAtUtc), cancellationToken);

    // ------------------------------------------------------------------ Withdrawals

    public async Task AddWithdrawalAsync(WithdrawalRequest withdrawal, CancellationToken cancellationToken)
    {
        db.WithdrawalRequests.Add(withdrawal);
        await db.SaveChangesAsync(cancellationToken);
        db.Entry(withdrawal).State = EntityState.Detached;
    }

    public Task UpdateWithdrawalAsync(WithdrawalRequest withdrawal, CancellationToken cancellationToken) =>
        UpdateAsync(db.WithdrawalRequests, withdrawal, "WithdrawalRequest", cancellationToken);

    public Task<WithdrawalRequest?> GetWithdrawalAsync(Guid withdrawalId, CancellationToken cancellationToken) =>
        db.WithdrawalRequests.AsNoTracking().FirstOrDefaultAsync(w => w.Id == withdrawalId, cancellationToken);

    public async Task<IReadOnlyList<WithdrawalRequest>> ListWithdrawalsForSubscriptionAsync(Guid subscriptionId, CancellationToken cancellationToken) =>
        await db.WithdrawalRequests.AsNoTracking()
            .Where(w => w.SubscriptionId == subscriptionId)
            .OrderByDescending(w => w.ReceivedAt)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<WithdrawalRequest>> ListWithdrawalsForUserAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.WithdrawalRequests.AsNoTracking()
            .Where(w => w.UserId == userId)
            .OrderByDescending(w => w.ReceivedAt)
            .ToListAsync(cancellationToken);

    public async Task<WithdrawalQueuePage> ListWithdrawalQueueAsync(WithdrawalQueueQuery query, CancellationToken cancellationToken)
    {
        var q = db.WithdrawalRequests.AsNoTracking()
            .Where(w => w.Status == WithdrawalStatus.Unmatched || w.Status == WithdrawalStatus.Received);
        if (query.OverdueOnly)
        {
            var now = query.NowUtc;
            q = q.Where(w => w.RefundDueBy != null && w.RefundDueBy < now);
        }

        var total = await q.CountAsync(cancellationToken);
        var page = Math.Max(1, query.Page);
        var size = Math.Clamp(query.PageSize, 1, 100);
        var items = await q
            .OrderBy(w => w.ReceivedAt).ThenBy(w => w.Id)
            .Skip((page - 1) * size)
            .Take(size)
            .ToListAsync(cancellationToken);
        return new WithdrawalQueuePage(items, total);
    }

    // ------------------------------------------------------------------ Refunds

    public Task<RefundReservation> ReserveRefundAsync(Refund refund, CancellationToken cancellationToken) =>
        InTransactionAsync(async () =>
        {
            var payment = await LockPaymentAsync(refund.PaymentId, cancellationToken);
            if (payment is null)
            {
                return new RefundReservation(RefundReservationOutcome.PaymentNotFound, null, 0m);
            }

            var remaining = payment.AmountGross - payment.RefundedAmount;
            if (refund.Amount <= 0m || refund.Amount > remaining)
            {
                return new RefundReservation(RefundReservationOutcome.ExceedsRemaining, null, remaining);
            }

            payment.RefundedAmount += refund.Amount;
            db.Refunds.Add(refund);
            await db.SaveChangesAsync(cancellationToken);
            db.Entry(refund).State = EntityState.Detached;
            return new RefundReservation(RefundReservationOutcome.Reserved, refund, remaining - refund.Amount);
        }, cancellationToken);

    public Task<Refund?> SetRefundStatusAsync(Guid refundId, RefundStatus status, string? providerRefundId, DateTime? completedAtUtc, CancellationToken cancellationToken) =>
        InTransactionAsync<Refund?>(async () =>
        {
            var refund = await db.Refunds.FirstOrDefaultAsync(r => r.Id == refundId, cancellationToken);
            if (refund is null)
            {
                return null;
            }

            var old = refund.Status;
            if (providerRefundId is not null && refund.ProviderRefundId is null)
            {
                refund.ProviderRefundId = providerRefundId;
            }

            if (old != status)
            {
                if (status != RefundStatus.Failed && old != RefundStatus.Failed)
                {
                    // reservation unchanged
                }
                else
                {
                    var payment = await LockPaymentAsync(refund.PaymentId, cancellationToken);
                    if (payment is not null)
                    {
                        payment.RefundedAmount = status == RefundStatus.Failed
                            ? Math.Max(0m, payment.RefundedAmount - refund.Amount)
                            : payment.RefundedAmount + refund.Amount;
                    }
                }

                refund.Status = status;
                refund.CompletedAt = status == RefundStatus.Pending ? null : completedAtUtc ?? refund.CompletedAt;
            }

            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Entries().Where(e => e.Entity is Refund or SubscriptionPayment).ToList()
                .ForEach(e => e.State = EntityState.Detached);
            return refund;
        }, cancellationToken);

    public Task<Refund> AddExternalRefundAsync(Refund refund, CancellationToken cancellationToken) =>
        InTransactionAsync(async () =>
        {
            if (refund.ProviderRefundId is { } providerId)
            {
                var existing = await db.Refunds.AsNoTracking().FirstOrDefaultAsync(r => r.ProviderRefundId == providerId, cancellationToken);
                if (existing is not null)
                {
                    return existing;
                }
            }

            if (refund.Status != RefundStatus.Failed)
            {
                var payment = await LockPaymentAsync(refund.PaymentId, cancellationToken)
                    ?? throw new EntityNotFoundException("SubscriptionPayment", refund.PaymentId.ToString());
                payment.RefundedAmount += refund.Amount;
            }

            db.Refunds.Add(refund);
            await db.SaveChangesAsync(cancellationToken);
            db.Entry(refund).State = EntityState.Detached;
            foreach (var e in db.ChangeTracker.Entries<SubscriptionPayment>().ToList())
            {
                e.State = EntityState.Detached;
            }

            return refund;
        }, cancellationToken);

    public Task<Refund?> GetRefundAsync(Guid refundId, CancellationToken cancellationToken) =>
        db.Refunds.AsNoTracking().FirstOrDefaultAsync(r => r.Id == refundId, cancellationToken);

    public Task<Refund?> FindRefundByProviderIdAsync(string providerRefundId, CancellationToken cancellationToken) =>
        db.Refunds.AsNoTracking().FirstOrDefaultAsync(r => r.ProviderRefundId == providerRefundId, cancellationToken);

    public async Task<IReadOnlyList<Refund>> ListRefundsForPaymentAsync(Guid paymentId, CancellationToken cancellationToken) =>
        await db.Refunds.AsNoTracking()
            .Where(r => r.PaymentId == paymentId)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Refund>> ListRefundsForUserAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.Refunds.AsNoTracking()
            .Where(r => db.SubscriptionPayments.Any(p => p.Id == r.PaymentId
                && db.Subscriptions.Any(s => s.Id == p.SubscriptionId && s.UserId == userId)))
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(cancellationToken);

    // ------------------------------------------------------------------ Webhook idempotency

    public async Task<WebhookEventClaim> ClaimWebhookEventAsync(PaymentWebhookEvent webhookEvent, CancellationToken cancellationToken)
    {
        var id = webhookEvent.ProviderEventId;
        var existing = await db.PaymentWebhookEvents.AsNoTracking()
            .Where(e => e.ProviderEventId == id)
            .Select(e => new { e.ProcessedAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (existing is not null)
        {
            return existing.ProcessedAt is null ? WebhookEventClaim.Retry : WebhookEventClaim.AlreadyProcessed;
        }

        db.PaymentWebhookEvents.Add(webhookEvent);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            db.Entry(webhookEvent).State = EntityState.Detached;
            return WebhookEventClaim.New;
        }
        catch (DbUpdateException ex) when (IsUnique(ex))
        {
            db.Entry(webhookEvent).State = EntityState.Detached;
            return WebhookEventClaim.Retry;
        }
    }

    public async Task MarkWebhookEventProcessedAsync(string providerEventId, DateTime processedAtUtc, CancellationToken cancellationToken) =>
        await db.PaymentWebhookEvents
            .Where(e => e.ProviderEventId == providerEventId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(e => e.ProcessedAt, (DateTime?)processedAtUtc)
                .SetProperty(e => e.Error, (string?)null), cancellationToken);

    public async Task MarkWebhookEventFailedAsync(string providerEventId, string error, CancellationToken cancellationToken)
    {
        var text = error.Length > 2000 ? error[..2000] : error;
        await db.PaymentWebhookEvents
            .Where(e => e.ProviderEventId == providerEventId)
            .ExecuteUpdateAsync(set => set.SetProperty(e => e.Error, text), cancellationToken);
    }

    // ------------------------------------------------------------------ Background job

    public async Task<IReadOnlyList<ImmediateStartConsent>> ListUnconfirmedConsentsAsync(DateTime consentedBeforeUtc, int max, CancellationToken cancellationToken) =>
        await db.ImmediateStartConsents.AsNoTracking()
            .Where(c => c.SubscriptionId != null && c.ConfirmationSentAt == null && c.ConsentedAt < consentedBeforeUtc)
            .OrderBy(c => c.ConsentedAt).ThenBy(c => c.Id)
            .Take(max)
            .ToListAsync(cancellationToken);

    public bool SupportsRenewalReminderClaims => true;

    public async Task<bool> TryClaimRenewalReminderAsync(Guid subscriptionId, int daysBefore, DateTime claimedAtUtc, CancellationToken cancellationToken)
    {
        var claim = new RenewalReminderClaim { SubscriptionId = subscriptionId, DaysBefore = daysBefore, ClaimedAt = claimedAtUtc };
        db.RenewalReminderClaims.Add(claim);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            db.Entry(claim).State = EntityState.Detached;
            return true;
        }
        catch (DbUpdateException ex) when (IsUnique(ex))
        {
            db.Entry(claim).State = EntityState.Detached;
            return false;
        }
    }

    // ------------------------------------------------------------------ helpers

    private static bool IsUnique(DbUpdateException ex) =>
        SqlErrors.Number(ex) is SqlErrors.UniqueIndexViolation or SqlErrors.UniqueConstraintViolation;

    /// <summary>Loads the payment (tracked) holding an update lock until the surrounding transaction ends.</summary>
    private Task<SubscriptionPayment?> LockPaymentAsync(Guid paymentId, CancellationToken cancellationToken) =>
        db.SubscriptionPayments
            .FromSql($"SELECT * FROM [SubscriptionPayments] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {paymentId}")
            .FirstOrDefaultAsync(cancellationToken);

    private async Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            // A retry starts clean: drop anything a failed attempt left tracked.
            foreach (var e in db.ChangeTracker.Entries().Where(e => e.Entity is Refund or SubscriptionPayment).ToList())
            {
                e.State = EntityState.Detached;
            }

            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var result = await work();
            await tx.CommitAsync(cancellationToken);
            foreach (var e in db.ChangeTracker.Entries().Where(e => e.Entity is Refund or SubscriptionPayment).ToList())
            {
                e.State = EntityState.Detached;
            }

            return result;
        });
    }

    private async Task UpdateAsync<T>(DbSet<T> set, T entity, string name, CancellationToken cancellationToken)
        where T : Entity
    {
        if (!await set.AsNoTracking().AnyAsync(x => x.Id == entity.Id, cancellationToken))
        {
            throw new EntityNotFoundException(name, entity.Id.ToString());
        }

        foreach (var tracked in db.ChangeTracker.Entries<T>().Where(e => e.Entity.Id == entity.Id).ToList())
        {
            tracked.State = EntityState.Detached;
        }

        set.Update(entity);
        await db.SaveChangesAsync(cancellationToken);
        db.Entry(entity).State = EntityState.Detached;
    }
}

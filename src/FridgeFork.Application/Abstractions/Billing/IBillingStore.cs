using FridgeFork.Domain.Billing;

namespace FridgeFork.Application.Abstractions.Billing;

/// <summary>
/// Subscriptions, payments, consents, withdrawals, refunds and webhook-event idempotency. Implemented by domain-data in
/// <c>Infrastructure/Persistence</c> (<c>BillingStore</c>), registered <b>scoped</b> by <c>AddPersistence()</c>.
/// <para>
/// <b>Rules for the implementation.</b>
/// <list type="bullet">
/// <item>Every write method commits on its own (one <c>SaveChanges</c>, or one transaction where it says so). Entities passed
/// in may be detached copies returned by an earlier call: <c>Update*Async</c> writes every column of the given entity by
/// its <c>Id</c> and throws <c>EntityNotFoundException</c> when the row is gone.</item>
/// <item>Reads return no-tracking copies. Lists are newest first unless noted.</item>
/// <item>All times are UTC (<see cref="DateTimeKind.Utc"/> on read).</item>
/// <item>Nothing here checks authorization: the handlers do (the user id always comes from the access token).</item>
/// <item>No cascade from users: billing rows outlive an account erase (accounting retention). The eraser anonymises
/// <see cref="ImmediateStartConsent.Ip"/> and <see cref="ImmediateStartConsent.UserAgent"/> only.</item>
/// </list>
/// </para>
/// </summary>
public interface IBillingStore
{
    // ------------------------------------------------------------------ Subscriptions

    /// <summary>A subscription by id, or null.</summary>
    Task<Subscription?> GetSubscriptionAsync(Guid subscriptionId, CancellationToken cancellationToken);

    /// <summary>
    /// The user's <b>current</b> subscription: the newest (by <see cref="Subscription.ContractConcludedAt"/>) whose status is
    /// <see cref="SubscriptionStatus.PendingStart"/>, <see cref="SubscriptionStatus.Trialing"/>,
    /// <see cref="SubscriptionStatus.Active"/> or <see cref="SubscriptionStatus.CancelAtPeriodEnd"/>; null when there is
    /// none. A Business subscription (<see cref="Subscription.OrganizationId"/> set) counts for the company admin it was
    /// bought by (its <see cref="Subscription.UserId"/>); the handlers refuse consumer actions on it (409
    /// <c>organization-subscription</c>).
    /// </summary>
    Task<Subscription?> FindCurrentSubscriptionAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Every subscription of the user (any status), newest <see cref="Subscription.ContractConcludedAt"/> first.</summary>
    Task<IReadOnlyList<Subscription>> ListSubscriptionsAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>The subscription with this provider subscription id (unique), or null.</summary>
    Task<Subscription?> FindByProviderSubscriptionIdAsync(PaymentProvider provider, string providerSubscriptionId, CancellationToken cancellationToken);

    /// <summary>The subscription created from this Checkout session, or null.</summary>
    Task<Subscription?> FindByProviderCheckoutIdAsync(PaymentProvider provider, string providerCheckoutId, CancellationToken cancellationToken);

    /// <summary>
    /// The newest non-null <see cref="Subscription.ProviderCustomerId"/> of the user at <paramref name="provider"/>, or null
    /// (reused so one account keeps one provider customer).
    /// </summary>
    Task<string?> FindProviderCustomerIdAsync(Guid userId, PaymentProvider provider, CancellationToken cancellationToken);

    /// <summary>
    /// Inserts <paramref name="subscription"/> unless a row with the same <see cref="Subscription.Provider"/> and
    /// <see cref="Subscription.ProviderCheckoutId"/> exists. Must be race-safe (two webhook deliveries at once): a unique
    /// filtered index on (Provider, ProviderCheckoutId), or a serializable / UPDLOCK+HOLDLOCK check-then-insert. Returns the
    /// stored row: the new one (with its <c>Id</c>) or the existing one; <see cref="AddedRow{T}.Added"/> tells which.
    /// </summary>
    Task<AddedRow<Subscription>> AddSubscriptionIfNewAsync(Subscription subscription, CancellationToken cancellationToken);

    /// <summary>
    /// Writes every column of the subscription (by id) except <see cref="Subscription.UserId"/> and
    /// <see cref="Subscription.OrganizationId"/> (set on insert; the holder changes only through
    /// <see cref="MoveOrganizationSubscriptionsAsync"/>). A copy without <see cref="Subscription.ProviderCustomerId"/>,
    /// <see cref="Subscription.ProviderSubscriptionId"/> or <see cref="Subscription.ProviderCheckoutId"/> never clears the
    /// stored one: an older copy cannot make the row lose its provider references.
    /// </summary>
    Task UpdateSubscriptionAsync(Subscription subscription, CancellationToken cancellationToken);

    /// <summary>
    /// Prepaid subscriptions whose deferred start has come: <see cref="SubscriptionStatus.PendingStart"/>,
    /// <see cref="Subscription.RenewalMode"/> = Prepaid, <see cref="Subscription.ServiceStartsAt"/> ≤ <paramref name="nowUtc"/>,
    /// and an initial payment recorded. Oldest first, at most <paramref name="max"/> (the billing job).
    /// </summary>
    Task<IReadOnlyList<Subscription>> ListPrepaidDueToStartAsync(DateTime nowUtc, int max, CancellationToken cancellationToken);

    /// <summary>
    /// Active prepaid subscriptions whose <see cref="Subscription.CurrentPeriodEnd"/> is in [<paramref name="fromUtc"/>,
    /// <paramref name="toUtc"/>), oldest end first, at most <paramref name="max"/> (the W2c renewal reminders).
    /// </summary>
    Task<IReadOnlyList<Subscription>> ListPrepaidEndingAsync(DateTime fromUtc, DateTime toUtc, int max, CancellationToken cancellationToken);

    // ------------------------------------------------------------------ Payments

    /// <summary>
    /// Inserts the payment unless one with the same non-null <see cref="SubscriptionPayment.ProviderInvoiceId"/> exists
    /// (unique index; race-safe). Returns the stored row and whether it was added.
    /// </summary>
    Task<AddedRow<SubscriptionPayment>> AddPaymentIfNewAsync(SubscriptionPayment payment, CancellationToken cancellationToken);

    /// <summary>A payment by id, or null.</summary>
    Task<SubscriptionPayment?> GetPaymentAsync(Guid paymentId, CancellationToken cancellationToken);

    /// <summary>The payment with this provider invoice id (prepaid: the payment intent id), or null.</summary>
    Task<SubscriptionPayment?> FindPaymentByProviderInvoiceIdAsync(string providerInvoiceId, CancellationToken cancellationToken);

    /// <summary>The newest payment with this <see cref="SubscriptionPayment.ProviderPaymentRef"/>, or null.</summary>
    Task<SubscriptionPayment?> FindPaymentByProviderRefAsync(string providerPaymentRef, CancellationToken cancellationToken);

    /// <summary>The payments of one subscription, newest <see cref="SubscriptionPayment.PaidAt"/> first.</summary>
    Task<IReadOnlyList<SubscriptionPayment>> ListPaymentsAsync(Guid subscriptionId, CancellationToken cancellationToken);

    /// <summary>The payments of every subscription of the user, newest <see cref="SubscriptionPayment.PaidAt"/> first.</summary>
    Task<IReadOnlyList<SubscriptionPayment>> ListPaymentsForUserAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>The subscription's payment with <see cref="SubscriptionPayment.IsInitial"/> set, or null (none paid yet).</summary>
    Task<SubscriptionPayment?> FindInitialPaymentAsync(Guid subscriptionId, CancellationToken cancellationToken);

    /// <summary>True when the subscription has at least one payment row.</summary>
    Task<bool> HasPaymentsAsync(Guid subscriptionId, CancellationToken cancellationToken);

    // ------------------------------------------------------------------ Consents (append-only)

    /// <summary>Inserts a consent (its <c>Id</c> is set by the caller: it travels in the checkout metadata).</summary>
    Task AddConsentAsync(ImmediateStartConsent consent, CancellationToken cancellationToken);

    /// <summary>A consent by id, or null.</summary>
    Task<ImmediateStartConsent?> GetConsentAsync(Guid consentId, CancellationToken cancellationToken);

    /// <summary>The newest consent stored for this Checkout session, or null.</summary>
    Task<ImmediateStartConsent?> FindConsentByCheckoutIdAsync(string checkoutId, CancellationToken cancellationToken);

    /// <summary>The consent linked to the subscription (<see cref="ImmediateStartConsent.SubscriptionId"/>), or null.</summary>
    Task<ImmediateStartConsent?> FindConsentForSubscriptionAsync(Guid subscriptionId, CancellationToken cancellationToken);

    /// <summary>Sets <see cref="ImmediateStartConsent.CheckoutId"/> when it is still null (the only other mutable columns are below).</summary>
    Task SetConsentCheckoutIdAsync(Guid consentId, string checkoutId, CancellationToken cancellationToken);

    /// <summary>Links the consent to its subscription (idempotent).</summary>
    Task LinkConsentAsync(Guid consentId, Guid subscriptionId, CancellationToken cancellationToken);

    /// <summary>Records that the durable confirmation was sent (keeps the first value when already set).</summary>
    Task MarkConfirmationSentAsync(Guid consentId, DateTime sentAtUtc, CancellationToken cancellationToken);

    // ------------------------------------------------------------------ Withdrawals (W2c)

    /// <summary>Inserts a withdrawal request (any channel, matched or not).</summary>
    Task AddWithdrawalAsync(WithdrawalRequest withdrawal, CancellationToken cancellationToken);

    /// <summary>Writes every column of the withdrawal request (by id).</summary>
    Task UpdateWithdrawalAsync(WithdrawalRequest withdrawal, CancellationToken cancellationToken);

    /// <summary>A withdrawal request by id, or null.</summary>
    Task<WithdrawalRequest?> GetWithdrawalAsync(Guid withdrawalId, CancellationToken cancellationToken);

    /// <summary>The withdrawal requests of one subscription, newest <see cref="WithdrawalRequest.ReceivedAt"/> first.</summary>
    Task<IReadOnlyList<WithdrawalRequest>> ListWithdrawalsForSubscriptionAsync(Guid subscriptionId, CancellationToken cancellationToken);

    /// <summary>The withdrawal requests of a user (matched to the user), newest first.</summary>
    Task<IReadOnlyList<WithdrawalRequest>> ListWithdrawalsForUserAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// The admin withdrawal queue: requests that need a person — <see cref="WithdrawalStatus.Unmatched"/>, or
    /// <see cref="WithdrawalStatus.Received"/> (refund not done) — plus, with <see cref="WithdrawalQueueQuery.OverdueOnly"/>,
    /// only those with <see cref="WithdrawalRequest.RefundDueBy"/> &lt; <see cref="WithdrawalQueueQuery.NowUtc"/>. Oldest
    /// <see cref="WithdrawalRequest.ReceivedAt"/> first, paged.
    /// </summary>
    Task<WithdrawalQueuePage> ListWithdrawalQueueAsync(WithdrawalQueueQuery query, CancellationToken cancellationToken);

    // ------------------------------------------------------------------ Refunds

    /// <summary>
    /// Reserves a refund, in <b>one transaction</b> with the payment row locked (UPDLOCK): when
    /// <c>refund.Amount</c> &gt; 0 and ≤ <c>AmountGross − RefundedAmount</c> of payment <see cref="Refund.PaymentId"/>,
    /// adds <c>refund.Amount</c> to <see cref="SubscriptionPayment.RefundedAmount"/> and inserts the refund (status as given,
    /// normally <see cref="RefundStatus.Pending"/>). Otherwise nothing is written. The caller then calls the provider with
    /// the refund id as idempotency key.
    /// </summary>
    Task<RefundReservation> ReserveRefundAsync(Refund refund, CancellationToken cancellationToken);

    /// <summary>
    /// Moves a refund to <paramref name="status"/>, in one transaction: sets <see cref="Refund.ProviderRefundId"/> when given
    /// and still null, and <see cref="Refund.CompletedAt"/> = <paramref name="completedAtUtc"/> for Succeeded / Failed. When it
    /// moves <b>to</b> <see cref="RefundStatus.Failed"/> from another status, the reservation is released
    /// (<see cref="SubscriptionPayment.RefundedAmount"/> −= amount); moving away from Failed re-adds it. Same status:
    /// no-op. Returns the refund after the change, or null when it does not exist.
    /// </summary>
    Task<Refund?> SetRefundStatusAsync(Guid refundId, RefundStatus status, string? providerRefundId, DateTime? completedAtUtc, CancellationToken cancellationToken);

    /// <summary>
    /// Records a refund made outside FridgeFork (e.g. in the provider dashboard) that a webhook reported, in one
    /// transaction: inserts it and adds its amount to the payment's <see cref="SubscriptionPayment.RefundedAmount"/> unless
    /// its status is Failed. No-op (returns the existing row) when the <see cref="Refund.ProviderRefundId"/> is known.
    /// </summary>
    Task<Refund> AddExternalRefundAsync(Refund refund, CancellationToken cancellationToken);

    /// <summary>A refund by id, or null.</summary>
    Task<Refund?> GetRefundAsync(Guid refundId, CancellationToken cancellationToken);

    /// <summary>The refund with this provider refund id (unique), or null.</summary>
    Task<Refund?> FindRefundByProviderIdAsync(string providerRefundId, CancellationToken cancellationToken);

    /// <summary>The refunds of one payment, newest first.</summary>
    Task<IReadOnlyList<Refund>> ListRefundsForPaymentAsync(Guid paymentId, CancellationToken cancellationToken);

    /// <summary>The refunds of every payment of every subscription of the user, newest first.</summary>
    Task<IReadOnlyList<Refund>> ListRefundsForUserAsync(Guid userId, CancellationToken cancellationToken);

    // ------------------------------------------------------------------ Webhook idempotency

    /// <summary>
    /// Claims a provider event for processing. Inserts the row when the <see cref="PaymentWebhookEvent.ProviderEventId"/> is
    /// new → <see cref="WebhookEventClaim.New"/>; exists with <see cref="PaymentWebhookEvent.ProcessedAt"/> set →
    /// <see cref="WebhookEventClaim.AlreadyProcessed"/>; exists unprocessed (an earlier attempt failed or is still running) →
    /// <see cref="WebhookEventClaim.Retry"/>. A unique-key race on insert counts as Retry.
    /// </summary>
    Task<WebhookEventClaim> ClaimWebhookEventAsync(PaymentWebhookEvent webhookEvent, CancellationToken cancellationToken);

    /// <summary>Sets <see cref="PaymentWebhookEvent.ProcessedAt"/> and clears <see cref="PaymentWebhookEvent.Error"/>.</summary>
    Task MarkWebhookEventProcessedAsync(string providerEventId, DateTime processedAtUtc, CancellationToken cancellationToken);

    /// <summary>Stores <paramref name="error"/> (truncated to the column, 2,000 chars) and leaves ProcessedAt null, so a retry runs again.</summary>
    Task MarkWebhookEventFailedAsync(string providerEventId, string error, CancellationToken cancellationToken);

    // ------------------------------------------------------------------ Background job (W2c; domain-data implements next)
    // These have default bodies so the solution builds before BillingStore implements them; the defaults are safe no-ops
    // (nothing re-sent, no reminder claimed twice is guaranteed only by the real implementation).

    /// <summary>
    /// Consents linked to a subscription (<see cref="ImmediateStartConsent.SubscriptionId"/> set) whose durable confirmation
    /// was never recorded (<see cref="ImmediateStartConsent.ConfirmationSentAt"/> null) and that were given before
    /// <paramref name="consentedBeforeUtc"/> (so a webhook still running is left alone). Oldest first, at most
    /// <paramref name="max"/>. <b>Default: none</b> (domain-data: implement in <c>BillingStore</c>).
    /// </summary>
    Task<IReadOnlyList<ImmediateStartConsent>> ListUnconfirmedConsentsAsync(DateTime consentedBeforeUtc, int max, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ImmediateStartConsent>>([]);

    /// <summary>
    /// Claims the renewal reminder "<paramref name="daysBefore"/> days before the end" of a prepaid subscription, once per
    /// subscription and stage, race-safe (a unique key on (SubscriptionId, DaysBefore), or a column per stage). True when
    /// this call claimed it (send the e-mail), false when it was claimed before. <b>Default: always true</b>, so without the
    /// real implementation the job's one-day window is the only guard (domain-data: implement in <c>BillingStore</c>).
    /// </summary>
    Task<bool> TryClaimRenewalReminderAsync(Guid subscriptionId, int daysBefore, DateTime claimedAtUtc, CancellationToken cancellationToken) =>
        Task.FromResult(true);

    /// <summary>
    /// True once <see cref="TryClaimRenewalReminderAsync"/> really records claims. While false (the default) the reminder
    /// job sends nothing, so a reminder can never go out twice. domain-data: return true from <c>BillingStore</c>.
    /// </summary>
    bool SupportsRenewalReminderClaims => false;

    // ------------------------------------------------------------------ Trials and Business (W3c; domain-data implements in W3d)
    // Default bodies keep the solution building before BillingStore implements them; each default is a safe "none".

    /// <summary>
    /// Every subscription of the organization (<see cref="Subscription.OrganizationId"/> = <paramref name="organizationId"/>),
    /// any status, newest <see cref="Subscription.ContractConcludedAt"/> first (uses the filtered index on OrganizationId).
    /// <b>Default: none</b> (domain-data: implement in <c>BillingStore</c>).
    /// </summary>
    Task<IReadOnlyList<Subscription>> ListOrganizationSubscriptionsAsync(Guid organizationId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Subscription>>([]);

    /// <summary>
    /// Prepaid trials (no Stripe subscription; MobilePay / bank transfer): <see cref="SubscriptionStatus.Trialing"/>,
    /// <see cref="Subscription.RenewalMode"/> = Prepaid, <see cref="Subscription.TrialEndsAt"/> in [<paramref name="fromUtc"/>,
    /// <paramref name="toUtc"/>), oldest trial end first, at most <paramref name="max"/>. Used for the payment reminders
    /// (trials still running) and for ending unpaid trials (trial end already passed). <b>Default: none</b>.
    /// </summary>
    Task<IReadOnlyList<Subscription>> ListPrepaidTrialsAsync(DateTime fromUtc, DateTime toUtc, int max, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Subscription>>([]);

    // ------------------------------------------------------------------ Deleted accounts

    /// <summary>
    /// Subscriptions that the provider can still charge although their account is deleted (the billing job stops them). All of:
    /// <list type="bullet">
    /// <item><see cref="Subscription.Provider"/> = <paramref name="provider"/>, <see cref="Subscription.RenewalMode"/> =
    /// AutoRenew, <see cref="Subscription.ProviderSubscriptionId"/> set, and <see cref="Subscription.OrganizationId"/> null (a
    /// Business subscription belongs to the company, not to the person);</item>
    /// <item>the account <see cref="Subscription.UserId"/> is soft-deleted (<c>DeletedAt</c> set) or does not exist any more
    /// (erased);</item>
    /// <item>the status is <see cref="SubscriptionStatus.PendingStart"/>, <see cref="SubscriptionStatus.Trialing"/> or
    /// <see cref="SubscriptionStatus.Active"/>, or it is <see cref="SubscriptionStatus.CancelAtPeriodEnd"/> with
    /// <see cref="Subscription.PaymentFailedAt"/> set (the provider goes on trying the open invoice).</item>
    /// </list>
    /// The next <see cref="Subscription.CurrentPeriodEnd"/> first (null: last), at most <paramref name="max"/>. Reads only.
    /// <b>Default: none</b>.
    /// </summary>
    Task<IReadOnlyList<Subscription>> ListRenewingOfDeletedAccountsAsync(PaymentProvider provider, int max, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Subscription>>([]);

    // ------------------------------------------------------------------ Concurrency and ownership
    // Default bodies keep test doubles compiling; only BillingStore gives the guarantees.

    /// <summary>
    /// Claims the contract confirmation e-mail of a consent with one atomic update: only when
    /// <see cref="ImmediateStartConsent.ConfirmationSentAt"/> is null and
    /// <see cref="ImmediateStartConsent.ConfirmationClaimedAt"/> is null or older than
    /// <paramref name="abandonedBeforeUtc"/>. True only for the one caller that won (send, then
    /// <see cref="MarkConfirmationSentAsync"/>, or release on failure). <b>Default: always true</b>.
    /// </summary>
    Task<bool> TryClaimConfirmationAsync(Guid consentId, DateTime claimedAtUtc, DateTime abandonedBeforeUtc, CancellationToken cancellationToken) =>
        Task.FromResult(true);

    /// <summary>
    /// Clears the claim, only while it is still the claim made at <paramref name="claimedAtUtc"/> (the same value) and
    /// nothing was sent. <b>Default: nothing</b>.
    /// </summary>
    Task ReleaseConfirmationClaimAsync(Guid consentId, DateTime claimedAtUtc, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    /// <summary>
    /// Runs <paramref name="work"/> once while holding an exclusive database application lock for <paramref name="key"/>,
    /// across all API instances. Not re-entrant: a nested call with the same key waits until it times out. Throws
    /// <see cref="BillingBusyException"/> when the lock is not granted within <paramref name="timeout"/> (or the wait is
    /// chosen as a deadlock victim); <paramref name="work"/> has not run then. <b>Default: runs the work without a lock</b>.
    /// </summary>
    Task<T> RunExclusiveAsync<T>(string key, TimeSpan timeout, Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken) =>
        work(cancellationToken);

    /// <summary>
    /// Stores the provider customer of a subscription and writes no other column (nothing when the row is gone). Used before a
    /// pay page opens for a row without a customer (and by the webhook of an older pay page), so that the webhooks of that
    /// payment and every later change of the row wait for the same customer lock. The caller holds the row lock
    /// (<c>SubscriptionWrites</c>). <b>Default: nothing</b>.
    /// </summary>
    Task SetProviderCustomerAsync(Guid subscriptionId, string customerId, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    /// <summary>
    /// Makes <paramref name="toUserId"/> the holder (<see cref="Subscription.UserId"/>) of every subscription row of the
    /// organization and returns how many rows changed. Payments and refunds follow (they hang on the subscription);
    /// consents and withdrawals keep the person who made them. <see cref="UpdateSubscriptionAsync"/> never writes the holder,
    /// so an older copy cannot undo the move. <b>Default: nothing moved</b>.
    /// </summary>
    Task<int> MoveOrganizationSubscriptionsAsync(Guid organizationId, Guid toUserId, DateTime nowUtc, CancellationToken cancellationToken) =>
        Task.FromResult(0);
}

/// <summary>The stored row of an insert-if-new.</summary>
/// <param name="Row">The new row (with its id) or the one that already existed.</param>
/// <param name="Added">True when this call inserted it.</param>
public sealed record AddedRow<T>(T Row, bool Added)
    where T : class;

/// <summary>How <see cref="IBillingStore.ClaimWebhookEventAsync"/> ended.</summary>
public enum WebhookEventClaim
{
    /// <summary>First delivery: process it.</summary>
    New = 0,

    /// <summary>Done before: answer 200 and do nothing.</summary>
    AlreadyProcessed = 1,

    /// <summary>Seen but not finished: process it again (every step is idempotent).</summary>
    Retry = 2,
}

/// <summary>How <see cref="IBillingStore.ReserveRefundAsync"/> ended.</summary>
public enum RefundReservationOutcome
{
    Reserved = 0,

    /// <summary>No such payment; nothing written.</summary>
    PaymentNotFound = 1,

    /// <summary>The amount is 0, negative, or more than what is left; nothing written.</summary>
    ExceedsRemaining = 2,
}

/// <summary>The outcome of <see cref="IBillingStore.ReserveRefundAsync"/>.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Refund">The inserted refund when reserved, else null.</param>
/// <param name="Remaining">What could still be refunded of the payment after this call (0 when not found).</param>
public sealed record RefundReservation(RefundReservationOutcome Outcome, Refund? Refund, decimal Remaining);

/// <summary>The admin withdrawal queue query.</summary>
/// <param name="NowUtc">The request's "now".</param>
/// <param name="OverdueOnly">Only requests past their <see cref="WithdrawalRequest.RefundDueBy"/>.</param>
/// <param name="Page">1-based page.</param>
/// <param name="PageSize">Page size (1..100).</param>
public sealed record WithdrawalQueueQuery(DateTime NowUtc, bool OverdueOnly, int Page, int PageSize);

/// <summary>A page of the withdrawal queue.</summary>
/// <param name="Items">The page.</param>
/// <param name="TotalCount">Requests matching the query.</param>
public sealed record WithdrawalQueuePage(IReadOnlyList<WithdrawalRequest> Items, int TotalCount);

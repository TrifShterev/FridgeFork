using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Abstractions.Billing;

/// <summary>
/// The payment provider (Stripe Billing, or the in-memory fake for tests and E2E). Implemented by application-api in
/// <c>Infrastructure/Payments</c>, chosen by <c>Billing:Provider</c> in <c>AddPayments()</c>, registered <b>singleton</b>.
/// Construction makes no network call (the build-time OpenAPI run builds the container).
/// <para>
/// Amounts are <see cref="decimal"/> in major units (euros, 2 decimals); implementations convert to minor units.
/// Every method that changes something at the provider takes or derives an idempotency key, so a retried request never
/// charges, cancels or refunds twice. Provider failures throw <see cref="PaymentProviderException"/>.
/// </para>
/// <para>
/// <b>Webhooks are thin.</b> <see cref="ParseWebhook"/> only verifies the signature and names the event and its object;
/// the handler then reads the current state with <see cref="GetCheckoutAsync"/>, <see cref="GetInvoiceAsync"/>,
/// <see cref="GetSubscriptionAsync"/> or <see cref="ListRefundsAsync"/>, so events that arrive late or out of order
/// never apply stale data.
/// </para>
/// </summary>
public interface IPaymentGateway
{
    /// <summary>Which provider this is (stored on every subscription row).</summary>
    PaymentProvider Provider { get; }

    /// <summary>
    /// The provider customer of <paramref name="customer"/>: <paramref name="knownCustomerId"/> when it still exists at the
    /// provider, else the one tagged with the user id, else a new one. A bank-transfer Checkout needs an existing
    /// customer, so <c>StartCheckout</c> always calls this first. <see cref="BillingCustomer.Country"/> becomes the
    /// customer's address country on a new customer and on one without an address country (never overwritten).
    /// </summary>
    Task<string> GetOrCreateCustomerAsync(BillingCustomer customer, string? knownCustomerId, CancellationToken cancellationToken);

    /// <summary>
    /// The provider customer an organization already has: <paramref name="knownCustomerId"/> when it still exists at the
    /// provider, else the one tagged with the organization id (also one that only opened a checkout link). Null when there is
    /// none; never creates one.
    /// </summary>
    /// <remarks>The default body (for test doubles written before this member) trusts the known id.</remarks>
    Task<string?> FindOrganizationCustomerAsync(Guid organizationId, string? knownCustomerId, CancellationToken cancellationToken) =>
        Task.FromResult(knownCustomerId);

    /// <summary>
    /// Makes <paramref name="contact"/> the person behind an organization's customer: the e-mail the provider sends receipts and
    /// invoices to, their language, and the FridgeFork user id where the customer carries one. Changes nothing unless the
    /// customer is tagged with <see cref="BillingCustomer.OrganizationId"/> (never a person's own customer). Repeatable.
    /// </summary>
    /// <param name="customerId">The organization's provider customer.</param>
    /// <param name="contact">The organization's Owner who holds the subscription; the organization id is required.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the customer has this contact now; false when it is gone or not the organization's.</returns>
    /// <remarks>The default body (for test doubles written before this member) changes nothing.</remarks>
    Task<bool> SetOrganizationContactAsync(string customerId, BillingCustomer contact, CancellationToken cancellationToken) =>
        Task.FromResult(false);

    /// <summary>
    /// Makes <paramref name="wanted"/> the EU VAT number (tax id type <c>eu_vat</c>) of a provider customer and returns the one
    /// it had before, so the caller can put it back with a second call. The provider then taxes the next checkout and the next
    /// invoices by it (an EU company outside Finland: reverse charge, 0 %). Safe to repeat.
    /// <list type="bullet">
    /// <item>A number: the customer ends with exactly this EU VAT number. The same number there already is kept (no duplicate)
    /// and counts as FridgeFork's from now on; every other one is removed, <b>also one the customer typed</b> on the provider's
    /// page. Reason: a provider prints every tax id of the customer on the invoice, and a reverse-charge invoice must name one
    /// buyer number, the one the SuperAdmin entered.</item>
    /// <item>Null: only a number FridgeFork set is removed. One the customer typed stays.</item>
    /// </list>
    /// The new number is stored before an old one is removed, so a refused number leaves the customer's numbers as they were.
    /// Tax ids of other types are never touched. Throws <see cref="PaymentVatNumberRejectedException"/> when the provider refuses
    /// the number.
    /// </summary>
    /// <remarks>The default body (for test doubles written before this member) refuses; both gateways implement it.</remarks>
    Task<CustomerVatNumber?> SetCustomerVatNumberAsync(string customerId, CustomerVatNumber? wanted, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This payment gateway cannot store VAT numbers.");

    /// <summary>
    /// The price of a plan for a billing country. Pro and Premium prices are <b>VAT-inclusive</b>: the gross amount is the
    /// region's listed price whatever the country, and the VAT is worked out of it for the country (Stripe Tax calculation
    /// with <c>tax_behavior=inclusive</c>; the fake uses a fixed VAT table: net = gross ÷ (1 + rate)). Business prices are
    /// <b>VAT-exclusive</b> (<see cref="FridgeFork.Application.Billing.BillingPlans.PriceIncludesVat"/>): the net amount is the listed price and the
    /// country's VAT is added on top (<c>tax_behavior=exclusive</c>; the fake: VAT = net × rate). The country only previews
    /// the VAT: at checkout Stripe charges the VAT of the address (and, for Business, the VAT id) the customer enters.
    /// </summary>
    Task<TaxQuote> QuoteAsync(QuoteRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Creates a hosted Checkout session and returns where to send the browser.
    /// <list type="bullet">
    /// <item><see cref="PaymentMethodGroup.AutoRenew"/>: subscription mode, card / Klarna / SEPA Direct Debit. With
    /// <see cref="CheckoutRequest.TrialDays"/> the subscription starts with a free trial <b>with access</b>
    /// (<c>subscription_data[trial_period_days]</c>); the payment method is always collected
    /// (<c>payment_method_collection=always</c>) and a trial that ends without one cancels
    /// (<c>trial_settings[end_behavior][missing_payment_method]=cancel</c>).</item>
    /// <item><see cref="PaymentMethodGroup.Prepaid"/>: payment mode, one yearly amount, MobilePay / bank transfer (never a
    /// trial: <c>mode=payment</c> cannot have one).</item>
    /// <item><see cref="BillingTier.Business"/> (auto-renew only): <see cref="CheckoutRequest.Quantity"/> kitchens of the
    /// per-kitchen price, card / SEPA Direct Debit, tax-id collection on.</item>
    /// </list>
    /// The session carries <see cref="CheckoutMetadata"/> (also on the provider subscription or payment), so every later
    /// event can be traced to the consent row (or, for Business, to the organization).
    /// </summary>
    Task<CheckoutSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken);

    /// <summary>The current state of a Checkout session, or null when the provider does not know it.</summary>
    Task<CheckoutSnapshot?> GetCheckoutAsync(string checkoutId, CancellationToken cancellationToken);

    /// <summary>The current state of an invoice, or null when unknown.</summary>
    Task<InvoiceSnapshot?> GetInvoiceAsync(string invoiceId, CancellationToken cancellationToken);

    /// <summary>
    /// A preview of the subscription's next invoice as the provider would bill it now (Stripe <c>invoices/create_preview</c>):
    /// the customer's real VAT (country, VAT id / reverse charge) and pending prorations included. Null when the provider
    /// has no next invoice (the subscription ends) or cannot preview it. Read-only: nothing is created or charged.
    /// </summary>
    /// <remarks>The default body (for test doubles written before this member) knows no preview.</remarks>
    Task<InvoiceSnapshot?> PreviewNextInvoiceAsync(string providerSubscriptionId, CancellationToken cancellationToken) =>
        Task.FromResult<InvoiceSnapshot?>(null);

    /// <summary>The current state of a provider subscription, or null when unknown.</summary>
    Task<SubscriptionSnapshot?> GetSubscriptionAsync(string providerSubscriptionId, CancellationToken cancellationToken);

    /// <summary>Stops renewal: the subscription ends at the end of the current period (<c>cancel_at_period_end</c>).</summary>
    Task<SubscriptionSnapshot> CancelAtPeriodEndAsync(string providerSubscriptionId, CancellationToken cancellationToken);

    /// <summary>Undoes <see cref="CancelAtPeriodEndAsync"/> while the period still runs.</summary>
    Task<SubscriptionSnapshot> ResumeAsync(string providerSubscriptionId, CancellationToken cancellationToken);

    /// <summary>Ends the subscription at once, with no proration and no provider refund (withdrawal; the refund is separate).</summary>
    Task<SubscriptionSnapshot> CancelNowAsync(string providerSubscriptionId, CancellationToken cancellationToken);

    /// <summary>
    /// Moves the subscription to another tier and period from the next renewal on (no proration now), at the price list of
    /// its current price (a Bulgaria subscription stays on Bulgaria prices).
    /// </summary>
    Task<SubscriptionSnapshot> ChangeTierAsync(string providerSubscriptionId, BillingTier tier, BillingPeriod period, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the quantity (Business kitchens) of the subscription's only item, prorated for the rest of the current period
    /// (decision K of 2026-12-15):
    /// <list type="bullet">
    /// <item>More kitchens: <c>proration_behavior=always_invoice</c>: the prorated difference is invoiced and charged
    /// <b>now</b> (during a free trial the proration is 0 €, so nothing is charged). If that charge fails, the provider sends
    /// <c>invoice.payment_failed</c> and the failed-payment flow applies.</item>
    /// <item>Fewer kitchens: <c>proration_behavior=create_prorations</c>: the unused part becomes a credit on the next
    /// invoice (no refund).</item>
    /// </list>
    /// Setting the current quantity again changes nothing.
    /// </summary>
    /// <remarks>The default body (for test doubles written before this member) refuses; both gateways implement it.</remarks>
    Task<SubscriptionSnapshot> SetQuantityAsync(string providerSubscriptionId, int quantity, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This payment gateway cannot change quantities.");

    /// <summary>
    /// Refunds <paramref name="amount"/> (≤ what is left of the payment) of the payment <paramref name="paymentRef"/>
    /// (<see cref="Domain.Billing.SubscriptionPayment.ProviderPaymentRef"/>) through the original payment method. The
    /// idempotency key is derived from <paramref name="refundId"/> (the reserved <c>Refund</c> row), which also travels as
    /// provider metadata, so a webhook that arrives before the provider refund id is stored still finds the row.
    /// </summary>
    Task<GatewayRefund> RefundAsync(string paymentRef, decimal amount, string currency, Guid refundId, CancellationToken cancellationToken);

    /// <summary>Every refund of a payment as the provider sees it now (after <c>charge.refunded</c>).</summary>
    Task<IReadOnlyList<GatewayRefund>> ListRefundsAsync(string paymentRef, CancellationToken cancellationToken);

    /// <summary>
    /// Verifies the webhook signature over the <b>raw</b> body and reads the event. Throws
    /// <see cref="WebhookSignatureException"/> when the signature, timestamp or body is not valid. Makes no network call.
    /// </summary>
    PaymentEvent ParseWebhook(string body, string? signature);
}

/// <summary>The two payment-method groups of the checkout. On the wire: <c>autoRenew</c>, <c>prepaid</c>.</summary>
public enum PaymentMethodGroup
{
    /// <summary>Renews automatically: card, Klarna, SEPA Direct Debit (monthly and yearly).</summary>
    AutoRenew = 0,

    /// <summary>Pay once for a year: MobilePay, bank transfer (yearly only; no renewal).</summary>
    Prepaid = 1,
}

/// <summary>Who the provider customer is for.</summary>
/// <param name="UserId">The account (stored as provider metadata).</param>
/// <param name="Email">The account's e-mail (receipts and bank-transfer instructions).</param>
/// <param name="Name">Display name, or null.</param>
/// <param name="Language">Preferred language for the provider's own pages and e-mails.</param>
/// <param name="OrganizationId">
/// Business: the organization the customer is (one provider customer per organization, found by <c>fridgefork_org</c>, never
/// the Owner's personal customer); null for a person.
/// </param>
/// <param name="Country">
/// The customer's country, ISO 3166-1 alpha-2, upper case (<see cref="BillingCountry.Normalize"/>), or null when unknown: the
/// profile country of a person; for Business the organization's country, else the Owner's profile country. Set as
/// the provider customer's address country when the customer is created, and on an existing customer that has no address
/// country yet (an address the customer entered is never overwritten), so the hosted checkout pre-fills the right billing
/// country and taxes it (Stripe <c>customer_update[address]=auto</c> then saves what the customer enters).
/// </param>
public sealed record BillingCustomer(Guid UserId, string Email, string? Name, Language Language, Guid? OrganizationId = null, string? Country = null)
{
    public override string ToString() => $"BillingCustomer {{ UserId = {UserId}, OrganizationId = {OrganizationId} }}";
}

/// <summary>The EU VAT number of a provider customer (<see cref="IPaymentGateway.SetCustomerVatNumberAsync"/>).</summary>
/// <param name="Value">The number, normalized (<see cref="EuVatNumber.Normalize"/>).</param>
/// <param name="EnteredByCustomer">
/// True when the customer typed it on the provider's page: FridgeFork then does not remove it when the organization has no
/// number. False for a number FridgeFork set.
/// </param>
public sealed record CustomerVatNumber(string Value, bool EnteredByCustomer = false)
{
    /// <summary>Keeps the number out of logs.</summary>
    public override string ToString() => $"CustomerVatNumber {{ EnteredByCustomer = {EnteredByCustomer} }}";
}

/// <summary>Billing country codes.</summary>
public static class BillingCountry
{
    /// <summary>
    /// <paramref name="value"/> trimmed and upper-cased when it is two ASCII letters (ISO 3166-1 alpha-2 shape), else null.
    /// </summary>
    public static string? Normalize(string? value)
    {
        var trimmed = value?.Trim();
        return trimmed is { Length: 2 } && char.IsAsciiLetter(trimmed[0]) && char.IsAsciiLetter(trimmed[1])
            ? trimmed.ToUpperInvariant()
            : null;
    }
}

/// <summary>A price question.</summary>
/// <param name="Tier">Pro, Premium or Business (Business: the price of one kitchen).</param>
/// <param name="Period">Monthly or yearly.</param>
/// <param name="MethodGroup">Auto-renewing or prepaid (prepaid uses the one-time yearly price).</param>
/// <param name="Country">ISO 3166-1 alpha-2 billing country (upper case): decides only the VAT split shown.</param>
/// <param name="Region">The price list (the <b>account's</b> region, never the billing country's).</param>
public sealed record QuoteRequest(
    BillingTier Tier,
    BillingPeriod Period,
    PaymentMethodGroup MethodGroup,
    string Country,
    PriceRegion Region = PriceRegion.Europe);

/// <summary>
/// A price with VAT. Pro / Premium (VAT-inclusive): <paramref name="AmountGross"/> is the listed price. Business
/// (VAT-exclusive): <paramref name="AmountNet"/> is the listed price.
/// </summary>
/// <param name="AmountNet">The price without VAT (gross − VAT).</param>
/// <param name="Vat">The VAT (included in the gross amount, or added on top of the net Business price).</param>
/// <param name="AmountGross">What is charged: net + VAT.</param>
/// <param name="VatRatePercent">The VAT rate, e.g. 25.5.</param>
/// <param name="Currency">ISO 4217, upper case.</param>
public sealed record TaxQuote(decimal AmountNet, decimal Vat, decimal AmountGross, decimal VatRatePercent, string Currency);

/// <summary>What the Checkout session carries back on every event (provider metadata).</summary>
/// <param name="UserId">The buyer (Business: the Owner the checkout link was sent to).</param>
/// <param name="ConsentId">
/// The <c>ImmediateStartConsent</c> row stored before the session was created (Business: a reference of the checkout
/// attempt only; no consent row exists for a B2B contract).
/// </param>
/// <param name="Tier">Pro, Premium or Business.</param>
/// <param name="Period">Monthly or yearly.</param>
/// <param name="StartImmediately">Always true since the deferred start was removed (kept for older sessions).</param>
/// <param name="Region">The price list the checkout was made at (stored on the subscription row).</param>
/// <param name="OrganizationId">Business only: the organization the subscription belongs to (<c>fridgefork_org</c>), else null.</param>
public sealed record CheckoutMetadata(
    Guid UserId,
    Guid ConsentId,
    BillingTier Tier,
    BillingPeriod Period,
    bool StartImmediately,
    PriceRegion Region = PriceRegion.Europe,
    Guid? OrganizationId = null);

/// <summary>A new Checkout session.</summary>
/// <param name="CustomerId">The provider customer (<see cref="IPaymentGateway.GetOrCreateCustomerAsync"/>).</param>
/// <param name="Tier">Pro, Premium or Business.</param>
/// <param name="Period">Monthly or yearly (prepaid: yearly only).</param>
/// <param name="MethodGroup">Which payment methods and mode (Business: auto-renew only).</param>
/// <param name="Metadata">Traced back on every event.</param>
/// <param name="TrialDays">
/// Auto-renew only: a free trial of this many days, with access, before the first charge (<c>trial_period_days</c>); null or
/// 0 for none. Ignored for prepaid.
/// </param>
/// <param name="Language">The checkout page language.</param>
/// <param name="Country">The billing country the quote was made for (ISO alpha-2; Stripe collects the address on its page).</param>
/// <param name="SuccessUrl">Where the provider sends the buyer after paying; may contain <c>{CHECKOUT_SESSION_ID}</c>.</param>
/// <param name="CancelUrl">Where the provider sends the buyer who gives up.</param>
/// <param name="IdempotencyKey">Stable per attempt (the consent id).</param>
/// <param name="Region">The price list (the account's region; Business: the organization's country).</param>
/// <param name="Quantity">How many units (Business: kitchens, 1–500); 1 for personal plans.</param>
public sealed record CheckoutRequest(
    string CustomerId,
    BillingTier Tier,
    BillingPeriod Period,
    PaymentMethodGroup MethodGroup,
    CheckoutMetadata Metadata,
    int? TrialDays,
    Language Language,
    string Country,
    string SuccessUrl,
    string CancelUrl,
    string IdempotencyKey,
    PriceRegion Region = PriceRegion.Europe,
    int Quantity = 1);

/// <summary>A created Checkout session.</summary>
/// <param name="CheckoutId">The provider's session id.</param>
/// <param name="Url">The hosted page to send the browser to.</param>
/// <param name="ExpiresAt">When the session stops accepting payment (UTC).</param>
public sealed record CheckoutSession(string CheckoutId, Uri Url, DateTime ExpiresAt);

/// <summary>The current state of a Checkout session.</summary>
/// <param name="CheckoutId">Session id.</param>
/// <param name="Mode">Auto-renewing (subscription mode) or prepaid (payment mode).</param>
/// <param name="Completed">The buyer finished the checkout (the contract is concluded).</param>
/// <param name="Paid">The money has arrived (<c>payment_status</c> paid). Delayed methods complete unpaid first.</param>
/// <param name="CustomerId">Provider customer, or null.</param>
/// <param name="ProviderSubscriptionId">Auto-renew only: the provider subscription, or null.</param>
/// <param name="PaymentRef">Prepaid only: the payment (intent) to refund against, or null.</param>
/// <param name="MethodType">The payment method used, when known.</param>
/// <param name="Metadata">The metadata set at creation, or null when it is missing or unreadable.</param>
/// <param name="AmountNet">Net amount (prepaid; auto-renew amounts come from the invoice), or null.</param>
/// <param name="Vat">VAT, or null.</param>
/// <param name="AmountGross">Total, or null.</param>
/// <param name="Currency">ISO 4217, upper case.</param>
/// <param name="CompletedAt">When the session completed (UTC), or null.</param>
public sealed record CheckoutSnapshot(
    string CheckoutId,
    RenewalMode Mode,
    bool Completed,
    bool Paid,
    string? CustomerId,
    string? ProviderSubscriptionId,
    string? PaymentRef,
    PaymentMethodType? MethodType,
    CheckoutMetadata? Metadata,
    decimal? AmountNet,
    decimal? Vat,
    decimal? AmountGross,
    string Currency,
    DateTime? CompletedAt);

/// <summary>The current state of an invoice (auto-renewing subscriptions).</summary>
/// <param name="InvoiceId">Invoice id (unique per payment row).</param>
/// <param name="ProviderSubscriptionId">The subscription it bills, or null (not a subscription invoice).</param>
/// <param name="CustomerId">Provider customer, or null.</param>
/// <param name="Paid">The invoice is paid.</param>
/// <param name="PaymentRef">The payment (intent) to refund against, or null (e.g. a 0 € trial invoice).</param>
/// <param name="MethodType">The payment method used, when known.</param>
/// <param name="PeriodStart">Service period start (UTC).</param>
/// <param name="PeriodEnd">Service period end (UTC).</param>
/// <param name="AmountNet">Net (subtotal without VAT).</param>
/// <param name="Vat">VAT.</param>
/// <param name="AmountGross">Total charged (0 for a trial invoice).</param>
/// <param name="Currency">ISO 4217, upper case.</param>
/// <param name="PaidAt">When it was paid (UTC), or null.</param>
/// <param name="HostedUrl">
/// The provider's hosted page where the customer can pay this invoice (Stripe <c>hosted_invoice_url</c>; e.g. with another
/// card after a failed charge), or null (a draft or preview has none).
/// </param>
public sealed record InvoiceSnapshot(
    string InvoiceId,
    string? ProviderSubscriptionId,
    string? CustomerId,
    bool Paid,
    string? PaymentRef,
    PaymentMethodType? MethodType,
    DateTime PeriodStart,
    DateTime PeriodEnd,
    decimal AmountNet,
    decimal Vat,
    decimal AmountGross,
    string Currency,
    DateTime? PaidAt,
    string? HostedUrl = null);

/// <summary>The provider subscription's status, provider-neutral.</summary>
public enum ProviderSubscriptionStatus
{
    /// <summary>In the free trial (Stripe <c>trialing</c>): no charge yet, access granted until the trial end.</summary>
    Trialing = 0,

    /// <summary>Running and paid.</summary>
    Active = 1,

    /// <summary>A renewal payment failed and is being retried (Stripe <c>past_due</c> / <c>unpaid</c>).</summary>
    PastDue = 2,

    /// <summary>The first payment has not succeeded yet (Stripe <c>incomplete</c>).</summary>
    Incomplete = 3,

    /// <summary>Over (Stripe <c>canceled</c> / <c>incomplete_expired</c>).</summary>
    Ended = 4,

    /// <summary>Paused or another state FridgeFork does not act on.</summary>
    Other = 5,
}

/// <summary>The current state of a provider subscription.</summary>
/// <param name="ProviderSubscriptionId">Its id.</param>
/// <param name="CustomerId">Provider customer.</param>
/// <param name="Status">Provider-neutral status.</param>
/// <param name="CancelAtPeriodEnd">Renewal is off; it ends at <paramref name="CurrentPeriodEnd"/>.</param>
/// <param name="CurrentPeriodStart">Current period start (UTC), or null.</param>
/// <param name="CurrentPeriodEnd">Current period end (UTC), or null.</param>
/// <param name="TrialEnd">End of the free trial (UTC), or null.</param>
/// <param name="CanceledAt">When cancellation was requested (UTC), or null.</param>
/// <param name="EndedAt">When it ended (UTC), or null.</param>
/// <param name="Tier">The tier of its price (from the lookup key), or null when unknown.</param>
/// <param name="Period">The period of its price, or null when unknown.</param>
/// <param name="Metadata">The checkout metadata copied onto the subscription, or null.</param>
/// <param name="Region">The price list of its price (from the lookup key), or null when unknown.</param>
/// <param name="Quantity">The quantity of its item (Business: kitchens); 1 for personal plans.</param>
public sealed record SubscriptionSnapshot(
    string ProviderSubscriptionId,
    string? CustomerId,
    ProviderSubscriptionStatus Status,
    bool CancelAtPeriodEnd,
    DateTime? CurrentPeriodStart,
    DateTime? CurrentPeriodEnd,
    DateTime? TrialEnd,
    DateTime? CanceledAt,
    DateTime? EndedAt,
    BillingTier? Tier,
    BillingPeriod? Period,
    CheckoutMetadata? Metadata,
    PriceRegion? Region = null,
    int Quantity = 1);

/// <summary>A refund as the provider sees it.</summary>
/// <param name="ProviderRefundId">Refund id.</param>
/// <param name="PaymentRef">The refunded payment.</param>
/// <param name="Amount">Refunded amount.</param>
/// <param name="Currency">ISO 4217, upper case.</param>
/// <param name="Status">Pending, Succeeded or Failed (Stripe <c>requires_action</c> — e.g. bank details for a bank-transfer refund — is Pending).</param>
/// <param name="RefundId">The FridgeFork <c>Refund</c> row id from the provider metadata, or null (made outside FridgeFork).</param>
public sealed record GatewayRefund(string ProviderRefundId, string PaymentRef, decimal Amount, string Currency, RefundStatus Status, Guid? RefundId = null);

/// <summary>What a webhook event is about. Everything FridgeFork does not act on is <see cref="Ignored"/>.</summary>
public enum PaymentEventKind
{
    Ignored = 0,

    /// <summary><c>checkout.session.completed</c>: the contract is concluded (maybe not paid yet).</summary>
    CheckoutCompleted = 1,

    /// <summary><c>checkout.session.async_payment_succeeded</c>: a delayed method (SEPA, bank transfer) was paid.</summary>
    CheckoutAsyncPaymentSucceeded = 2,

    /// <summary><c>checkout.session.async_payment_failed</c>: a delayed method failed; no access.</summary>
    CheckoutAsyncPaymentFailed = 3,

    /// <summary><c>payment_intent.succeeded</c>: a prepaid year was paid.</summary>
    PaymentSucceeded = 4,

    /// <summary><c>invoice.paid</c>: a subscription period was paid.</summary>
    InvoicePaid = 5,

    /// <summary><c>invoice.payment_failed</c>.</summary>
    InvoicePaymentFailed = 6,

    /// <summary><c>customer.subscription.updated</c>.</summary>
    SubscriptionUpdated = 7,

    /// <summary><c>customer.subscription.deleted</c>.</summary>
    SubscriptionDeleted = 8,

    /// <summary><c>charge.refunded</c>: re-read every refund of the payment.</summary>
    ChargeRefunded = 9,

    /// <summary><c>refund.created</c> / <c>refund.updated</c> / <c>refund.failed</c>.</summary>
    RefundUpdated = 10,

    /// <summary><c>customer.subscription.created</c>: a trialing subscription grants access from here.</summary>
    SubscriptionCreated = 11,

    /// <summary><c>customer.subscription.trial_will_end</c> (3 days before): the trial-ending reminder e-mail.</summary>
    TrialWillEnd = 12,
}

/// <summary>A verified webhook event, provider-neutral and thin (ids only).</summary>
/// <param name="EventId">The provider's event id (idempotency key).</param>
/// <param name="Type">The provider's event type, e.g. <c>invoice.paid</c>.</param>
/// <param name="Kind">What FridgeFork does with it.</param>
/// <param name="ObjectId">The event object's id (session, invoice, subscription, payment intent, charge or refund).</param>
/// <param name="PaymentRef">The related payment (intent) when the object has one (charge, refund, payment intent), else null.</param>
/// <param name="ConsentId">The consent id from the object's metadata, when present.</param>
/// <param name="CreatedAt">When the provider created the event (UTC).</param>
/// <param name="CustomerId">
/// The provider customer the event is about, when the object names one: the handler processes the events of one customer one
/// after another. Null for an object without a customer (Stripe's refund objects) or when it is not known.
/// </param>
public sealed record PaymentEvent(
    string EventId,
    string Type,
    PaymentEventKind Kind,
    string? ObjectId,
    string? PaymentRef,
    Guid? ConsentId,
    DateTime CreatedAt,
    string? CustomerId = null);

/// <summary>The webhook signature, timestamp or body is not valid (answer 400; the provider will not retry forever).</summary>
public sealed class WebhookSignatureException : Exception
{
    public WebhookSignatureException()
        : base("The webhook signature is not valid.")
    {
    }

    public WebhookSignatureException(string message)
        : base(message)
    {
    }

    public WebhookSignatureException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The payment provider refused or failed a call. Maps to <b>502</b> <c>payment-provider-error</c>; never carries card data.
/// Subclasses: <see cref="PaymentTaxNotConfiguredException"/> (503 <c>tax-not-configured</c>),
/// <see cref="PaymentCountryUnsupportedException"/> (400 <c>billing-country-unsupported</c>),
/// <see cref="PaymentVatNumberRejectedException"/> (400 on <c>vatNumber</c> in the organization form) and
/// <see cref="PaymentProviderUnreachableException"/> (the same 502, but the outcome of the call is unknown).
/// </summary>
public class PaymentProviderException : Exception
{
    public PaymentProviderException()
        : base("The payment provider failed.")
    {
    }

    public PaymentProviderException(string message)
        : base(message)
    {
    }

    public PaymentProviderException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The provider refused a price or checkout because its tax set-up is incomplete (Stripe: Stripe Tax not activated, or the
/// head office / origin address missing). An operator problem, not a user one: maps to <b>503</b> <c>tax-not-configured</c>.
/// Never answered with untaxed prices instead. Derives from <see cref="PaymentProviderException"/>, so existing provider
/// catches still handle it.
/// </summary>
public sealed class PaymentTaxNotConfiguredException : PaymentProviderException
{
    public PaymentTaxNotConfiguredException()
        : base("The payment provider's tax settings are not configured.")
    {
    }

    public PaymentTaxNotConfiguredException(string message)
        : base(message)
    {
    }

    public PaymentTaxNotConfiguredException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The provider refused the billing location the caller gave (Stripe <c>invalid_request_error</c> about the customer's tax
/// location or address: an unsupported country, or one that needs more than a country, such as a US postcode). A user
/// problem, not an outage: maps to <b>400</b> <c>billing-country-unsupported</c> (choose another billing country). Nothing
/// was charged. Derives from <see cref="PaymentProviderException"/>, so existing provider catches still handle it.
/// </summary>
public sealed class PaymentCountryUnsupportedException : PaymentProviderException
{
    public PaymentCountryUnsupportedException()
        : base("The payment provider cannot bill this country.")
    {
    }

    public PaymentCountryUnsupportedException(string message)
        : base(message)
    {
    }

    public PaymentCountryUnsupportedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The provider refused the VAT number itself (Stripe <c>tax_id_invalid</c>; its format check may be stricter than
/// <see cref="EuVatNumber"/>). The organization form answers <b>400</b> on <c>vatNumber</c>; a checkout opens without the
/// number. Derives from <see cref="PaymentProviderException"/>, so existing provider catches still handle it. Never carries
/// the number.
/// </summary>
public sealed class PaymentVatNumberRejectedException : PaymentProviderException
{
    public PaymentVatNumberRejectedException()
        : base("The payment provider refused the VAT number.")
    {
    }

    public PaymentVatNumberRejectedException(string message)
        : base(message)
    {
    }

    public PaymentVatNumberRejectedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The connection to the provider was lost or timed out (or, for a refund, its error leaves the outcome open), so nobody knows
/// whether the call was carried out there. Answered like every <see cref="PaymentProviderException"/> (<b>502</b>
/// <c>payment-provider-error</c>). Only a caller that records the outcome (a refund) has to tell it from a refusal: it repeats
/// the call with the same idempotency key, never with a new one.
/// </summary>
public sealed class PaymentProviderUnreachableException : PaymentProviderException
{
    public PaymentProviderUnreachableException()
        : base("The payment provider could not be reached.")
    {
    }

    public PaymentProviderUnreachableException(string message)
        : base(message)
    {
    }

    public PaymentProviderUnreachableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Another change of the same provider customer (usually a webhook) still holds the lock of
/// <see cref="IBillingStore.RunExclusiveAsync"/>; the protected work has not run. Maps to <b>503</b> <c>billing-busy</c> with
/// <c>Retry-After</c>. Not a <see cref="TimeoutException"/> on purpose: the database's retry strategy would repeat that one.
/// </summary>
public sealed class BillingBusyException : Exception
{
    public BillingBusyException()
        : base("Another change of this subscription is still being saved.")
    {
    }

    public BillingBusyException(string message)
        : base(message)
    {
    }

    public BillingBusyException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Billing;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;
using Microsoft.Extensions.Hosting;

namespace FridgeFork.Infrastructure.Payments;

/// <summary>What the Testing-only endpoint makes the fake provider do with a checkout.</summary>
public enum FakeCheckoutOutcome
{
    /// <summary>The buyer pays at once (card, MobilePay): completed + paid (auto-renew: subscription + paid invoice).</summary>
    Paid = 0,

    /// <summary>A delayed method (SEPA, bank transfer): completed but not paid yet; no access.</summary>
    Pending = 1,

    /// <summary>The delayed payment arrives (after <see cref="Pending"/>).</summary>
    AsyncSucceeded = 2,

    /// <summary>The delayed payment fails (after <see cref="Pending"/>): no access; auto-renew subscriptions end.</summary>
    AsyncFailed = 3,

    /// <summary>Auto-renew: the next period is charged (during a free trial: the trial ends and the first charge happens).</summary>
    Renew = 4,

    /// <summary>Auto-renew: the subscription ends now (as at the end of a cancelled period).</summary>
    End = 5,

    /// <summary>The next refund of this checkout's payments fails (bank-transfer refunds without bank details, ...).</summary>
    FailNextRefund = 6,

    /// <summary>Auto-renew in a free trial: Stripe's reminder three days before the trial end (<c>customer.subscription.trial_will_end</c>).</summary>
    TrialWillEnd = 7,

    /// <summary>
    /// Auto-renew in a free trial: the trial ends now. Renewing → the first period is charged (<c>invoice.paid</c> +
    /// <c>customer.subscription.updated</c>); cancelled during the trial → the subscription ends (<c>customer.subscription.deleted</c>).
    /// </summary>
    TrialEnd = 8,

    /// <summary>
    /// Auto-renew: the next charge fails (at the period end, or at the trial end). The first time, the next period's invoice
    /// is opened unpaid (with a hosted pay URL) and the subscription becomes past due; every repeat is a provider retry of
    /// the same invoice. Sends <c>invoice.payment_failed</c> + <c>customer.subscription.updated</c>. A later
    /// <see cref="Renew"/> pays the open invoice (<c>invoice.paid</c>); <see cref="End"/> is the provider giving up.
    /// </summary>
    PaymentFailed = 9,
}

/// <summary>A quantity change the fake made (tests check the proration behaviour of decision K).</summary>
/// <param name="From">The quantity before.</param>
/// <param name="To">The quantity after.</param>
/// <param name="ProrationBehavior"><c>always_invoice</c> (more: charged now) or <c>create_prorations</c> (fewer: credit on the next invoice).</param>
/// <param name="InvoiceId">
/// The paid proration invoice of an increase (no webhook is sent for it: deliver <c>invoice.paid</c> for it with
/// <see cref="FakePaymentGateway.CreateDelivery"/>), or null (a decrease, or 0 € during a free trial).
/// </param>
public sealed record FakeQuantityChange(int From, int To, string ProrationBehavior, string? InvoiceId);

/// <summary>One signed fake webhook delivery: post <see cref="Body"/> with <see cref="Signature"/> as <c>Stripe-Signature</c>.</summary>
/// <param name="Body">The raw JSON body.</param>
/// <param name="Signature">The signature header (<c>t=…,v1=…</c>, HMAC-SHA256 with <c>Billing:Fake:WebhookSecret</c>).</param>
public sealed record FakeWebhookDelivery(string Body, string Signature);

/// <summary>
/// The in-memory, deterministic <see cref="IPaymentGateway"/> for Development, tests and E2E (<c>Billing:Provider=Fake</c>).
/// Pro and Premium prices are VAT-inclusive like Stripe's: the gross amount is the region's price from
/// <see cref="PlansOptions"/>, and the VAT is worked out of it with a fixed EU table (net = gross ÷ (1 + rate); BG 20 %,
/// FI 25.5 %, DE 19 %; non-EU 0 %). Business prices are VAT-exclusive: the net amount is the price and VAT = net × rate is
/// added, or 0 % (reverse charge) when the customer has an EU VAT number and the checkout country is in the EU outside Finland
/// (<see cref="EuVatNumber.AllowsReverseCharge"/>). The numbers are kept per customer (<see cref="CustomerVatNumbers"/>) and read
/// again for every invoice and preview, like Stripe does. Unpaid invoices get a fake hosted pay URL
/// (<see cref="HostedUrlBase"/>). Nothing leaves the process. Checkout "pages" are the success URL itself; the Testing-only endpoint
/// (<c>POST /billing/fake/checkout/{id}/complete</c>) drives the outcome through <see cref="Simulate"/>, which returns
/// signed webhook deliveries that go through the real webhook handler. State is lost on restart.
/// The default webhook secret is public, so <see cref="ParseWebhook"/> rejects every delivery outside Development and Testing,
/// also when no environment is given. The API's start-up check refuses this gateway there in the first place.
/// </summary>
public sealed class FakePaymentGateway(
    BillingOptions options, PlansOptions plans, TimeProvider timeProvider, IHostEnvironment? environment = null) : IPaymentGateway
{
    private readonly bool _acceptsWebhooks =
        environment is not null && (environment.IsDevelopment() || environment.IsEnvironment("Testing"));

    /// <summary>The fake's JSON wire format (camelCase, enums as names).</summary>
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly Dictionary<string, decimal> VatRates = new(StringComparer.Ordinal)
    {
        ["AT"] = 20m, ["BE"] = 21m, ["BG"] = 20m, ["HR"] = 25m, ["CY"] = 19m, ["CZ"] = 21m, ["DK"] = 25m, ["EE"] = 24m,
        ["FI"] = 25.5m, ["FR"] = 20m, ["DE"] = 19m, ["GR"] = 24m, ["HU"] = 27m, ["IE"] = 23m, ["IT"] = 22m, ["LV"] = 21m,
        ["LT"] = 21m, ["LU"] = 17m, ["MT"] = 18m, ["NL"] = 21m, ["PL"] = 23m, ["PT"] = 23m, ["RO"] = 21m, ["SK"] = 23m,
        ["SI"] = 22m, ["ES"] = 21m, ["SE"] = 25m,
    };

    /// <summary>
    /// The billing country the fake refuses like Stripe refuses a location it cannot tax (quote and checkout throw
    /// <see cref="PaymentCountryUnsupportedException"/> → 400 <c>billing-country-unsupported</c>): <c>XX</c>, a user-assigned
    /// ISO code no real country has, so tests can drive the 400 path deterministically.
    /// </summary>
    public const string UnsupportedCountry = "XX";

    /// <summary>
    /// A VAT number in the right form that the fake refuses, like Stripe refuses one with <c>tax_id_invalid</c>
    /// (<see cref="PaymentVatNumberRejectedException"/>), so tests can drive that path. It refuses every number without the
    /// form of a member state too, but FridgeFork's own check stops those earlier.
    /// </summary>
    public const string RefusedVatNumber = "DE999999999";

    /// <summary>The fake's hosted invoice page: <c>{HostedUrlBase}{invoiceId}</c> (a reserved <c>.invalid</c> host: never reachable).</summary>
    public const string HostedUrlBase = "https://pay.fake-provider.invalid/invoice/";

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, string> _customers = [];
    private readonly Dictionary<string, BillingCustomer> _customerContacts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _customerCountries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<CustomerTaxId>> _customerTaxIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _customerVatMarkers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FakeSession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FakeSubscription> _subscriptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, InvoiceSnapshot> _invoices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<GatewayRefund>> _refunds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failNextRefund = new(StringComparer.Ordinal);
    private long _sequence;

    public PaymentProvider Provider => PaymentProvider.Fake;

    private static void RejectUnsupported(string? country)
    {
        if (string.Equals(country, UnsupportedCountry, StringComparison.OrdinalIgnoreCase))
        {
            throw new PaymentCountryUnsupportedException("The fake provider cannot bill the reserved test country XX.");
        }
    }

    /// <summary>The fixed VAT rate of a country (0 outside the EU).</summary>
    public static decimal VatRateOf(string country) => VatRates.GetValueOrDefault(country.ToUpperInvariant(), 0m);

    public Task<string> GetOrCreateCustomerAsync(BillingCustomer customer, string? knownCustomerId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(customer);
        lock (_gate)
        {
            var key = customer.OrganizationId ?? customer.UserId;
            if (!_customers.TryGetValue(key, out var id))
            {
                id = knownCustomerId ?? Next("cus_fake");
                _customers[key] = id;
            }

            // Like Stripe: an existing customer keeps its e-mail (SetOrganizationContactAsync changes it).
            _customerContacts.TryAdd(id, customer);

            // Like Stripe: the address country is set on a new customer or on one without it, never overwritten.
            if (BillingCountry.Normalize(customer.Country) is { } country)
            {
                _customerCountries.TryAdd(id, country);
            }

            return Task.FromResult(id);
        }
    }

    public Task<string?> FindOrganizationCustomerAsync(Guid organizationId, string? knownCustomerId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(knownCustomerId ?? _customers.GetValueOrDefault(organizationId));
        }
    }

    public Task<bool> SetOrganizationContactAsync(string customerId, BillingCustomer contact, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contact);
        lock (_gate)
        {
            if (contact.OrganizationId is null
                || _customerContacts.GetValueOrDefault(customerId) is not { } present || present.OrganizationId != contact.OrganizationId)
            {
                return Task.FromResult(false);
            }

            _customerContacts[customerId] = contact;
            return Task.FromResult(true);
        }
    }

    /// <summary>Whom the fake provider writes to (e-mail, user id, language), or null for an unknown customer (tests inspect it).</summary>
    public BillingCustomer? CustomerContact(string customerId)
    {
        lock (_gate)
        {
            return _customerContacts.GetValueOrDefault(customerId);
        }
    }

    public Task<CustomerVatNumber?> SetCustomerVatNumberAsync(string customerId, CustomerVatNumber? wanted, CancellationToken cancellationToken) =>
        CustomerVatNumberSync.ApplyAsync(new CustomerTaxIds(this, customerId), wanted, cancellationToken);

    /// <summary>The EU VAT numbers the fake customer has, oldest first (tests inspect them).</summary>
    public IReadOnlyList<CustomerVatNumber> CustomerVatNumbers(string customerId)
    {
        lock (_gate)
        {
            var ours = (_customerVatMarkers.GetValueOrDefault(customerId) ?? string.Empty).Split(':', ',');
            return [.. TaxIdsOf(customerId).Select(t => new CustomerVatNumber(t.Value, EnteredByCustomer: !ours.Contains(t.Value)))];
        }
    }

    private List<CustomerTaxId> TaxIdsOf(string customerId) =>
        _customerTaxIds.TryGetValue(customerId, out var list) ? list : _customerTaxIds[customerId] = [];

    /// <summary>Stores an EU VAT number (from FridgeFork, or typed on the checkout page); a wrong one is refused.</summary>
    private void AddVatNumber(string customerId, string value)
    {
        if (!EuVatNumber.IsValidInAnyMemberState(value) || value == RefusedVatNumber)
        {
            throw new PaymentVatNumberRejectedException();
        }

        TaxIdsOf(customerId).Add(new CustomerTaxId(Next("txi_fake"), CustomerVatNumberSync.VatType, value));
    }

    /// <summary>The tax ids of one fake customer.</summary>
    private sealed class CustomerTaxIds(FakePaymentGateway fake, string customerId) : ICustomerTaxIds
    {
        public Task<(IReadOnlyList<CustomerTaxId> TaxIds, string? Marker)> ReadAsync(CancellationToken cancellationToken)
        {
            lock (fake._gate)
            {
                return Task.FromResult<(IReadOnlyList<CustomerTaxId>, string?)>(
                    ([.. fake.TaxIdsOf(customerId)], fake._customerVatMarkers.GetValueOrDefault(customerId)));
            }
        }

        public Task WriteMarkerAsync(string marker, CancellationToken cancellationToken)
        {
            lock (fake._gate)
            {
                fake._customerVatMarkers[customerId] = marker;
                return Task.CompletedTask;
            }
        }

        public Task CreateAsync(string value, string attempt, CancellationToken cancellationToken)
        {
            lock (fake._gate)
            {
                fake.AddVatNumber(customerId, value);
                return Task.CompletedTask;
            }
        }

        public Task DeleteAsync(string taxIdId, CancellationToken cancellationToken)
        {
            lock (fake._gate)
            {
                fake.TaxIdsOf(customerId).RemoveAll(t => t.Id == taxIdId);
                return Task.CompletedTask;
            }
        }
    }

    /// <summary>The address country the fake customer got (<see cref="BillingCustomer.Country"/>), or null (tests inspect it).</summary>
    public string? CustomerCountry(string customerId)
    {
        lock (_gate)
        {
            return _customerCountries.GetValueOrDefault(customerId);
        }
    }

    public Task<TaxQuote> QuoteAsync(QuoteRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RejectUnsupported(request.Country);
        return Task.FromResult(Quote(request.Region, request.Tier, request.Period, request.Country));
    }

    public Task<CheckoutSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RejectUnsupported(request.Country);
        lock (_gate)
        {
            var id = Next("cs_fake");
            var expires = Now().AddMinutes(Math.Clamp(options.Stripe.CheckoutSessionMinutes, 30, 1440));
            _sessions[id] = new FakeSession(id, request, Quote(request.Region, request.Tier, request.Period, request.Country, Math.Max(1, request.Quantity)));
            var url = new Uri(request.SuccessUrl.Replace("{CHECKOUT_SESSION_ID}", id, StringComparison.Ordinal));
            return Task.FromResult(new CheckoutSession(id, url, expires));
        }
    }

    public Task<CheckoutSnapshot?> GetCheckoutAsync(string checkoutId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_sessions.TryGetValue(checkoutId, out var s) ? s.Snapshot() : null);
        }
    }

    public Task<InvoiceSnapshot?> GetInvoiceAsync(string invoiceId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_invoices.GetValueOrDefault(invoiceId));
        }
    }

    /// <summary>
    /// The next invoice: the open (failed) one when there is one, else the next period's charge at the region's price ×
    /// quantity with the VAT of the checkout country and the customer's VAT number (from the trial end during a trial). Null
    /// when the subscription is unknown, ended or cancelled.
    /// </summary>
    public Task<InvoiceSnapshot?> PreviewNextInvoiceAsync(string providerSubscriptionId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!_subscriptions.TryGetValue(providerSubscriptionId, out var sub)
                || sub.Status == ProviderSubscriptionStatus.Ended || sub.CancelAtPeriodEnd)
            {
                return Task.FromResult<InvoiceSnapshot?>(null);
            }

            if (sub.OpenInvoiceId is { } open && _invoices.TryGetValue(open, out var openInvoice))
            {
                return Task.FromResult<InvoiceSnapshot?>(openInvoice);
            }

            var start = sub.PeriodEnd;
            var quote = QuoteFor(sub, sub.Quantity);
            return Task.FromResult<InvoiceSnapshot?>(new InvoiceSnapshot(
                "upcoming_" + sub.Id, sub.Id, sub.CustomerId, Paid: false, null, null, start, Advance(start, sub.Period),
                quote.AmountNet, quote.Vat, quote.AmountGross, quote.Currency, null));
        }
    }

    /// <summary>Every quantity change of a fake subscription, oldest first (tests).</summary>
    public IReadOnlyList<FakeQuantityChange> QuantityChanges(string providerSubscriptionId)
    {
        lock (_gate)
        {
            return _subscriptions.TryGetValue(providerSubscriptionId, out var sub) ? [.. sub.QuantityChanges] : [];
        }
    }

    public Task<SubscriptionSnapshot?> GetSubscriptionAsync(string providerSubscriptionId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_subscriptions.TryGetValue(providerSubscriptionId, out var s) ? s.Snapshot() : null);
        }
    }

    public Task<SubscriptionSnapshot> CancelAtPeriodEndAsync(string providerSubscriptionId, CancellationToken cancellationToken) =>
        Change(providerSubscriptionId, s =>
        {
            s.CancelAtPeriodEnd = true;
            s.CanceledAt ??= Now();
        });

    public Task<SubscriptionSnapshot> ResumeAsync(string providerSubscriptionId, CancellationToken cancellationToken) =>
        Change(providerSubscriptionId, s =>
        {
            s.CancelAtPeriodEnd = false;
            s.CanceledAt = null;
        });

    public Task<SubscriptionSnapshot> CancelNowAsync(string providerSubscriptionId, CancellationToken cancellationToken) =>
        Change(providerSubscriptionId, s =>
        {
            s.Status = ProviderSubscriptionStatus.Ended;
            s.CanceledAt ??= Now();
            s.EndedAt = Now();
        });

    public Task<SubscriptionSnapshot> ChangeTierAsync(
        string providerSubscriptionId, BillingTier tier, BillingPeriod period, CancellationToken cancellationToken) =>
        Change(providerSubscriptionId, s =>
        {
            s.Tier = tier;
            s.Period = period;
        });

    /// <summary>
    /// Like Stripe (decision K): more kitchens → <c>always_invoice</c>: a paid invoice for the prorated difference (the rest
    /// of the current period; none during a free trial, where it is 0 €), recorded in <see cref="QuantityChanges"/> (no
    /// webhook is sent); fewer → <c>create_prorations</c> (a credit on the next invoice, nothing now).
    /// </summary>
    public Task<SubscriptionSnapshot> SetQuantityAsync(string providerSubscriptionId, int quantity, CancellationToken cancellationToken) =>
        Change(providerSubscriptionId, s =>
        {
            var target = Math.Max(1, quantity);
            if (target == s.Quantity)
            {
                return;
            }

            var behavior = StripePaymentGateway.ProrationBehaviorFor(s.Quantity, target);
            string? invoiceId = null;
            if (target > s.Quantity && s.Status != ProviderSubscriptionStatus.Trialing)
            {
                var now = Now();
                var length = (s.PeriodEnd - s.PeriodStart).Ticks;
                var fraction = length > 0 && s.PeriodEnd > now ? Math.Clamp((decimal)(s.PeriodEnd - now).Ticks / length, 0m, 1m) : 0m;
                var full = QuoteFor(s, target - s.Quantity);
                var net = Math.Round(full.AmountNet * fraction, 2, MidpointRounding.AwayFromZero);
                if (net > 0m)
                {
                    var vat = Math.Round(net * full.VatRatePercent / 100m, 2, MidpointRounding.AwayFromZero);
                    var invoice = new InvoiceSnapshot(
                        Next("in_fake"), s.Id, s.CustomerId, Paid: true, Next("pi_fake"), PaymentMethodType.Card,
                        now, s.PeriodEnd, net, vat, net + vat, plans.Currency.ToUpperInvariant(), now);
                    invoice = invoice with { HostedUrl = HostedUrlBase + invoice.InvoiceId };
                    _invoices[invoice.InvoiceId] = invoice;
                    invoiceId = invoice.InvoiceId;
                }
            }

            s.QuantityChanges.Add(new FakeQuantityChange(s.Quantity, target, behavior, invoiceId));
            s.Quantity = target;
        });

    public Task<GatewayRefund> RefundAsync(string paymentRef, decimal amount, string currency, Guid refundId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var list = _refunds.TryGetValue(paymentRef, out var existing) ? existing : _refunds[paymentRef] = [];
            if (list.FirstOrDefault(r => r.RefundId == refundId) is { } again)
            {
                return Task.FromResult(again); // idempotent by refund id
            }

            var status = _failNextRefund.Remove(paymentRef) ? RefundStatus.Failed : RefundStatus.Succeeded;
            var refund = new GatewayRefund(Next("re_fake"), paymentRef, amount, currency.ToUpperInvariant(), status, refundId);
            list.Add(refund);
            return Task.FromResult(refund);
        }
    }

    public Task<IReadOnlyList<GatewayRefund>> ListRefundsAsync(string paymentRef, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<GatewayRefund>>(_refunds.TryGetValue(paymentRef, out var list) ? [.. list] : []);
        }
    }

    public PaymentEvent ParseWebhook(string body, string? signature)
    {
        if (!_acceptsWebhooks)
        {
            throw new WebhookSignatureException("The fake payment gateway accepts webhooks in Development and Testing only.");
        }

        if (string.IsNullOrEmpty(body) || !Verify(body, signature))
        {
            throw new WebhookSignatureException();
        }

        FakeEventBody? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<FakeEventBody>(body, Json);
        }
        catch (JsonException ex)
        {
            throw new WebhookSignatureException("The fake webhook body is not valid JSON.", ex);
        }

        if (parsed is null || string.IsNullOrEmpty(parsed.Id) || string.IsNullOrEmpty(parsed.Type))
        {
            throw new WebhookSignatureException("The fake webhook body has no id or type.");
        }

        return new PaymentEvent(
            parsed.Id,
            parsed.Type,
            StripePaymentGateway.KindOf(parsed.Type),
            parsed.ObjectId,
            parsed.PaymentRef,
            parsed.ConsentId,
            DateTimeOffset.FromUnixTimeSeconds(parsed.Created).UtcDateTime,
            parsed.CustomerId);
    }

    // ------------------------------------------------------------------ Simulation (Testing only)

    /// <summary>
    /// Moves a checkout through <paramref name="outcome"/> and returns the webhook deliveries Stripe would send, in order.
    /// Throws <see cref="KeyNotFoundException"/> for an unknown checkout and <see cref="InvalidOperationException"/> for an
    /// outcome that does not fit its state (e.g. <see cref="FakeCheckoutOutcome.Renew"/> on a prepaid year).
    /// </summary>
    /// <param name="checkoutId">The fake checkout.</param>
    /// <param name="outcome">What happens to it.</param>
    /// <param name="vatNumber">
    /// What the buyer types in the page's VAT number field before finishing, or null (the field left empty). Like Stripe's page
    /// it exists in an open Business checkout whose customer has no tax id yet, and a wrong number does not get through:
    /// otherwise <see cref="InvalidOperationException"/>, and nothing happens.
    /// </param>
    public IReadOnlyList<FakeWebhookDelivery> Simulate(string checkoutId, FakeCheckoutOutcome outcome, string? vatNumber = null)
    {
        lock (_gate)
        {
            var session = _sessions.TryGetValue(checkoutId, out var s) ? s : throw new KeyNotFoundException("Unknown fake checkout.");
            if (EuVatNumber.Normalize(vatNumber) is { } typed)
            {
                TypeVatNumber(session, outcome, typed);
            }

            var events = new List<FakeEventBody>();
            var now = Now();
            switch (outcome)
            {
                case FakeCheckoutOutcome.Paid:
                    Complete(session, now, paid: true, events);
                    break;
                case FakeCheckoutOutcome.Pending:
                    Complete(session, now, paid: false, events);
                    break;
                case FakeCheckoutOutcome.AsyncSucceeded:
                    RequireCompleted(session);
                    session.Paid = true;
                    events.Add(Event("checkout.session.async_payment_succeeded", session.Id, now));
                    PayFirst(session, now, events);
                    break;
                case FakeCheckoutOutcome.AsyncFailed:
                    RequireCompleted(session);
                    events.Add(Event("checkout.session.async_payment_failed", session.Id, now));
                    if (session.SubscriptionId is { } failedSub && _subscriptions.TryGetValue(failedSub, out var failed))
                    {
                        failed.Status = ProviderSubscriptionStatus.Ended;
                        failed.EndedAt = now;
                        events.Add(Event("customer.subscription.deleted", failedSub, now));
                    }

                    break;
                case FakeCheckoutOutcome.Renew:
                    Renew(session, now, events);
                    break;
                case FakeCheckoutOutcome.End:
                    var sub = RequireSubscription(session);
                    sub.Status = ProviderSubscriptionStatus.Ended;
                    sub.EndedAt = now;
                    events.Add(Event("customer.subscription.deleted", sub.Id, now));
                    break;
                case FakeCheckoutOutcome.TrialWillEnd:
                    var trialing = RequireTrialing(session);
                    events.Add(Event("customer.subscription.trial_will_end", trialing.Id, now));
                    break;
                case FakeCheckoutOutcome.TrialEnd:
                    var ending = RequireTrialing(session);
                    if (ending.CancelAtPeriodEnd)
                    {
                        ending.Status = ProviderSubscriptionStatus.Ended;
                        ending.EndedAt = now;
                        events.Add(Event("customer.subscription.deleted", ending.Id, now));
                    }
                    else
                    {
                        Renew(session, now, events);
                    }

                    break;
                case FakeCheckoutOutcome.PaymentFailed:
                    FailPayment(session, now, events);
                    break;
                case FakeCheckoutOutcome.FailNextRefund:
                    if (session.PaymentRef is { } prepaidRef)
                    {
                        _failNextRefund.Add(prepaidRef);
                    }

                    foreach (var invoice in _invoices.Values.Where(i => i.ProviderSubscriptionId == session.SubscriptionId && i.PaymentRef is not null))
                    {
                        _failNextRefund.Add(invoice.PaymentRef!);
                    }

                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(outcome));
            }

            return [.. events.Select(Deliver)];
        }
    }

    /// <summary>
    /// A signed delivery of an arbitrary fake event (tests: replays, refunds, tampered bodies). Like every delivery it names the
    /// customer of its object when the fake knows the object (never for <c>refund.*</c>, as at Stripe).
    /// </summary>
    public FakeWebhookDelivery CreateDelivery(string eventId, string type, string? objectId, string? paymentRef = null, Guid? consentId = null) =>
        Deliver(new FakeEventBody(eventId, type, timeProvider.GetUtcNow().ToUnixTimeSeconds(), objectId, paymentRef, consentId));

    /// <summary>The <c>Stripe-Signature</c>-style header for <paramref name="body"/>: <c>t={unix},v1={hex HMAC-SHA256(secret, "t.body")}</c>.</summary>
    public static string Sign(string body, string secret, long timestamp)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(secret);
        var payload = timestamp.ToString(CultureInfo.InvariantCulture) + "." + body;
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload));
        return $"t={timestamp.ToString(CultureInfo.InvariantCulture)},v1={Convert.ToHexStringLower(mac)}";
    }

    private bool Verify(string body, string? signature)
    {
        if (string.IsNullOrEmpty(signature))
        {
            return false;
        }

        var parts = signature.Split(',', StringSplitOptions.TrimEntries)
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2)
            .ToLookup(p => p[0], p => p[1], StringComparer.Ordinal);
        if (!long.TryParse(parts["t"].FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var timestamp))
        {
            return false;
        }

        var age = Math.Abs(timeProvider.GetUtcNow().ToUnixTimeSeconds() - timestamp);
        if (age > Math.Max(1, options.Stripe.WebhookToleranceSeconds))
        {
            return false;
        }

        var expected = Encoding.ASCII.GetBytes(Sign(body, options.Fake.WebhookSecret, timestamp).Split("v1=")[1]);
        return parts["v1"].Any(v => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(v), expected));
    }

    private FakeWebhookDelivery Deliver(FakeEventBody body)
    {
        var json = JsonSerializer.Serialize(body with { CustomerId = CustomerOf(body) }, Json);
        return new FakeWebhookDelivery(json, Sign(json, options.Fake.WebhookSecret, timeProvider.GetUtcNow().ToUnixTimeSeconds()));
    }

    /// <summary>The customer of the session, subscription, invoice or payment the event names, or null.</summary>
    private string? CustomerOf(FakeEventBody body)
    {
        if (body.ObjectId is not { } id || body.Type.StartsWith("refund.", StringComparison.Ordinal))
        {
            return null;
        }

        lock (_gate)
        {
            if (_sessions.TryGetValue(id, out var session))
            {
                return session.Request.CustomerId;
            }

            if (_subscriptions.TryGetValue(id, out var subscription))
            {
                return subscription.CustomerId;
            }

            var paymentRef = body.PaymentRef ?? id;
            var invoice = _invoices.GetValueOrDefault(id) ?? _invoices.Values.FirstOrDefault(i => i.PaymentRef == paymentRef);
            return invoice is not null
                ? invoice.CustomerId
                    ?? (invoice.ProviderSubscriptionId is { } subId ? _subscriptions.GetValueOrDefault(subId)?.CustomerId : null)
                : _sessions.Values.FirstOrDefault(s => s.PaymentRef == paymentRef)?.Request.CustomerId;
        }
    }

    /// <summary>The VAT number field of the fake checkout page.</summary>
    private void TypeVatNumber(FakeSession session, FakeCheckoutOutcome outcome, string vatNumber)
    {
        if (session.Completed || session.Request.Tier != BillingTier.Business
            || outcome is not (FakeCheckoutOutcome.Paid or FakeCheckoutOutcome.Pending)
            || TaxIdsOf(session.Request.CustomerId).Count > 0)
        {
            throw new InvalidOperationException("The fake checkout page shows no VAT number field.");
        }

        try
        {
            AddVatNumber(session.Request.CustomerId, vatNumber);
        }
        catch (PaymentVatNumberRejectedException ex)
        {
            throw new InvalidOperationException("The fake checkout page refuses this VAT number.", ex);
        }
    }

    private void Complete(FakeSession session, DateTime now, bool paid, List<FakeEventBody> events)
    {
        if (session.Completed)
        {
            throw new InvalidOperationException("The fake checkout is already completed.");
        }

        session.Completed = true;
        session.Paid = paid;
        session.CompletedAt = now;
        session.MethodType = session.Request.MethodGroup == PaymentMethodGroup.Prepaid
            ? paid ? PaymentMethodType.MobilePay : PaymentMethodType.BankTransfer
            : paid ? PaymentMethodType.Card : PaymentMethodType.SepaDebit;

        if (session.Request.MethodGroup == PaymentMethodGroup.AutoRenew)
        {
            DateTime? trial = session.Request.TrialDays is int days && days > 0 ? now.AddDays(days) : null;
            var sub = new FakeSubscription(Next("sub_fake"), session.Request.CustomerId, session.Request.Metadata)
            {
                Tier = session.Request.Tier,
                Period = session.Request.Period,
                Region = session.Request.Region,
                Country = session.Request.Country,
                Quantity = Math.Max(1, session.Request.Quantity),
                Status = trial is not null ? ProviderSubscriptionStatus.Trialing
                    : paid ? ProviderSubscriptionStatus.Active : ProviderSubscriptionStatus.Incomplete,
                PeriodStart = now,
                PeriodEnd = trial ?? Advance(now, session.Request.Period),
                TrialEnd = trial,
            };
            _subscriptions[sub.Id] = sub;
            session.SubscriptionId = sub.Id;
        }

        events.Add(Event("checkout.session.completed", session.Id, now));
        if (session.SubscriptionId is { } createdId && _subscriptions[createdId].TrialEnd is not null)
        {
            events.Add(Event("customer.subscription.created", createdId, now)); // a trial grants access from here
        }

        if (paid)
        {
            PayFirst(session, now, events);
        }
    }

    /// <summary>The first payment: the prepaid amount, or the first subscription invoice (0 € while a free trial runs).</summary>
    private void PayFirst(FakeSession session, DateTime now, List<FakeEventBody> events)
    {
        if (session.Request.MethodGroup == PaymentMethodGroup.Prepaid)
        {
            session.PaymentRef ??= Next("pi_fake");
            events.Add(Event("payment_intent.succeeded", session.PaymentRef, now, session.PaymentRef, session.Request.Metadata.ConsentId));
            return;
        }

        var sub = RequireSubscription(session);
        if (sub.TrialEnd is not null)
        {
            AddInvoice(sub, sub.PeriodStart, sub.PeriodEnd, 0m, 0m, now, events);
            return;
        }

        sub.Status = ProviderSubscriptionStatus.Active;
        var quote = QuoteFor(sub, sub.Quantity);
        AddInvoice(sub, sub.PeriodStart, sub.PeriodEnd, quote.AmountNet, quote.Vat, now, events);
    }

    private void Renew(FakeSession session, DateTime now, List<FakeEventBody> events)
    {
        if (session.Request.MethodGroup != PaymentMethodGroup.AutoRenew)
        {
            throw new InvalidOperationException("A prepaid year does not renew.");
        }

        var sub = RequireSubscription(session);
        if (sub.Status == ProviderSubscriptionStatus.Ended)
        {
            throw new InvalidOperationException("The fake subscription has ended.");
        }

        if (sub.OpenInvoiceId is { } openId && _invoices.TryGetValue(openId, out var open))
        {
            // A retry (or the customer on the hosted page) finally pays the failed invoice; its period is already current.
            _invoices[openId] = open with { Paid = true, PaymentRef = Next("pi_fake"), MethodType = PaymentMethodType.Card, PaidAt = now };
            sub.OpenInvoiceId = null;
            sub.Status = ProviderSubscriptionStatus.Active;
            events.Add(Event("invoice.paid", openId, now));
            events.Add(Event("customer.subscription.updated", sub.Id, now));
            return;
        }

        var start = sub.PeriodEnd;
        var end = Advance(start, sub.Period);
        sub.PeriodStart = start;
        sub.PeriodEnd = end;
        sub.TrialEnd = null;
        sub.Status = ProviderSubscriptionStatus.Active;
        var quote = QuoteFor(sub, sub.Quantity);
        AddInvoice(sub, start, end, quote.AmountNet, quote.Vat, now, events);
        events.Add(Event("customer.subscription.updated", sub.Id, now));
    }

    /// <summary>
    /// The next charge fails: the first time the next period's invoice is opened unpaid (the period moves on, as Stripe's
    /// does, and the subscription is past due); a repeat is a retry of the same invoice.
    /// </summary>
    private void FailPayment(FakeSession session, DateTime now, List<FakeEventBody> events)
    {
        if (session.Request.MethodGroup != PaymentMethodGroup.AutoRenew)
        {
            throw new InvalidOperationException("A prepaid year has no renewal to fail.");
        }

        var sub = RequireSubscription(session);
        if (sub.Status == ProviderSubscriptionStatus.Ended)
        {
            throw new InvalidOperationException("The fake subscription has ended.");
        }

        if (sub.OpenInvoiceId is null)
        {
            var start = sub.PeriodEnd;
            var end = Advance(start, sub.Period);
            var quote = QuoteFor(sub, sub.Quantity);
            var id = Next("in_fake");
            _invoices[id] = new InvoiceSnapshot(
                id, sub.Id, sub.CustomerId, Paid: false, null, null, start, end,
                quote.AmountNet, quote.Vat, quote.AmountGross, quote.Currency, null, HostedUrlBase + id);
            sub.OpenInvoiceId = id;
            sub.PeriodStart = start;
            sub.PeriodEnd = end;
            sub.TrialEnd = null;
        }

        sub.Status = ProviderSubscriptionStatus.PastDue;
        events.Add(Event("invoice.payment_failed", sub.OpenInvoiceId!, now));
        events.Add(Event("customer.subscription.updated", sub.Id, now));
    }

    private void AddInvoice(FakeSubscription sub, DateTime start, DateTime end, decimal net, decimal vat, DateTime now, List<FakeEventBody> events)
    {
        var gross = net + vat;
        var invoiceId = Next("in_fake");
        var invoice = new InvoiceSnapshot(
            invoiceId,
            sub.Id,
            sub.CustomerId,
            Paid: true,
            gross > 0m ? Next("pi_fake") : null,
            gross > 0m ? PaymentMethodType.Card : null,
            start,
            end,
            net,
            vat,
            gross,
            plans.Currency.ToUpperInvariant(),
            now,
            HostedUrlBase + invoiceId);
        _invoices[invoice.InvoiceId] = invoice;
        events.Add(Event("invoice.paid", invoice.InvoiceId, now));
    }

    /// <summary>
    /// The VAT-inclusive quote: gross = the region's price (2 decimals), net = round(gross ÷ (1 + rate ÷ 100), 2) half away
    /// from zero, VAT = gross − net (BG €2.99 → €0.50 VAT; FI €4.99 → €1.01; DE €4.99 → €0.80).
    /// </summary>
    internal static TaxQuote InclusiveQuote(decimal gross, decimal ratePercent, string currency)
    {
        var amount = Math.Round(gross, 2, MidpointRounding.AwayFromZero);
        var net = Math.Round(amount * 100m / (100m + ratePercent), 2, MidpointRounding.AwayFromZero);
        return new TaxQuote(net, amount - net, amount, ratePercent, currency.ToUpperInvariant());
    }

    /// <summary>
    /// The VAT-exclusive (Business) quote: net = the listed price (2 decimals), VAT = round(net × rate ÷ 100, 2) half away
    /// from zero, gross = net + VAT (FI €999 → €254.75 VAT, €1,253.75).
    /// </summary>
    internal static TaxQuote ExclusiveQuote(decimal net, decimal ratePercent, string currency)
    {
        var amount = Math.Round(net, 2, MidpointRounding.AwayFromZero);
        var vat = Math.Round(amount * ratePercent / 100m, 2, MidpointRounding.AwayFromZero);
        return new TaxQuote(amount, vat, amount + vat, ratePercent, currency.ToUpperInvariant());
    }

    private TaxQuote Quote(PriceRegion region, BillingTier tier, BillingPeriod period, string country, int quantity = 1, bool reverseCharge = false)
    {
        var listed = plans.PricesFor(region).For(tier, period) * Math.Max(1, quantity);
        return BillingPlans.PriceIncludesVat(tier)
            ? InclusiveQuote(listed, VatRateOf(country), plans.Currency)
            : ExclusiveQuote(listed, reverseCharge ? 0m : VatRateOf(country), plans.Currency);
    }

    /// <summary>What a subscription's invoice costs now: the customer's VAT number of this moment decides on reverse charge.</summary>
    private TaxQuote QuoteFor(FakeSubscription sub, int quantity) =>
        Quote(sub.Region, sub.Tier, sub.Period, sub.Country, quantity,
            reverseCharge: EuVatNumber.AllowsReverseCharge(sub.Country) && TaxIdsOf(sub.CustomerId).Count > 0);

    private Task<SubscriptionSnapshot> Change(string id, Action<FakeSubscription> change)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new PaymentProviderException("Unknown fake subscription.");
            }

            if (!_subscriptions.TryGetValue(id, out var sub))
            {
                // The fake forgets everything on restart, but stored (or E2E-seeded) subscription rows survive it: adopt an
                // id it does not know as a running subscription, so cancel / resume / withdraw keep working.
                var now = Now();
                sub = new FakeSubscription(id, "cus_fake_adopted", new CheckoutMetadata(Guid.Empty, Guid.Empty, BillingTier.Pro, BillingPeriod.Monthly, true))
                {
                    Tier = BillingTier.Pro,
                    Period = BillingPeriod.Monthly,
                    Status = ProviderSubscriptionStatus.Active,
                    PeriodStart = now,
                    PeriodEnd = now.AddMonths(1),
                };
                _subscriptions[id] = sub;
            }

            change(sub);
            return Task.FromResult(sub.Snapshot());
        }
    }

    private FakeSubscription RequireTrialing(FakeSession session)
    {
        var sub = RequireSubscription(session);
        return sub.Status == ProviderSubscriptionStatus.Trialing
            ? sub
            : throw new InvalidOperationException("The fake subscription is not in a free trial.");
    }

    private FakeSubscription RequireSubscription(FakeSession session) =>
        session.SubscriptionId is { } id && _subscriptions.TryGetValue(id, out var sub)
            ? sub
            : throw new InvalidOperationException("The fake checkout has no subscription.");

    private static void RequireCompleted(FakeSession session)
    {
        if (!session.Completed || session.Paid)
        {
            throw new InvalidOperationException("Only a completed, unpaid (pending) fake checkout can get an async result.");
        }
    }

    private static DateTime Advance(DateTime from, BillingPeriod period) => period == BillingPeriod.Yearly ? from.AddYears(1) : from.AddMonths(1);

    private FakeEventBody Event(string type, string objectId, DateTime now, string? paymentRef = null, Guid? consentId = null) =>
        new(Next("evt_fake"), type, new DateTimeOffset(now, TimeSpan.Zero).ToUnixTimeSeconds(), objectId, paymentRef, consentId);

    private DateTime Now() => timeProvider.GetUtcNow().UtcDateTime;

    private string Next(string prefix) => prefix + "_" + Interlocked.Increment(ref _sequence).ToString("D6", CultureInfo.InvariantCulture)
        + Guid.NewGuid().ToString("N")[..8];

    /// <summary>The fake webhook JSON body.</summary>
    internal sealed record FakeEventBody(
        string Id, string Type, long Created, string? ObjectId, string? PaymentRef, Guid? ConsentId, string? CustomerId = null);

    private sealed class FakeSession(string id, CheckoutRequest request, TaxQuote quote)
    {
        public string Id { get; } = id;

        public CheckoutRequest Request { get; } = request;

        public TaxQuote Quote { get; } = quote;

        public bool Completed { get; set; }

        public bool Paid { get; set; }

        public DateTime? CompletedAt { get; set; }

        public string? SubscriptionId { get; set; }

        public string? PaymentRef { get; set; }

        public PaymentMethodType? MethodType { get; set; }

        public CheckoutSnapshot Snapshot()
        {
            var prepaid = Request.MethodGroup == PaymentMethodGroup.Prepaid;
            return new CheckoutSnapshot(
                Id,
                prepaid ? RenewalMode.Prepaid : RenewalMode.AutoRenew,
                Completed,
                Paid,
                Request.CustomerId,
                SubscriptionId,
                prepaid ? PaymentRef : null,
                MethodType,
                Request.Metadata,
                prepaid ? Quote.AmountNet : null,
                prepaid ? Quote.Vat : null,
                prepaid ? Quote.AmountGross : null,
                Quote.Currency,
                CompletedAt);
        }
    }

    private sealed class FakeSubscription(string id, string customerId, CheckoutMetadata metadata)
    {
        public string Id { get; } = id;

        public string CustomerId { get; } = customerId;

        public CheckoutMetadata Metadata { get; } = metadata;

        public BillingTier Tier { get; set; }

        public BillingPeriod Period { get; set; }

        public PriceRegion Region { get; set; }

        /// <summary>The item quantity (Business: kitchens).</summary>
        public int Quantity { get; set; } = 1;

        /// <summary>The billing country of the checkout (the VAT of renewals).</summary>
        public string Country { get; set; } = "FI";

        public ProviderSubscriptionStatus Status { get; set; }

        public bool CancelAtPeriodEnd { get; set; }

        public DateTime PeriodStart { get; set; }

        public DateTime PeriodEnd { get; set; }

        public DateTime? TrialEnd { get; set; }

        public DateTime? CanceledAt { get; set; }

        public DateTime? EndedAt { get; set; }

        /// <summary>The failed (open) invoice the provider is retrying, or null.</summary>
        public string? OpenInvoiceId { get; set; }

        /// <summary>The quantity changes, oldest first.</summary>
        public List<FakeQuantityChange> QuantityChanges { get; } = [];

        public SubscriptionSnapshot Snapshot() => new(
            Id, CustomerId, Status, CancelAtPeriodEnd, PeriodStart, PeriodEnd, TrialEnd, CanceledAt, EndedAt, Tier, Period, Metadata, Region, Quantity);
    }
}

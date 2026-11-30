using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Billing;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;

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

    /// <summary>Auto-renew: the next period is charged (or, after a deferred start, the trial ends and the first charge happens).</summary>
    Renew = 4,

    /// <summary>Auto-renew: the subscription ends now (as at the end of a cancelled period).</summary>
    End = 5,

    /// <summary>The next refund of this checkout's payments fails (bank-transfer refunds without bank details, ...).</summary>
    FailNextRefund = 6,
}

/// <summary>One signed fake webhook delivery: post <see cref="Body"/> with <see cref="Signature"/> as <c>Stripe-Signature</c>.</summary>
/// <param name="Body">The raw JSON body.</param>
/// <param name="Signature">The signature header (<c>t=…,v1=…</c>, HMAC-SHA256 with <c>Billing:Fake:WebhookSecret</c>).</param>
public sealed record FakeWebhookDelivery(string Body, string Signature);

/// <summary>
/// The in-memory, deterministic <see cref="IPaymentGateway"/> for Development, tests and E2E (<c>Billing:Provider=Fake</c>).
/// Prices come from <see cref="PlansOptions"/> (net), VAT from a fixed EU table (FI 25.5 %; non-EU 0 %). Nothing leaves
/// the process. Checkout "pages" are the success URL itself; the Testing-only endpoint
/// (<c>POST /billing/fake/checkout/{id}/complete</c>) drives the outcome through <see cref="Simulate"/>, which returns
/// signed webhook deliveries that go through the real webhook handler. State is lost on restart.
/// </summary>
public sealed class FakePaymentGateway(BillingOptions options, PlansOptions plans, TimeProvider timeProvider) : IPaymentGateway
{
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

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, string> _customers = [];
    private readonly Dictionary<string, FakeSession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FakeSubscription> _subscriptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, InvoiceSnapshot> _invoices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<GatewayRefund>> _refunds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failNextRefund = new(StringComparer.Ordinal);
    private long _sequence;

    public PaymentProvider Provider => PaymentProvider.Fake;

    /// <summary>The fixed VAT rate of a country (0 outside the EU).</summary>
    public static decimal VatRateOf(string country) => VatRates.GetValueOrDefault(country.ToUpperInvariant(), 0m);

    public Task<string> GetOrCreateCustomerAsync(BillingCustomer customer, string? knownCustomerId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(customer);
        lock (_gate)
        {
            if (!_customers.TryGetValue(customer.UserId, out var id))
            {
                id = knownCustomerId ?? Next("cus_fake");
                _customers[customer.UserId] = id;
            }

            return Task.FromResult(id);
        }
    }

    public Task<TaxQuote> QuoteAsync(QuoteRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult(Quote(request.Tier, request.Period, request.Country));
    }

    public Task<CheckoutSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_gate)
        {
            var id = Next("cs_fake");
            var expires = Now().AddMinutes(Math.Clamp(options.Stripe.CheckoutSessionMinutes, 30, 1440));
            _sessions[id] = new FakeSession(id, request, Quote(request.Tier, request.Period, request.Country));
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
            DateTimeOffset.FromUnixTimeSeconds(parsed.Created).UtcDateTime);
    }

    // ------------------------------------------------------------------ Simulation (Testing only)

    /// <summary>
    /// Moves a checkout through <paramref name="outcome"/> and returns the webhook deliveries Stripe would send, in order.
    /// Throws <see cref="KeyNotFoundException"/> for an unknown checkout and <see cref="InvalidOperationException"/> for an
    /// outcome that does not fit its state (e.g. <see cref="FakeCheckoutOutcome.Renew"/> on a prepaid year).
    /// </summary>
    public IReadOnlyList<FakeWebhookDelivery> Simulate(string checkoutId, FakeCheckoutOutcome outcome)
    {
        lock (_gate)
        {
            var session = _sessions.TryGetValue(checkoutId, out var s) ? s : throw new KeyNotFoundException("Unknown fake checkout.");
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

    /// <summary>A signed delivery of an arbitrary fake event (tests: replays, refunds, tampered bodies).</summary>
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
        var json = JsonSerializer.Serialize(body, Json);
        return new FakeWebhookDelivery(json, Sign(json, options.Fake.WebhookSecret, timeProvider.GetUtcNow().ToUnixTimeSeconds()));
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
            var trial = session.Request.TrialEndsAt;
            var sub = new FakeSubscription(Next("sub_fake"), session.Request.CustomerId, session.Request.Metadata)
            {
                Tier = session.Request.Tier,
                Period = session.Request.Period,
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
        if (paid)
        {
            PayFirst(session, now, events);
        }
    }

    /// <summary>The first payment: the prepaid amount, or the first subscription invoice (0 € while a deferred-start trial runs).</summary>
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
        AddInvoice(sub, sub.PeriodStart, sub.PeriodEnd, session.Quote.AmountNet, session.Quote.Vat, now, events);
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

        var start = sub.PeriodEnd;
        var end = Advance(start, sub.Period);
        sub.PeriodStart = start;
        sub.PeriodEnd = end;
        sub.TrialEnd = null;
        sub.Status = ProviderSubscriptionStatus.Active;
        var quote = Quote(sub.Tier, sub.Period, "FI");
        AddInvoice(sub, start, end, quote.AmountNet, quote.Vat, now, events);
        events.Add(Event("customer.subscription.updated", sub.Id, now));
    }

    private void AddInvoice(FakeSubscription sub, DateTime start, DateTime end, decimal net, decimal vat, DateTime now, List<FakeEventBody> events)
    {
        var gross = net + vat;
        var invoice = new InvoiceSnapshot(
            Next("in_fake"),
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
            now);
        _invoices[invoice.InvoiceId] = invoice;
        events.Add(Event("invoice.paid", invoice.InvoiceId, now));
    }

    private TaxQuote Quote(BillingTier tier, BillingPeriod period, string country)
    {
        var prices = GetPlansHandler.Compute(plans);
        var net = (tier, period) switch
        {
            (BillingTier.Pro, BillingPeriod.Monthly) => prices.ProMonthly.Price,
            (BillingTier.Pro, _) => prices.ProYearly.Price,
            (BillingTier.Premium, BillingPeriod.Monthly) => prices.PremiumMonthly.Price,
            _ => prices.PremiumYearly.Price,
        };
        var rate = VatRateOf(country);
        var vat = Math.Round(net * rate / 100m, 2, MidpointRounding.AwayFromZero);
        return new TaxQuote(net, vat, net + vat, rate, plans.Currency.ToUpperInvariant());
    }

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
    internal sealed record FakeEventBody(string Id, string Type, long Created, string? ObjectId, string? PaymentRef, Guid? ConsentId);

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

        public ProviderSubscriptionStatus Status { get; set; }

        public bool CancelAtPeriodEnd { get; set; }

        public DateTime PeriodStart { get; set; }

        public DateTime PeriodEnd { get; set; }

        public DateTime? TrialEnd { get; set; }

        public DateTime? CanceledAt { get; set; }

        public DateTime? EndedAt { get; set; }

        public SubscriptionSnapshot Snapshot() => new(
            Id, CustomerId, Status, CancelAtPeriodEnd, PeriodStart, PeriodEnd, TrialEnd, CanceledAt, EndedAt, Tier, Period, Metadata);
    }
}

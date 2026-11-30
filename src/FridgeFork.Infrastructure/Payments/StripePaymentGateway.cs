using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.Extensions.Logging;
using Stripe;
using Stripe.Checkout;

namespace FridgeFork.Infrastructure.Payments;

/// <summary>
/// <see cref="IPaymentGateway"/> over Stripe Billing (Stripe.net; the SDK pins the API version, see
/// <see cref="StripeConfiguration.ApiVersion"/>). The client is created on first use, so building the container (the
/// build-time OpenAPI run) needs no key and makes no call.
/// <list type="bullet">
/// <item>Prices are found by <b>lookup key</b> (<c>Billing:Stripe:LookupKeys:*</c>) and cached.</item>
/// <item>Every Checkout session passes <c>managed_payments[enabled]=false</c> (the account has Managed Payments on by
/// default), <c>allowed_payment_method_types</c> (the old <c>payment_method_types</c> is gone), automatic tax, a required
/// billing address, and the FridgeFork metadata. Subscriptions use <c>billing_mode=flexible</c>.</item>
/// <item>Bank transfer is <c>customer_balance</c> with <c>eu_bank_transfer[country]</c> = <c>Billing:Stripe:BankTransferCountry</c>.</item>
/// <item>Stripe errors become <see cref="PaymentProviderException"/> with the Stripe error type and code only; tax set-up
/// errors (Stripe Tax not activated) become <see cref="PaymentTaxNotConfiguredException"/> (503 <c>tax-not-configured</c>),
/// never an untaxed price.</item>
/// </list>
/// </summary>
public sealed partial class StripePaymentGateway(BillingOptions options, TimeProvider timeProvider, ILogger<StripePaymentGateway> logger)
    : IPaymentGateway, IDisposable
{
    internal const string UserIdKey = "fridgefork_user_id";
    internal const string ConsentIdKey = "fridgefork_consent_id";
    internal const string TierKey = "fridgefork_tier";
    internal const string PeriodKey = "fridgefork_period";
    internal const string StartNowKey = "fridgefork_start_now";
    internal const string RefundIdKey = "fridgefork_refund_id";

    private readonly ConcurrentDictionary<string, Price> _prices = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _priceLoad = new(1, 1);
    private StripeClient? _client;

    public PaymentProvider Provider => PaymentProvider.Stripe;

    /// <summary>Created on first use (never at start-up); a race may build two clients, which is harmless.</summary>
    private StripeClient Client => LazyInitializer.EnsureInitialized(ref _client, () => CreateClient(options));

    private StripeLookupKeys Keys => options.Stripe.LookupKeys;

    public async Task<string> GetOrCreateCustomerAsync(BillingCustomer customer, string? knownCustomerId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(customer);
        return await CallAsync(async () =>
        {
            if (!string.IsNullOrEmpty(knownCustomerId))
            {
                try
                {
                    var known = await Client.V1.Customers.GetAsync(knownCustomerId, cancellationToken: cancellationToken);
                    if (known is { Deleted: not true })
                    {
                        return known.Id;
                    }
                }
                catch (StripeException ex) when (ex.HttpStatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    // Deleted in the Dashboard: find or create another.
                }
            }

            var found = await Client.V1.Customers.SearchAsync(
                new CustomerSearchOptions { Query = $"metadata['{UserIdKey}']:'{customer.UserId:D}'", Limit = 1 },
                cancellationToken: cancellationToken);
            if (found.Data.FirstOrDefault(c => c.Deleted != true) is { } existing)
            {
                return existing.Id;
            }

            var created = await Client.V1.Customers.CreateAsync(
                new CustomerCreateOptions
                {
                    Email = customer.Email,
                    Name = customer.Name,
                    PreferredLocales = [customer.Language.ToString().ToLowerInvariant()],
                    Metadata = new Dictionary<string, string>(StringComparer.Ordinal) { [UserIdKey] = customer.UserId.ToString("D") },
                },
                new RequestOptions { IdempotencyKey = "customer-" + customer.UserId.ToString("N") + "-" + ShortHash(customer.Email + "|" + customer.Name) },
                cancellationToken);
            return created.Id;
        });
    }

    public async Task<TaxQuote> QuoteAsync(QuoteRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await CallAsync(async () =>
        {
            var price = await PriceAsync(LookupKey(request.Tier, request.Period, request.MethodGroup), cancellationToken);
            var net = price.UnitAmount ?? 0L;
            var currency = (price.Currency ?? "eur").ToUpperInvariant();
            if (!options.Stripe.AutomaticTax)
            {
                return new TaxQuote(Major(net), 0m, Major(net), 0m, currency);
            }

            var calculation = await Client.V1.Tax.Calculations.CreateAsync(
                new Stripe.Tax.CalculationCreateOptions
                {
                    Currency = price.Currency,
                    LineItems =
                    [
                        new Stripe.Tax.CalculationLineItemOptions
                        {
                            Amount = net,
                            Quantity = 1,
                            Reference = price.LookupKey,
                            TaxBehavior = "exclusive",
                            TaxCode = options.Stripe.TaxCode,
                        },
                    ],
                    CustomerDetails = new Stripe.Tax.CalculationCustomerDetailsOptions
                    {
                        Address = new AddressOptions { Country = request.Country },
                        AddressSource = "billing",
                    },
                },
                cancellationToken: cancellationToken);
            var rate = calculation.TaxBreakdown?.FirstOrDefault()?.TaxRateDetails?.PercentageDecimal is { } text
                && decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : 0m;
            return new TaxQuote(Major(net), Major(calculation.TaxAmountExclusive), Major(calculation.AmountTotal), rate, currency);
        });
    }

    public async Task<CheckoutSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await CallAsync(async () =>
        {
            var price = await PriceAsync(LookupKey(request.Tier, request.Period, request.MethodGroup), cancellationToken);
            var metadata = Metadata(request.Metadata);
            var minutes = Math.Clamp(options.Stripe.CheckoutSessionMinutes, 30, 1440);
            var session = new SessionCreateOptions
            {
                Customer = request.CustomerId,
                ClientReferenceId = request.Metadata.UserId.ToString("D"),
                SuccessUrl = request.SuccessUrl,
                CancelUrl = request.CancelUrl,
                Locale = request.Language.ToString().ToLowerInvariant(),
                ExpiresAt = timeProvider.GetUtcNow().UtcDateTime.AddMinutes(minutes),
                LineItems = [new SessionLineItemOptions { Price = price.Id, Quantity = 1 }],
                ManagedPayments = new SessionManagedPaymentsOptions { Enabled = false },
                AutomaticTax = new SessionAutomaticTaxOptions { Enabled = options.Stripe.AutomaticTax },
                BillingAddressCollection = "required",
                CustomerUpdate = new SessionCustomerUpdateOptions { Address = "auto", Name = "auto" },
                Metadata = metadata,
            };

            if (request.MethodGroup == PaymentMethodGroup.AutoRenew)
            {
                session.Mode = "subscription";
                session.AllowedPaymentMethodTypes = ["card", "klarna", "sepa_debit"];
                session.SubscriptionData = new SessionSubscriptionDataOptions
                {
                    BillingMode = new SessionSubscriptionDataBillingModeOptions { Type = "flexible" },
                    Metadata = Metadata(request.Metadata),
                    TrialEnd = request.TrialEndsAt is { } trialEnd ? CeilingToSecond(trialEnd) : null,
                };
            }
            else
            {
                session.Mode = "payment";
                session.AllowedPaymentMethodTypes = ["mobilepay", "customer_balance"];
                session.PaymentMethodOptions = new SessionPaymentMethodOptionsOptions
                {
                    CustomerBalance = new SessionPaymentMethodOptionsCustomerBalanceOptions
                    {
                        FundingType = "bank_transfer",
                        BankTransfer = new SessionPaymentMethodOptionsCustomerBalanceBankTransferOptions
                        {
                            Type = "eu_bank_transfer",
                            EuBankTransfer = new SessionPaymentMethodOptionsCustomerBalanceBankTransferEuBankTransferOptions
                            {
                                Country = options.Stripe.BankTransferCountry,
                            },
                        },
                    },
                };
                session.PaymentIntentData = new SessionPaymentIntentDataOptions { Metadata = Metadata(request.Metadata) };
                session.InvoiceCreation = new SessionInvoiceCreationOptions { Enabled = true };
            }

            var created = await Client.V1.Checkout.Sessions.CreateAsync(
                session, new RequestOptions { IdempotencyKey = request.IdempotencyKey }, cancellationToken);
            return new CheckoutSession(created.Id, new Uri(created.Url), DateTime.SpecifyKind(created.ExpiresAt, DateTimeKind.Utc));
        });
    }

    public async Task<CheckoutSnapshot?> GetCheckoutAsync(string checkoutId, CancellationToken cancellationToken) =>
        await CallAsync(async () =>
        {
            var getOptions = new SessionGetOptions();
            getOptions.AddExpand("payment_intent.payment_method");
            getOptions.AddExpand("subscription.default_payment_method");
            var session = await GetOrNullAsync(() => Client.V1.Checkout.Sessions.GetAsync(checkoutId, getOptions, cancellationToken: cancellationToken));
            if (session is null)
            {
                return null;
            }

            var mode = session.Mode == "payment" ? RenewalMode.Prepaid : RenewalMode.AutoRenew;
            var methodType = MethodOf(session.PaymentIntent?.PaymentMethod?.Type)
                ?? MethodOf(session.Subscription?.DefaultPaymentMethod?.Type);
            return new CheckoutSnapshot(
                session.Id,
                mode,
                session.Status == "complete",
                session.PaymentStatus == "paid",
                session.CustomerId,
                session.SubscriptionId,
                session.PaymentIntentId,
                methodType,
                ParseMetadata(session.Metadata),
                session.AmountSubtotal is { } subtotal ? Major(subtotal) : null,
                session.TotalDetails is { } totals ? Major(totals.AmountTax) : null,
                session.AmountTotal is { } total ? Major(total) : null,
                (session.Currency ?? "eur").ToUpperInvariant(),
                null);
        });

    public async Task<InvoiceSnapshot?> GetInvoiceAsync(string invoiceId, CancellationToken cancellationToken) =>
        await CallAsync(async () =>
        {
            var getOptions = new InvoiceGetOptions();
            getOptions.AddExpand("payments");
            var invoice = await GetOrNullAsync(() => Client.V1.Invoices.GetAsync(invoiceId, getOptions, cancellationToken: cancellationToken));
            if (invoice is null)
            {
                return null;
            }

            var lines = invoice.Lines?.Data ?? [];
            var periodStart = lines.Count > 0 ? lines.Min(l => l.Period.Start) : invoice.PeriodStart;
            var periodEnd = lines.Count > 0 ? lines.Max(l => l.Period.End) : invoice.PeriodEnd;
            var net = invoice.TotalExcludingTax ?? invoice.SubtotalExcludingTax ?? invoice.Subtotal;
            var vat = invoice.TotalTaxes?.Sum(t => t.Amount) ?? Math.Max(0L, invoice.Total - net);
            var payment = invoice.Payments?.Data?.FirstOrDefault(p => p.Status == "paid") ?? invoice.Payments?.Data?.FirstOrDefault();
            return new InvoiceSnapshot(
                invoice.Id,
                invoice.Parent?.SubscriptionDetails?.SubscriptionId,
                invoice.CustomerId,
                invoice.Status == "paid",
                payment?.Payment?.PaymentIntentId ?? payment?.Payment?.ChargeId,
                null,
                DateTime.SpecifyKind(periodStart, DateTimeKind.Utc),
                DateTime.SpecifyKind(periodEnd, DateTimeKind.Utc),
                Major(net),
                Major(vat),
                Major(invoice.Total),
                (invoice.Currency ?? "eur").ToUpperInvariant(),
                invoice.StatusTransitions?.PaidAt is { } paidAt ? DateTime.SpecifyKind(paidAt, DateTimeKind.Utc) : null);
        });

    public async Task<SubscriptionSnapshot?> GetSubscriptionAsync(string providerSubscriptionId, CancellationToken cancellationToken) =>
        await CallAsync(async () =>
        {
            var subscription = await GetOrNullAsync(() => Client.V1.Subscriptions.GetAsync(providerSubscriptionId, cancellationToken: cancellationToken));
            return subscription is null ? null : Snapshot(subscription);
        });

    public async Task<SubscriptionSnapshot> CancelAtPeriodEndAsync(string providerSubscriptionId, CancellationToken cancellationToken) =>
        await CallAsync(async () => Snapshot(await Client.V1.Subscriptions.UpdateAsync(
            providerSubscriptionId, new SubscriptionUpdateOptions { CancelAtPeriodEnd = true }, cancellationToken: cancellationToken)));

    public async Task<SubscriptionSnapshot> ResumeAsync(string providerSubscriptionId, CancellationToken cancellationToken) =>
        await CallAsync(async () => Snapshot(await Client.V1.Subscriptions.UpdateAsync(
            providerSubscriptionId, new SubscriptionUpdateOptions { CancelAtPeriodEnd = false }, cancellationToken: cancellationToken)));

    public async Task<SubscriptionSnapshot> CancelNowAsync(string providerSubscriptionId, CancellationToken cancellationToken) =>
        await CallAsync(async () => Snapshot(await Client.V1.Subscriptions.CancelAsync(
            providerSubscriptionId,
            new SubscriptionCancelOptions { Prorate = false, InvoiceNow = false },
            new RequestOptions { IdempotencyKey = "cancel-now-" + providerSubscriptionId },
            cancellationToken)));

    public async Task<SubscriptionSnapshot> ChangeTierAsync(
        string providerSubscriptionId, BillingTier tier, BillingPeriod period, CancellationToken cancellationToken) =>
        await CallAsync(async () =>
        {
            var current = await Client.V1.Subscriptions.GetAsync(providerSubscriptionId, cancellationToken: cancellationToken);
            var item = current.Items?.Data?.FirstOrDefault()
                ?? throw new PaymentProviderException("The subscription has no item to change.");
            var price = await PriceAsync(LookupKey(tier, period, PaymentMethodGroup.AutoRenew), cancellationToken);
            return Snapshot(await Client.V1.Subscriptions.UpdateAsync(
                providerSubscriptionId,
                new SubscriptionUpdateOptions
                {
                    Items = [new SubscriptionItemOptions { Id = item.Id, Price = price.Id }],
                    ProrationBehavior = "none",
                },
                cancellationToken: cancellationToken));
        });

    public async Task<GatewayRefund> RefundAsync(string paymentRef, decimal amount, string currency, Guid refundId, CancellationToken cancellationToken) =>
        await CallAsync(async () =>
        {
            var refund = await Client.V1.Refunds.CreateAsync(
                new RefundCreateOptions
                {
                    PaymentIntent = paymentRef,
                    Amount = Minor(amount),
                    Metadata = new Dictionary<string, string>(StringComparer.Ordinal) { [RefundIdKey] = refundId.ToString("D") },
                },
                new RequestOptions { IdempotencyKey = "refund-" + refundId.ToString("N") },
                cancellationToken);
            return Map(refund, paymentRef);
        });

    public async Task<IReadOnlyList<GatewayRefund>> ListRefundsAsync(string paymentRef, CancellationToken cancellationToken) =>
        await CallAsync(async () =>
        {
            var refunds = await Client.V1.Refunds.ListAsync(
                new RefundListOptions { PaymentIntent = paymentRef, Limit = 100 }, cancellationToken: cancellationToken);
            return (IReadOnlyList<GatewayRefund>)[.. refunds.Data.Select(r => Map(r, paymentRef))];
        });

    public PaymentEvent ParseWebhook(string body, string? signature)
    {
        var secret = options.Stripe.WebhookSecret;
        if (string.IsNullOrEmpty(secret))
        {
            throw new WebhookSignatureException("Billing:Stripe:WebhookSecret is not configured.");
        }

        if (string.IsNullOrEmpty(body) || string.IsNullOrEmpty(signature))
        {
            throw new WebhookSignatureException();
        }

        Event stripeEvent;
        try
        {
            stripeEvent = EventUtility.ConstructEvent(
                body, signature, secret, Math.Max(1, options.Stripe.WebhookToleranceSeconds), throwOnApiVersionMismatch: false);
        }
        catch (StripeException ex)
        {
            throw new WebhookSignatureException("The Stripe webhook signature or body is not valid.", ex);
        }

        var data = stripeEvent.Data?.Object;
        var paymentRef = data switch
        {
            Charge charge => charge.PaymentIntentId,
            Stripe.Refund refund => refund.PaymentIntentId,
            PaymentIntent intent => intent.Id,
            _ => null,
        };
        var consentId = data is IHasMetadata { Metadata: { } md } && md.TryGetValue(ConsentIdKey, out var raw) && Guid.TryParse(raw, out var id)
            ? id
            : (Guid?)null;
        return new PaymentEvent(
            stripeEvent.Id,
            stripeEvent.Type,
            KindOf(stripeEvent.Type),
            (data as IHasId)?.Id,
            paymentRef,
            consentId,
            DateTime.SpecifyKind(stripeEvent.Created, DateTimeKind.Utc));
    }

    public void Dispose() => _priceLoad.Dispose();

    // ------------------------------------------------------------------ Mapping

    internal static PaymentEventKind KindOf(string type) => type switch
    {
        EventTypes.CheckoutSessionCompleted => PaymentEventKind.CheckoutCompleted,
        EventTypes.CheckoutSessionAsyncPaymentSucceeded => PaymentEventKind.CheckoutAsyncPaymentSucceeded,
        EventTypes.CheckoutSessionAsyncPaymentFailed => PaymentEventKind.CheckoutAsyncPaymentFailed,
        EventTypes.PaymentIntentSucceeded => PaymentEventKind.PaymentSucceeded,
        EventTypes.InvoicePaid => PaymentEventKind.InvoicePaid,
        EventTypes.InvoicePaymentFailed => PaymentEventKind.InvoicePaymentFailed,
        EventTypes.CustomerSubscriptionUpdated => PaymentEventKind.SubscriptionUpdated,
        EventTypes.CustomerSubscriptionDeleted => PaymentEventKind.SubscriptionDeleted,
        EventTypes.ChargeRefunded => PaymentEventKind.ChargeRefunded,
        EventTypes.RefundCreated or EventTypes.RefundUpdated or EventTypes.RefundFailed => PaymentEventKind.RefundUpdated,
        _ => PaymentEventKind.Ignored,
    };

    internal static PaymentMethodType? MethodOf(string? stripeType) => stripeType switch
    {
        "card" => PaymentMethodType.Card,
        "klarna" => PaymentMethodType.Klarna,
        "sepa_debit" => PaymentMethodType.SepaDebit,
        "mobilepay" => PaymentMethodType.MobilePay,
        "customer_balance" or "bank_transfer" => PaymentMethodType.BankTransfer,
        _ => null,
    };

    internal static RefundStatus StatusOf(string? stripeStatus) => stripeStatus switch
    {
        "succeeded" => RefundStatus.Succeeded,
        "failed" or "canceled" => RefundStatus.Failed,
        _ => RefundStatus.Pending, // pending, requires_action (e.g. bank details for a bank-transfer refund)
    };

    internal static ProviderSubscriptionStatus StatusOfSubscription(string? status) => status switch
    {
        "trialing" => ProviderSubscriptionStatus.Trialing,
        "active" => ProviderSubscriptionStatus.Active,
        "past_due" or "unpaid" => ProviderSubscriptionStatus.PastDue,
        "incomplete" => ProviderSubscriptionStatus.Incomplete,
        "canceled" or "incomplete_expired" => ProviderSubscriptionStatus.Ended,
        _ => ProviderSubscriptionStatus.Other,
    };

    internal static Dictionary<string, string> Metadata(CheckoutMetadata metadata) => new(StringComparer.Ordinal)
    {
        [UserIdKey] = metadata.UserId.ToString("D"),
        [ConsentIdKey] = metadata.ConsentId.ToString("D"),
        [TierKey] = metadata.Tier.ToString(),
        [PeriodKey] = metadata.Period.ToString(),
        [StartNowKey] = metadata.StartImmediately ? "true" : "false",
    };

    internal static CheckoutMetadata? ParseMetadata(IReadOnlyDictionary<string, string>? metadata)
    {
        if (metadata is null
            || !metadata.TryGetValue(UserIdKey, out var user) || !Guid.TryParse(user, out var userId)
            || !metadata.TryGetValue(ConsentIdKey, out var consent) || !Guid.TryParse(consent, out var consentId)
            || !metadata.TryGetValue(TierKey, out var tierText) || !Enum.TryParse<BillingTier>(tierText, out var tier)
            || !metadata.TryGetValue(PeriodKey, out var periodText) || !Enum.TryParse<BillingPeriod>(periodText, out var period))
        {
            return null;
        }

        var startNow = metadata.TryGetValue(StartNowKey, out var start) && string.Equals(start, "true", StringComparison.Ordinal);
        return new CheckoutMetadata(userId, consentId, tier, period, startNow);
    }

    internal static long Minor(decimal amount) => (long)Math.Round(amount * 100m, 0, MidpointRounding.AwayFromZero);

    internal static decimal Major(long minor) => minor / 100m;

    private SubscriptionSnapshot Snapshot(Stripe.Subscription s)
    {
        var item = s.Items?.Data?.FirstOrDefault();
        var (tier, period) = TierOf(item?.Price?.LookupKey);
        return new SubscriptionSnapshot(
            s.Id,
            s.CustomerId,
            StatusOfSubscription(s.Status),
            s.CancelAtPeriodEnd,
            item is null ? null : DateTime.SpecifyKind(item.CurrentPeriodStart, DateTimeKind.Utc),
            item is null ? null : DateTime.SpecifyKind(item.CurrentPeriodEnd, DateTimeKind.Utc),
            s.TrialEnd is { } trialEnd ? DateTime.SpecifyKind(trialEnd, DateTimeKind.Utc) : null,
            s.CanceledAt is { } canceledAt ? DateTime.SpecifyKind(canceledAt, DateTimeKind.Utc) : null,
            s.EndedAt is { } endedAt ? DateTime.SpecifyKind(endedAt, DateTimeKind.Utc) : null,
            tier,
            period,
            ParseMetadata(s.Metadata));
    }

    private (BillingTier?, BillingPeriod?) TierOf(string? lookupKey)
    {
        if (lookupKey is null)
        {
            return (null, null);
        }

        if (lookupKey == Keys.ProMonthly)
        {
            return (BillingTier.Pro, BillingPeriod.Monthly);
        }

        if (lookupKey == Keys.ProYearly)
        {
            return (BillingTier.Pro, BillingPeriod.Yearly);
        }

        if (lookupKey == Keys.PremiumMonthly)
        {
            return (BillingTier.Premium, BillingPeriod.Monthly);
        }

        return lookupKey == Keys.PremiumYearly ? (BillingTier.Premium, BillingPeriod.Yearly) : (null, null);
    }

    private string LookupKey(BillingTier tier, BillingPeriod period, PaymentMethodGroup group) => (tier, period, group) switch
    {
        (BillingTier.Pro, BillingPeriod.Yearly, PaymentMethodGroup.Prepaid) => Keys.ProYearlyPrepaid,
        (BillingTier.Premium, BillingPeriod.Yearly, PaymentMethodGroup.Prepaid) => Keys.PremiumYearlyPrepaid,
        (_, BillingPeriod.Monthly, PaymentMethodGroup.Prepaid) => throw new ArgumentException("Prepaid is yearly only.", nameof(period)),
        (BillingTier.Pro, BillingPeriod.Monthly, _) => Keys.ProMonthly,
        (BillingTier.Pro, _, _) => Keys.ProYearly,
        (BillingTier.Premium, BillingPeriod.Monthly, _) => Keys.PremiumMonthly,
        _ => Keys.PremiumYearly,
    };

    private async Task<Price> PriceAsync(string lookupKey, CancellationToken cancellationToken)
    {
        if (_prices.TryGetValue(lookupKey, out var cached))
        {
            return cached;
        }

        await _priceLoad.WaitAsync(cancellationToken);
        try
        {
            if (_prices.TryGetValue(lookupKey, out cached))
            {
                return cached;
            }

            var keys = new[] { Keys.ProMonthly, Keys.ProYearly, Keys.PremiumMonthly, Keys.PremiumYearly, Keys.ProYearlyPrepaid, Keys.PremiumYearlyPrepaid };
            var prices = await Client.V1.Prices.ListAsync(
                new PriceListOptions { LookupKeys = [.. keys.Distinct(StringComparer.Ordinal)], Active = true, Limit = 10 },
                cancellationToken: cancellationToken);
            foreach (var price in prices.Data.Where(p => p.LookupKey is not null))
            {
                _prices[price.LookupKey] = price;
            }

            return _prices.TryGetValue(lookupKey, out cached)
                ? cached
                : throw new PaymentProviderException($"No active Stripe price has the lookup key '{lookupKey}'.");
        }
        finally
        {
            _priceLoad.Release();
        }
    }

    private static GatewayRefund Map(Stripe.Refund refund, string paymentRef) => new(
        refund.Id,
        refund.PaymentIntentId ?? paymentRef,
        Major(refund.Amount),
        (refund.Currency ?? "eur").ToUpperInvariant(),
        StatusOf(refund.Status),
        refund.Metadata is { } md && md.TryGetValue(RefundIdKey, out var raw) && Guid.TryParse(raw, out var id) ? id : null);

    /// <summary>Stripe takes whole seconds: round up, so the trial never ends before the withdrawal deadline.</summary>
    private static DateTime CeilingToSecond(DateTime utc)
    {
        var ticks = utc.Ticks % TimeSpan.TicksPerSecond;
        return DateTime.SpecifyKind(ticks == 0 ? utc : utc.AddTicks(TimeSpan.TicksPerSecond - ticks), DateTimeKind.Utc);
    }

    private static string ShortHash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..12];

    private static async Task<T?> GetOrNullAsync<T>(Func<Task<T>> get)
        where T : class
    {
        try
        {
            return await get();
        }
        catch (StripeException ex) when (ex.HttpStatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private async Task<T> CallAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (StripeException ex) when (IsTaxConfigurationError(ex.StripeError?.Type, ex.StripeError?.Code, ex.StripeError?.Message))
        {
            LogStripeTaxNotConfigured(logger, ex.StripeError?.Code, (int)ex.HttpStatusCode);
            throw new PaymentTaxNotConfiguredException($"Stripe tax is not configured ({ex.StripeError?.Code ?? "unknown"}).", ex);
        }
        catch (StripeException ex)
        {
            LogStripeError(logger, ex.StripeError?.Type, ex.StripeError?.Code, (int)ex.HttpStatusCode);
            throw new PaymentProviderException($"Stripe failed ({ex.StripeError?.Type ?? "error"}: {ex.StripeError?.Code ?? "unknown"}).", ex);
        }
    }

    /// <summary>
    /// Stripe error codes that mean the <b>account's</b> tax set-up is incomplete, so a tax calculation or an
    /// automatic-tax Checkout session cannot be created. Customer-side tax errors (e.g. <c>customer_tax_location_invalid</c>)
    /// and transient ones (<c>taxes_calculation_failed</c>) are not in this list: they keep the 502 mapping.
    /// </summary>
    internal static readonly IReadOnlySet<string> TaxConfigurationErrorCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        "stripe_tax_inactive",
    };

    /// <summary>
    /// True for an <c>invalid_request_error</c> caused by the account's tax settings: a known code, or (Stripe has no
    /// dedicated code for every case) a message about the missing head office / origin address or about activating Stripe Tax.
    /// </summary>
    internal static bool IsTaxConfigurationError(string? type, string? code, string? message)
    {
        if (!string.Equals(type, "invalid_request_error", StringComparison.Ordinal))
        {
            return false;
        }

        if (code is not null && TaxConfigurationErrorCodes.Contains(code))
        {
            return true;
        }

        if (string.IsNullOrEmpty(message))
        {
            return false;
        }

        return message.Contains("head office", StringComparison.OrdinalIgnoreCase)
            || message.Contains("origin address", StringComparison.OrdinalIgnoreCase)
            || (message.Contains("Stripe Tax", StringComparison.OrdinalIgnoreCase)
                && (message.Contains("activ", StringComparison.OrdinalIgnoreCase) || message.Contains("settings", StringComparison.OrdinalIgnoreCase)));
    }

    private static StripeClient CreateClient(BillingOptions options)
    {
        var key = options.Stripe.SecretKey;
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new PaymentProviderException("Billing:Stripe:SecretKey is not configured.");
        }

        return new StripeClient(key);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stripe call failed: {ErrorType} {ErrorCode} (HTTP {StatusCode})")]
    private static partial void LogStripeError(ILogger logger, string? errorType, string? errorCode, int statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message =
        "Stripe refused the call because Stripe Tax is not set up ({ErrorCode}, HTTP {StatusCode}). Checkout answers 503 " +
        "tax-not-configured until an operator activates Stripe Tax in the Stripe Dashboard (Settings > Tax: head office " +
        "address, tax registrations).")]
    private static partial void LogStripeTaxNotConfigured(ILogger logger, string? errorCode, int statusCode);
}

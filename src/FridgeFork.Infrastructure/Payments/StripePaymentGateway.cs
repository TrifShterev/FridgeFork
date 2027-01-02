using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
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
/// <item>Prices are found by <b>lookup key</b> per price region (<c>Billing:Stripe:LookupKeys:{Europe,Bulgaria}:*</c>) and
/// cached. Pro and Premium prices are <b>tax-inclusive</b>: quotes use <c>tax_behavior=inclusive</c>, so the total is the
/// listed price and the VAT is worked out of it. Business prices are <b>tax-exclusive</b> (B2B, decision L of 2026-12-15):
/// quotes use <c>tax_behavior=exclusive</c>, so the listed price is net and the VAT is added (0 % with reverse charge). The
/// Stripe prices carry the same <c>tax_behavior</c> (<c>docs/billing/stripe-setup.ps1</c>).</item>
/// <item>More Business kitchens are invoiced and charged at once (<c>proration_behavior=always_invoice</c>); fewer become a
/// credit on the next invoice (<c>create_prorations</c>).</item>
/// <item>Every Checkout session passes <c>managed_payments[enabled]=false</c> (the account has Managed Payments on by
/// default), <c>allowed_payment_method_types</c> (the old <c>payment_method_types</c> is gone), automatic tax, a required
/// billing address, and the FridgeFork metadata. Subscriptions use <c>billing_mode=flexible</c>.</item>
/// <item>Bank transfer is <c>customer_balance</c> with <c>eu_bank_transfer[country]</c> = <c>Billing:Stripe:BankTransferCountry</c>.</item>
/// <item>Stripe errors become <see cref="PaymentProviderException"/> with the Stripe error type and code only; tax set-up
/// errors (Stripe Tax not activated) become <see cref="PaymentTaxNotConfiguredException"/> (503 <c>tax-not-configured</c>),
/// never an untaxed price; a refused billing location (<see cref="IsCountryRejection"/>, e.g. US without a postcode) becomes
/// <see cref="PaymentCountryUnsupportedException"/> (400 <c>billing-country-unsupported</c>). A lost connection or a timeout
/// (<see cref="IsConnectionFailure"/>) becomes <see cref="PaymentProviderUnreachableException"/>: Stripe may have carried the
/// call out. So does an error that leaves the outcome of a refund open (<see cref="RefundAsync"/>).</item>
/// <item>The customer gets an address country (<see cref="BillingCustomer.Country"/>) when it is created, or when it has
/// none, so Checkout pre-selects it (<c>customer_update[address]=auto</c> saves what the customer enters).</item>
/// <item>A company's VAT number is a tax id of type <c>eu_vat</c> on its customer (<see cref="CustomerVatNumberSync"/>; what
/// FridgeFork set is marked in the customer's metadata, <see cref="VatNumbersKey"/>). Stripe then hides the tax-id field on
/// its page and bills an EU company outside Finland without VAT. Stripe's own check against VIES runs later and blocks
/// nothing.</item>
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
    internal const string RegionKey = "fridgefork_region";
    internal const string OrganizationKey = "fridgefork_org";
    internal const string RefundIdKey = "fridgefork_refund_id";

    /// <summary>Customer metadata: the EU VAT numbers FridgeFork stored on it (<see cref="CustomerVatNumberSync"/>).</summary>
    internal const string VatNumbersKey = "fridgefork_vat";

    private readonly ConcurrentDictionary<string, Price> _prices = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _priceLoad = new(1, 1);
    private StripeClient? _client;

    public PaymentProvider Provider => PaymentProvider.Stripe;

    /// <summary>Created on first use (never at start-up); a race may build two clients, which is harmless.</summary>
    private StripeClient Client => LazyInitializer.EnsureInitialized(ref _client, () => CreateClient(options));

    private StripeLookupKeys Keys => options.Stripe.LookupKeys ?? new StripeLookupKeys();

    public async Task<string> GetOrCreateCustomerAsync(BillingCustomer customer, string? knownCustomerId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(customer);
        return await CallAsync(async () =>
        {
            var country = BillingCountry.Normalize(customer.Country);

            // A Business customer is the organization (one per organization), never the Owner's personal customer.
            var query = customer.OrganizationId is { } organizationId
                ? OrganizationQuery(organizationId)
                : $"metadata['{UserIdKey}']:'{customer.UserId:D}'";
            if (await FindCustomerAsync(knownCustomerId, query, cancellationToken) is { } existing)
            {
                return await WithCountryAsync(existing, country, cancellationToken);
            }

            var customerMetadata = new Dictionary<string, string>(StringComparer.Ordinal) { [UserIdKey] = customer.UserId.ToString("D") };
            if (customer.OrganizationId is { } org)
            {
                customerMetadata[OrganizationKey] = org.ToString("D");
            }

            // The address country makes Checkout pre-select it (customer_update[address]=auto then saves what the customer
            // enters); without it Stripe guesses a country (it chose Finland for Bulgarian and German customers).
            var created = await Client.V1.Customers.CreateAsync(
                new CustomerCreateOptions
                {
                    Email = customer.Email,
                    Name = customer.Name,
                    Address = country is null ? null : new AddressOptions { Country = country },
                    PreferredLocales = [customer.Language.ToString().ToLowerInvariant()],
                    Metadata = customerMetadata,
                },
                new RequestOptions
                {
                    IdempotencyKey = (customer.OrganizationId is { } o ? "customer-org-" + o.ToString("N") : "customer-" + customer.UserId.ToString("N"))
                        + "-" + ShortHash(customer.Email + "|" + customer.Name + "|" + country),
                },
                cancellationToken);
            return created.Id;
        });
    }

    public async Task<string?> FindOrganizationCustomerAsync(Guid organizationId, string? knownCustomerId, CancellationToken cancellationToken) =>
        await CallAsync(async () => (await FindCustomerAsync(knownCustomerId, OrganizationQuery(organizationId), cancellationToken))?.Id);

    public async Task<CustomerVatNumber?> SetCustomerVatNumberAsync(string customerId, CustomerVatNumber? wanted, CancellationToken cancellationToken) =>
        await CallAsync(() => CustomerVatNumberSync.ApplyAsync(new CustomerTaxIds(Client, customerId), wanted, cancellationToken));

    public async Task<bool> SetOrganizationContactAsync(string customerId, BillingCustomer contact, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contact);
        var organization = (contact.OrganizationId ?? throw new ArgumentException("The contact needs an organization.", nameof(contact))).ToString("D");
        return await CallAsync(async () =>
        {
            var customer = await GetOrNullAsync(() => Client.V1.Customers.GetAsync(customerId, cancellationToken: cancellationToken));
            if (customer is null or { Deleted: true }
                || !string.Equals(customer.Metadata?.GetValueOrDefault(OrganizationKey), organization, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var user = contact.UserId.ToString("D");
            var otherUser = customer.Metadata!.GetValueOrDefault(UserIdKey) is { } carried && !string.Equals(carried, user, StringComparison.OrdinalIgnoreCase);
            var locale = contact.Language.ToString().ToLowerInvariant();
            if (otherUser || !string.Equals(customer.Email, contact.Email, StringComparison.Ordinal) || customer.PreferredLocales is not [var first, ..] || first != locale)
            {
                _ = await Client.V1.Customers.UpdateAsync(
                    customerId,
                    new CustomerUpdateOptions
                    {
                        Email = contact.Email,
                        PreferredLocales = [locale],
                        Metadata = otherUser ? new Dictionary<string, string>(StringComparer.Ordinal) { [UserIdKey] = user } : null,
                    },
                    cancellationToken: cancellationToken);
            }

            return true;
        });
    }

    private static string OrganizationQuery(Guid organizationId) => $"metadata['{OrganizationKey}']:'{organizationId:D}'";

    /// <summary>The customer <paramref name="knownCustomerId"/> while it exists, else the first one the search finds, or null.</summary>
    private async Task<Customer?> FindCustomerAsync(string? knownCustomerId, string query, CancellationToken cancellationToken)
    {
        // Null or Deleted: removed in the Dashboard.
        if (!string.IsNullOrEmpty(knownCustomerId)
            && await GetOrNullAsync(() => Client.V1.Customers.GetAsync(knownCustomerId, cancellationToken: cancellationToken)) is { Deleted: not true } known)
        {
            return known;
        }

        var found = await Client.V1.Customers.SearchAsync(
            new CustomerSearchOptions { Query = query, Limit = 1 },
            cancellationToken: cancellationToken);
        return found.Data.FirstOrDefault(c => c.Deleted != true);
    }

    /// <summary>The tax ids of one Stripe customer.</summary>
    private sealed class CustomerTaxIds(StripeClient client, string customerId) : ICustomerTaxIds
    {
        public async Task<(IReadOnlyList<CustomerTaxId> TaxIds, string? Marker)> ReadAsync(CancellationToken cancellationToken)
        {
            var getOptions = new CustomerGetOptions();
            getOptions.AddExpand("tax_ids");
            var customer = await client.V1.Customers.GetAsync(customerId, getOptions, cancellationToken: cancellationToken);
            return (
                [.. (customer.TaxIds?.Data ?? []).Select(t => new CustomerTaxId(t.Id, t.Type, t.Value))],
                customer.Metadata?.GetValueOrDefault(VatNumbersKey));
        }

        public Task WriteMarkerAsync(string marker, CancellationToken cancellationToken) =>
            client.V1.Customers.UpdateAsync(
                customerId,
                new CustomerUpdateOptions { Metadata = new Dictionary<string, string>(StringComparer.Ordinal) { [VatNumbersKey] = marker } },
                cancellationToken: cancellationToken);

        public Task CreateAsync(string value, string attempt, CancellationToken cancellationToken) =>
            client.V1.Customers.TaxIds.CreateAsync(
                customerId,
                new CustomerTaxIdCreateOptions { Type = CustomerVatNumberSync.VatType, Value = value },
                new RequestOptions { IdempotencyKey = "tax-id-" + customerId + "-" + attempt + "-" + ShortHash(value) },
                cancellationToken);

        public Task DeleteAsync(string taxIdId, CancellationToken cancellationToken) =>
            GetOrNullAsync(() => client.V1.Customers.TaxIds.DeleteAsync(customerId, taxIdId, cancellationToken: cancellationToken));
    }

    public async Task<TaxQuote> QuoteAsync(QuoteRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await CallAsync(async () =>
        {
            var price = await PriceAsync(LookupKey(request.Region, request.Tier, request.Period, request.MethodGroup), cancellationToken);
            var listed = price.UnitAmount ?? 0L;
            var currency = (price.Currency ?? "eur").ToUpperInvariant();
            var inclusive = BillingPlans.PriceIncludesVat(request.Tier);
            if (!options.Stripe.AutomaticTax)
            {
                return new TaxQuote(Major(listed), 0m, Major(listed), 0m, currency);
            }

            var calculation = await Client.V1.Tax.Calculations.CreateAsync(
                new Stripe.Tax.CalculationCreateOptions
                {
                    Currency = price.Currency,
                    LineItems =
                    [
                        new Stripe.Tax.CalculationLineItemOptions
                        {
                            Amount = listed,
                            Quantity = 1,
                            Reference = price.LookupKey,
                            TaxBehavior = inclusive ? "inclusive" : "exclusive",
                            TaxCode = request.Tier == BillingTier.Business ? options.Stripe.BusinessTaxCode : options.Stripe.TaxCode,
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
            // Inclusive (Pro, Premium): the total is the listed price and the VAT is part of it. Exclusive (Business): the
            // listed price is net and the VAT is added on top.
            var vat = inclusive ? calculation.TaxAmountInclusive : calculation.TaxAmountExclusive;
            var total = calculation.AmountTotal;
            return new TaxQuote(Major(total - vat), Major(vat), Major(total), rate, currency);
        });
    }

    public async Task<CheckoutSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await CallAsync(async () =>
        {
            var price = await PriceAsync(LookupKey(request.Region, request.Tier, request.Period, request.MethodGroup), cancellationToken);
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
                LineItems = [new SessionLineItemOptions { Price = price.Id, Quantity = Math.Max(1, request.Quantity) }],
                ManagedPayments = new SessionManagedPaymentsOptions { Enabled = false },
                AutomaticTax = new SessionAutomaticTaxOptions { Enabled = options.Stripe.AutomaticTax },
                BillingAddressCollection = "required",
                CustomerUpdate = new SessionCustomerUpdateOptions { Address = "auto", Name = "auto" },
                Metadata = metadata,
            };

            if (request.MethodGroup == PaymentMethodGroup.AutoRenew)
            {
                var business = request.Tier == BillingTier.Business;
                session.Mode = "subscription";
                session.AllowedPaymentMethodTypes = business ? ["card", "sepa_debit"] : ["card", "klarna", "sepa_debit"];

                // A trial still collects the payment method now; a trial that ends without one cancels instead of
                // leaving an unpaid invoice.
                session.PaymentMethodCollection = "always";
                session.SubscriptionData = new SessionSubscriptionDataOptions
                {
                    BillingMode = new SessionSubscriptionDataBillingModeOptions { Type = "flexible" },
                    Metadata = Metadata(request.Metadata),
                };
                if (request.TrialDays is int trialDays && trialDays > 0)
                {
                    session.SubscriptionData.TrialPeriodDays = trialDays;
                    session.SubscriptionData.TrialSettings = new SessionSubscriptionDataTrialSettingsOptions
                    {
                        EndBehavior = new SessionSubscriptionDataTrialSettingsEndBehaviorOptions { MissingPaymentMethod = "cancel" },
                    };
                }

                if (business)
                {
                    session.TaxIdCollection = new SessionTaxIdCollectionOptions { Enabled = true };
                }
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
            return invoice is null ? null : InvoiceOf(invoice);
        });

    public async Task<InvoiceSnapshot?> PreviewNextInvoiceAsync(string providerSubscriptionId, CancellationToken cancellationToken) =>
        await CallAsync(async () =>
        {
            try
            {
                var preview = await Client.V1.Invoices.CreatePreviewAsync(
                    new InvoiceCreatePreviewOptions { Subscription = providerSubscriptionId },
                    cancellationToken: cancellationToken);
                return preview is null ? null : InvoiceOf(preview, providerSubscriptionId);
            }
            catch (StripeException ex) when (ex.HttpStatusCode == System.Net.HttpStatusCode.NotFound
                || string.Equals(ex.StripeError?.Code, "invoice_upcoming_none", StringComparison.Ordinal))
            {
                return null; // no next invoice: cancelled, ended or unknown
            }
        });

    /// <summary>
    /// A Stripe invoice (or a preview, which has no id and may name no subscription: <paramref name="subscriptionId"/>) as
    /// an <see cref="InvoiceSnapshot"/>: the service period spans its lines, net = total without tax, VAT = the taxes.
    /// </summary>
    private static InvoiceSnapshot InvoiceOf(Invoice invoice, string? subscriptionId = null)
    {
        var lines = invoice.Lines?.Data ?? [];
        var periodStart = lines.Count > 0 ? lines.Min(l => l.Period.Start) : invoice.PeriodStart;
        var periodEnd = lines.Count > 0 ? lines.Max(l => l.Period.End) : invoice.PeriodEnd;
        var net = invoice.TotalExcludingTax ?? invoice.SubtotalExcludingTax ?? invoice.Subtotal;
        var vat = invoice.TotalTaxes?.Sum(t => t.Amount) ?? Math.Max(0L, invoice.Total - net);
        var payment = invoice.Payments?.Data?.FirstOrDefault(p => p.Status == "paid") ?? invoice.Payments?.Data?.FirstOrDefault();
        return new InvoiceSnapshot(
            invoice.Id ?? "upcoming",
            invoice.Parent?.SubscriptionDetails?.SubscriptionId ?? subscriptionId,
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
            invoice.StatusTransitions?.PaidAt is { } paidAt ? DateTime.SpecifyKind(paidAt, DateTimeKind.Utc) : null,
            string.IsNullOrEmpty(invoice.HostedInvoiceUrl) ? null : invoice.HostedInvoiceUrl);
    }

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

            // Stay on the price list the subscription was bought at (its current lookup key), Europe when unknown.
            var region = TierOf(item.Price?.LookupKey).Item3 ?? PriceRegion.Europe;
            var price = await PriceAsync(LookupKey(region, tier, period, PaymentMethodGroup.AutoRenew), cancellationToken);
            return Snapshot(await Client.V1.Subscriptions.UpdateAsync(
                providerSubscriptionId,
                new SubscriptionUpdateOptions
                {
                    Items = [new SubscriptionItemOptions { Id = item.Id, Price = price.Id }],
                    ProrationBehavior = "none",
                },
                cancellationToken: cancellationToken));
        });

    public async Task<SubscriptionSnapshot> SetQuantityAsync(string providerSubscriptionId, int quantity, CancellationToken cancellationToken) =>
        await CallAsync(async () =>
        {
            var current = await Client.V1.Subscriptions.GetAsync(providerSubscriptionId, cancellationToken: cancellationToken);
            var item = current.Items?.Data?.FirstOrDefault()
                ?? throw new PaymentProviderException("The subscription has no item to change.");
            var target = Math.Max(1, quantity);
            if (item.Quantity == target)
            {
                return Snapshot(current);
            }

            // More kitchens: the prorated difference is invoiced and charged now (0 € during a trial); a failed charge
            // sends invoice.payment_failed (the failed-payment flow). Fewer: a credit on the next invoice, no refund.
            return Snapshot(await Client.V1.Subscriptions.UpdateAsync(
                providerSubscriptionId,
                new SubscriptionUpdateOptions
                {
                    Items = [new SubscriptionItemOptions { Id = item.Id, Quantity = target }],
                    ProrationBehavior = ProrationBehaviorFor(item.Quantity, target),
                },
                new RequestOptions { IdempotencyKey = "quantity-" + providerSubscriptionId + "-" + quantity.ToString(CultureInfo.InvariantCulture) + "-" + item.Quantity.ToString(CultureInfo.InvariantCulture) },
                cancellationToken));
        });

    /// <summary>
    /// After a refusal the next try is a new refund with a new id. So only an answer that proves "nothing was refunded" may count as a
    /// refusal. Two errors do not prove it:
    /// <list type="bullet">
    /// <item>409: the first call with this idempotency key still runs. The outcome is unknown; a repeat gets its result.</item>
    /// <item>5xx: the refund may exist, and Stripe repeats a stored 5xx for the same key, so asking again gives no answer. The
    /// refunds of the payment tell: the one with our id is the answer, none is a refusal, no list is an unknown outcome.</item>
    /// </list>
    /// </summary>
    public async Task<GatewayRefund> RefundAsync(string paymentRef, decimal amount, string currency, Guid refundId, CancellationToken cancellationToken)
    {
        try
        {
            return await CallAsync(async () =>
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
        }
        catch (PaymentProviderException ex) when (ex.InnerException is StripeException { HttpStatusCode: HttpStatusCode.Conflict })
        {
            LogStripeRefundUnknown(logger, refundId);
            throw new PaymentProviderUnreachableException("Stripe is still working on the refund.", ex);
        }
        catch (PaymentProviderException ex) when (ex.InnerException is StripeException { HttpStatusCode: >= HttpStatusCode.InternalServerError })
        {
            IReadOnlyList<GatewayRefund> refunds;
            try
            {
                refunds = await ListRefundsAsync(paymentRef, cancellationToken);
            }
            catch (PaymentProviderException listFailure)
            {
                LogStripeRefundUnknown(logger, refundId);
                throw new PaymentProviderUnreachableException("Stripe did not tell whether the refund was made.", listFailure);
            }

            if (refunds.FirstOrDefault(r => r.RefundId == refundId) is not { } made)
            {
                throw;
            }

            LogStripeRefundMade(logger, refundId);
            return made;
        }
    }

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
            DateTime.SpecifyKind(stripeEvent.Created, DateTimeKind.Utc),
            CustomerOf(data));
    }

    /// <summary>
    /// The customer a webhook object belongs to (<c>data.object.customer</c>; the object itself for <c>customer.*</c>). Only the
    /// id in the event is read, no call to Stripe. A refund object names no customer.
    /// </summary>
    private static string? CustomerOf(IHasObject? data) => data switch
    {
        Customer customer => customer.Id,
        Session session => session.CustomerId,
        Stripe.Subscription subscription => subscription.CustomerId,
        Invoice invoice => invoice.CustomerId,
        PaymentIntent intent => intent.CustomerId,
        Charge charge => charge.CustomerId,
        _ => null,
    };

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
        EventTypes.CustomerSubscriptionCreated => PaymentEventKind.SubscriptionCreated,
        EventTypes.CustomerSubscriptionUpdated => PaymentEventKind.SubscriptionUpdated,
        EventTypes.CustomerSubscriptionTrialWillEnd => PaymentEventKind.TrialWillEnd,
        EventTypes.CustomerSubscriptionDeleted => PaymentEventKind.SubscriptionDeleted,
        EventTypes.ChargeRefunded => PaymentEventKind.ChargeRefunded,
        EventTypes.RefundCreated or EventTypes.RefundUpdated or EventTypes.RefundFailed => PaymentEventKind.RefundUpdated,
        _ => PaymentEventKind.Ignored,
    };

    /// <summary>
    /// The proration of a quantity change (decision K): an increase is invoiced and charged at once
    /// (<c>always_invoice</c>); a decrease becomes a credit on the next invoice (<c>create_prorations</c>).
    /// </summary>
    internal static string ProrationBehaviorFor(long currentQuantity, long newQuantity) =>
        newQuantity > currentQuantity ? "always_invoice" : "create_prorations";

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

    internal static Dictionary<string, string> Metadata(CheckoutMetadata metadata)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [UserIdKey] = metadata.UserId.ToString("D"),
            [ConsentIdKey] = metadata.ConsentId.ToString("D"),
            [TierKey] = metadata.Tier.ToString(),
            [PeriodKey] = metadata.Period.ToString(),
            [StartNowKey] = metadata.StartImmediately ? "true" : "false",
            [RegionKey] = metadata.Region.ToString(),
        };
        if (metadata.OrganizationId is { } organizationId)
        {
            values[OrganizationKey] = organizationId.ToString("D");
        }

        return values;
    }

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
        var region = metadata.TryGetValue(RegionKey, out var regionText) && Enum.TryParse<PriceRegion>(regionText, out var parsedRegion) && Enum.IsDefined(parsedRegion)
            ? parsedRegion
            : PriceRegion.Europe;
        Guid? organizationId = metadata.TryGetValue(OrganizationKey, out var org) && Guid.TryParse(org, out var parsedOrg) && parsedOrg != Guid.Empty
            ? parsedOrg
            : null;
        return new CheckoutMetadata(userId, consentId, tier, period, startNow, region, organizationId);
    }

    internal static long Minor(decimal amount) => (long)Math.Round(amount * 100m, 0, MidpointRounding.AwayFromZero);

    internal static decimal Major(long minor) => minor / 100m;

    private SubscriptionSnapshot Snapshot(Stripe.Subscription s)
    {
        var item = s.Items?.Data?.FirstOrDefault();
        var (tier, period, region) = TierOf(item?.Price?.LookupKey);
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
            ParseMetadata(s.Metadata),
            region,
            item?.Quantity is { } quantity and > 0 ? (int)Math.Min(quantity, int.MaxValue) : 1);
    }

    /// <summary>The tier, period and region a recurring price's lookup key sells (the prepaid one-time keys are not subscriptions).</summary>
    private (BillingTier?, BillingPeriod?, PriceRegion?) TierOf(string? lookupKey)
    {
        if (lookupKey is null)
        {
            return (null, null, null);
        }

        foreach (var entry in Keys.All())
        {
            if (!entry.Prepaid && string.Equals(entry.Key, lookupKey, StringComparison.Ordinal))
            {
                return (entry.Tier, entry.Period, entry.Region);
            }
        }

        return (null, null, null);
    }

    private string LookupKey(PriceRegion region, BillingTier tier, BillingPeriod period, PaymentMethodGroup group)
    {
        var key = Keys.For(region).For(tier, period, group == PaymentMethodGroup.Prepaid);
        return string.IsNullOrWhiteSpace(key)
            ? throw new PaymentProviderException($"Billing:Stripe:LookupKeys:{region} has no key for {tier} {period}.")
            : key;
    }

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

            // Stripe accepts at most 10 lookup keys per list call: load every configured key in chunks.
            var keys = Keys.All().Select(e => e.Key).Append(lookupKey).Distinct(StringComparer.Ordinal).ToList();
            foreach (var chunk in keys.Chunk(10))
            {
                var prices = await Client.V1.Prices.ListAsync(
                    new PriceListOptions { LookupKeys = [.. chunk], Active = true, Limit = 10 },
                    cancellationToken: cancellationToken);
                foreach (var price in prices.Data.Where(p => p.LookupKey is not null))
                {
                    _prices[price.LookupKey] = price;
                }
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

    /// <summary>
    /// An existing customer without an address country gets <paramref name="country"/> (so Checkout pre-selects it); an
    /// address the customer already has (entered at an earlier checkout) is never overwritten.
    /// </summary>
    private async Task<string> WithCountryAsync(Customer existing, string? country, CancellationToken cancellationToken)
    {
        if (country is null || !string.IsNullOrEmpty(existing.Address?.Country))
        {
            return existing.Id;
        }

        var updated = await Client.V1.Customers.UpdateAsync(
            existing.Id,
            new CustomerUpdateOptions { Address = new AddressOptions { Country = country } },
            cancellationToken: cancellationToken);
        return updated.Id;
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
        catch (StripeException ex) when (string.Equals(ex.StripeError?.Code, VatNumberRejectionCode, StringComparison.Ordinal))
        {
            LogStripeVatNumberRejected(logger, (int)ex.HttpStatusCode);
            throw new PaymentVatNumberRejectedException(); // without the Stripe exception: its message may repeat the number
        }
        catch (StripeException ex) when (IsCountryRejection(ex.StripeError?.Type, ex.StripeError?.Code, ex.StripeError?.Param)
            && !TaxConfigurationErrorCodes.Contains(ex.StripeError?.Code ?? string.Empty))
        {
            // Checked before the message-based tax set-up test: a customer-location error must never read as an operator problem.
            LogStripeCountryRejected(logger, ex.StripeError?.Code, ex.StripeError?.Param, (int)ex.HttpStatusCode);
            throw new PaymentCountryUnsupportedException($"Stripe refused the billing location ({ex.StripeError?.Code ?? "unknown"}).", ex);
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
        catch (Exception ex) when (IsConnectionFailure(ex))
        {
            LogStripeUnreachable(logger, ex);
            throw new PaymentProviderUnreachableException("The connection to Stripe was lost.", ex);
        }
    }

    /// <summary>
    /// True when no answer came from Stripe: the connection failed or broke, or the HTTP client's own timeout passed (its
    /// <see cref="TaskCanceledException"/> carries a <see cref="TimeoutException"/>). A call the caller cancelled is not one.
    /// </summary>
    internal static bool IsConnectionFailure(Exception exception) =>
        exception is HttpRequestException or IOException or TaskCanceledException { InnerException: TimeoutException };

    /// <summary>Stripe refuses a tax id whose format it does not accept.</summary>
    private const string VatNumberRejectionCode = "tax_id_invalid";

    /// <summary>
    /// Stripe error codes that mean the <b>account's</b> tax set-up is incomplete, so a tax calculation or an
    /// automatic-tax Checkout session cannot be created. Customer-side tax errors (e.g. <c>customer_tax_location_invalid</c>:
    /// 400 through <see cref="IsCountryRejection"/>) and transient ones (<c>taxes_calculation_failed</c>: 502) are not in this list.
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

    /// <summary>
    /// Stripe error codes that mean the <b>customer's</b> billing location cannot be taxed (e.g. a US address without a
    /// postcode): answered 400 <c>billing-country-unsupported</c> (choose another country), not 502.
    /// </summary>
    internal static readonly IReadOnlySet<string> CountryRejectionCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        "customer_tax_location_invalid",
        "postal_code_invalid",
    };

    /// <summary>
    /// True for an <c>invalid_request_error</c> about the billing location FridgeFork sent: a known code, or a parameter of
    /// the tax calculation's customer address (<c>customer_details[address]…</c>) or of the customer's address
    /// (<c>address[…]</c>). Every other invalid request (a FridgeFork bug or set-up problem) keeps the 502 mapping, and
    /// account tax set-up errors (<see cref="IsTaxConfigurationError"/>) are checked first.
    /// </summary>
    internal static bool IsCountryRejection(string? type, string? code, string? param)
    {
        if (!string.Equals(type, "invalid_request_error", StringComparison.Ordinal))
        {
            return false;
        }

        if (code is not null && CountryRejectionCodes.Contains(code))
        {
            return true;
        }

        return param is not null
            && (param.StartsWith("customer_details[address]", StringComparison.Ordinal)
                || param.StartsWith("customer_details[ip_address]", StringComparison.Ordinal)
                || param.StartsWith("address[", StringComparison.Ordinal)
                || string.Equals(param, "address", StringComparison.Ordinal));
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "The connection to Stripe was lost or timed out; the outcome of the call is unknown")]
    private static partial void LogStripeUnreachable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stripe did not tell whether refund {RefundId} was made; it stays pending and can be repeated")]
    private static partial void LogStripeRefundUnknown(ILogger logger, Guid refundId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stripe answered refund {RefundId} with an error but has made it")]
    private static partial void LogStripeRefundMade(ILogger logger, Guid refundId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stripe refused a VAT number: tax_id_invalid (HTTP {StatusCode})")]
    private static partial void LogStripeVatNumberRejected(ILogger logger, int statusCode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stripe refused the billing location: {ErrorCode} {ErrorParam} (HTTP {StatusCode}); answered 400 billing-country-unsupported")]
    private static partial void LogStripeCountryRejected(ILogger logger, string? errorCode, string? errorParam, int statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message =
        "Stripe refused the call because Stripe Tax is not set up ({ErrorCode}, HTTP {StatusCode}). Checkout answers 503 " +
        "tax-not-configured until an operator activates Stripe Tax in the Stripe Dashboard (Settings > Tax: head office " +
        "address, tax registrations).")]
    private static partial void LogStripeTaxNotConfigured(ILogger logger, string? errorCode, int statusCode);
}

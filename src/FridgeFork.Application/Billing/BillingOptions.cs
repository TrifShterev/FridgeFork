namespace FridgeFork.Application.Billing;

/// <summary>Which payment gateway <c>AddPayments()</c> registers.</summary>
public enum BillingProvider
{
    /// <summary>In memory, deterministic; completes checkouts through the Testing-only endpoint (the default).</summary>
    Fake = 0,

    /// <summary>Stripe Billing (needs <c>Billing:Stripe:SecretKey</c> and <c>WebhookSecret</c> from user-secrets / env).</summary>
    Stripe = 1,
}

/// <summary>
/// The <c>Billing</c> configuration section. Registered as a singleton by the API (read lazily from configuration, so test
/// hosts override it per test), with these defaults when the section or a value is missing. Every legal switch defaults to
/// the consumer-friendly side: no checkout, no compensation, the "start now" box pre-ticked (so compensation never applies).
/// </summary>
public sealed record BillingOptions
{
    public const string SectionName = "Billing";

    /// <summary><c>Billing:Provider</c>: Fake (default; Testing) or Stripe.</summary>
    public BillingProvider Provider { get; init; } = BillingProvider.Fake;

    /// <summary>
    /// <c>Billing:CheckoutEnabled</c> (default false): while false the checkout endpoints answer 403 <c>feature-disabled</c>
    /// and the web app keeps today's "request a plan" flow. Webhooks, cancel and resume keep working either way.
    /// </summary>
    public bool CheckoutEnabled { get; init; }

    /// <summary>The provider can be called: the fake always, Stripe only with a secret key.</summary>
    public bool ProviderConfigured => Provider != BillingProvider.Stripe || !string.IsNullOrWhiteSpace(Stripe.SecretKey);

    /// <summary><c>Billing:Stripe:*</c>.</summary>
    public StripeBillingOptions Stripe { get; init; } = new();

    /// <summary><c>Billing:Fake:*</c> (the fake gateway only).</summary>
    public FakeBillingOptions Fake { get; init; } = new();

    /// <summary><c>Billing:Withdrawal:*</c>.</summary>
    public WithdrawalOptions Withdrawal { get; init; } = new();

    /// <summary><c>Billing:RenewalReminders:*</c> (prepaid years).</summary>
    public RenewalReminderOptions RenewalReminders { get; init; } = new();

    /// <summary><c>Billing:Jobs:*</c>: the billing job <c>POST /ops/jobs/billing</c> (deferred prepaid starts, ended prepaid years, unsent confirmations).</summary>
    public BillingJobOptions Jobs { get; init; } = new();

    /// <summary><c>Billing:PrepaidTrial:*</c>: the 7-day trial of a prepaid year (MobilePay, bank transfer), paid through the link in the contract confirmation.</summary>
    public PrepaidTrialOptions PrepaidTrial { get; init; } = new();

    /// <summary>
    /// <c>Billing:BusinessCheckoutLinkDays</c> (default 14, 1..60): how long the Business checkout link a SuperAdmin sends to a
    /// company admin works.
    /// </summary>
    public int BusinessCheckoutLinkDays { get; init; } = 14;

    /// <summary>
    /// <c>Billing:AccessGraceDays</c> (default 3, 0..14): auto-renewing subscriptions get <c>ProExpiresAt</c> = period end +
    /// this many days, so a late SEPA debit or a payment retry does not cut access. Prepaid years get no grace. An ended or
    /// withdrawn subscription still removes access at once.
    /// </summary>
    public int AccessGraceDays { get; init; } = 3;

    /// <summary>The plan expiry of an auto-renewing period that ends at <paramref name="periodEndUtc"/>.</summary>
    public DateTime AutoRenewAccessUntil(DateTime periodEndUtc) => periodEndUtc.AddDays(Math.Clamp(AccessGraceDays, 0, 14));

    /// <summary>
    /// The plan expiry (<c>ProExpiresAt</c> / <c>BusinessExpiresAt</c>) of <paramref name="subscription"/>'s period (or trial)
    /// ending at <paramref name="periodEndUtc"/>: + <see cref="AccessGraceDays"/> only while it will renew
    /// (<see cref="BillingPlans.WillRenew"/>), because the grace only covers a late renewal payment. A cancelled subscription
    /// (also a cancelled trial) or a prepaid year ends exactly at <paramref name="periodEndUtc"/>.
    /// </summary>
    public DateTime AccessUntil(Domain.Billing.Subscription subscription, DateTime periodEndUtc) =>
        BillingPlans.WillRenew(subscription) ? AutoRenewAccessUntil(periodEndUtc) : periodEndUtc;
}

/// <summary>The billing job (<see cref="Ops.RunBillingJobHandler"/>); an external scheduler calls it hourly.</summary>
public sealed record BillingJobOptions
{
    /// <summary>
    /// <c>Billing:Jobs:Enabled</c> (default true; false in Testing, where tests call the handlers directly): start prepaid
    /// years whose deferred start has come, end prepaid years that are over, re-send unsent confirmations, stop the renewal of
    /// deleted accounts.
    /// </summary>
    public bool Enabled { get; init; } = true;

    /// <summary><c>Billing:Jobs:BatchSize</c> (default 100): rows per step and run.</summary>
    public int BatchSize { get; init; } = 100;
}

/// <summary>The Stripe settings. The secret key and webhook secret come from user-secrets or environment variables only.</summary>
public sealed record StripeBillingOptions
{
    /// <summary><c>Billing:Stripe:SecretKey</c> (<c>sk_test_…</c> / a restricted <c>rk_live_…</c> key). Never logged.</summary>
    public string? SecretKey { get; init; }

    /// <summary><c>Billing:Stripe:WebhookSecret</c> (<c>whsec_…</c>, from <c>stripe listen</c> or the Dashboard endpoint). Never logged.</summary>
    public string? WebhookSecret { get; init; }

    /// <summary><c>Billing:Stripe:LookupKeys:*</c>: the price lookup keys (not price ids) created by <c>docs/billing/stripe-setup.ps1</c>.</summary>
    public StripeLookupKeys LookupKeys { get; init; } = new();

    /// <summary><c>Billing:Stripe:AutomaticTax</c> (default true): Stripe Tax computes the VAT at checkout and on every invoice.</summary>
    public bool AutomaticTax { get; init; } = true;

    /// <summary>
    /// <c>Billing:Stripe:BankTransferCountry</c> (default NL): the country of the EUR virtual IBAN for bank transfers; Stripe
    /// accepts DE, FR, IE or NL only.
    /// </summary>
    public string BankTransferCountry { get; init; } = "NL";

    /// <summary>
    /// <c>Billing:Stripe:TaxCode</c> (default <c>txcd_10103000</c>, SaaS for personal use): the tax code of consumer quotes. The
    /// Stripe prices carry their own product tax code (Business: <c>txcd_10103001</c>).
    /// </summary>
    public string TaxCode { get; init; } = "txcd_10103000";

    /// <summary>
    /// <c>Billing:Stripe:BusinessTaxCode</c> (default <c>txcd_10103001</c>, SaaS for business use): the tax code of Business
    /// quotes (the Business product carries the same code).
    /// </summary>
    public string BusinessTaxCode { get; init; } = "txcd_10103001";

    /// <summary><c>Billing:Stripe:CheckoutSessionMinutes</c> (default 60, Stripe allows 30..1,440): how long a checkout link works.</summary>
    public int CheckoutSessionMinutes { get; init; } = 60;

    /// <summary><c>Billing:Stripe:WebhookToleranceSeconds</c> (default 300): the accepted age of a webhook signature.</summary>
    public int WebhookToleranceSeconds { get; init; } = 300;

    public override string ToString() => "StripeBillingOptions { }";
}

/// <summary>
/// The Stripe price lookup keys per price region (<c>Billing:Stripe:LookupKeys:{Europe,Bulgaria}:*</c>). Every price is
/// <b>tax-inclusive</b> (<c>tax_behavior=inclusive</c>): the buyer pays the listed amount and Stripe Tax works the VAT out of it.
/// The defaults are the keys <c>docs/billing/stripe-setup.ps1</c> creates.
/// </summary>
public sealed record StripeLookupKeys
{
    /// <summary><c>Billing:Stripe:LookupKeys:Europe:*</c> (suffix <c>_eu</c>).</summary>
    public RegionLookupKeys Europe { get; init; } = RegionLookupKeys.WithSuffix("eu");

    /// <summary><c>Billing:Stripe:LookupKeys:Bulgaria:*</c> (suffix <c>_bg</c>).</summary>
    public RegionLookupKeys Bulgaria { get; init; } = RegionLookupKeys.WithSuffix("bg");

    /// <summary>The keys of <paramref name="region"/> (Europe for any other value).</summary>
    public RegionLookupKeys For(Domain.Billing.PriceRegion region) =>
        (region == Domain.Billing.PriceRegion.Bulgaria ? Bulgaria : Europe) ?? RegionLookupKeys.WithSuffix(region == Domain.Billing.PriceRegion.Bulgaria ? "bg" : "eu");

    /// <summary>Every configured key with its region, tier, period and whether it is the prepaid (one-time) year.</summary>
    public IEnumerable<(string Key, Domain.Billing.PriceRegion Region, Domain.Billing.BillingTier Tier, Domain.Billing.BillingPeriod Period, bool Prepaid)> All()
    {
        foreach (var region in new[] { Domain.Billing.PriceRegion.Europe, Domain.Billing.PriceRegion.Bulgaria })
        {
            foreach (var entry in For(region).Entries())
            {
                yield return (entry.Key, region, entry.Tier, entry.Period, entry.Prepaid);
            }
        }
    }
}

/// <summary>The Stripe price lookup keys of one region.</summary>
public sealed record RegionLookupKeys
{
    public string ProMonthly { get; init; } = string.Empty;

    public string ProYearly { get; init; } = string.Empty;

    /// <summary>One-time price for the prepaid Pro year (Checkout <c>mode=payment</c>).</summary>
    public string ProYearlyPrepaid { get; init; } = string.Empty;

    public string PremiumMonthly { get; init; } = string.Empty;

    public string PremiumYearly { get; init; } = string.Empty;

    /// <summary>One-time price for the prepaid Premium year.</summary>
    public string PremiumYearlyPrepaid { get; init; } = string.Empty;

    /// <summary>Business, per kitchen (quantity = kitchens), monthly.</summary>
    public string BusinessMonthly { get; init; } = string.Empty;

    /// <summary>Business, per kitchen, yearly.</summary>
    public string BusinessYearly { get; init; } = string.Empty;

    /// <summary>The keys <c>stripe-setup.ps1</c> creates for a region suffix (<c>eu</c>, <c>bg</c>), e.g. <c>pro_monthly_eu</c>.</summary>
    public static RegionLookupKeys WithSuffix(string suffix) => new()
    {
        ProMonthly = $"pro_monthly_{suffix}",
        ProYearly = $"pro_yearly_{suffix}",
        ProYearlyPrepaid = $"pro_yearly_prepaid_{suffix}",
        PremiumMonthly = $"premium_monthly_{suffix}",
        PremiumYearly = $"premium_yearly_{suffix}",
        PremiumYearlyPrepaid = $"premium_yearly_prepaid_{suffix}",
        BusinessMonthly = $"business_monthly_{suffix}",
        BusinessYearly = $"business_yearly_{suffix}",
    };

    /// <summary>
    /// The key of a tier, period and payment kind. Prepaid is yearly only and Business has no prepaid price:
    /// <see cref="ArgumentException"/> for those.
    /// </summary>
    public string For(Domain.Billing.BillingTier tier, Domain.Billing.BillingPeriod period, bool prepaid) => (tier, period, prepaid) switch
    {
        (_, Domain.Billing.BillingPeriod.Monthly, true) => throw new ArgumentException("Prepaid is yearly only.", nameof(prepaid)),
        (Domain.Billing.BillingTier.Business, _, true) => throw new ArgumentException("Business has no prepaid price.", nameof(prepaid)),
        (Domain.Billing.BillingTier.Pro, Domain.Billing.BillingPeriod.Monthly, _) => ProMonthly,
        (Domain.Billing.BillingTier.Pro, _, false) => ProYearly,
        (Domain.Billing.BillingTier.Pro, _, true) => ProYearlyPrepaid,
        (Domain.Billing.BillingTier.Premium, Domain.Billing.BillingPeriod.Monthly, _) => PremiumMonthly,
        (Domain.Billing.BillingTier.Premium, _, false) => PremiumYearly,
        (Domain.Billing.BillingTier.Premium, _, true) => PremiumYearlyPrepaid,
        (Domain.Billing.BillingTier.Business, Domain.Billing.BillingPeriod.Monthly, _) => BusinessMonthly,
        _ => BusinessYearly,
    };

    /// <summary>Every key of the region with what it sells (empty keys left out).</summary>
    public IEnumerable<(string Key, Domain.Billing.BillingTier Tier, Domain.Billing.BillingPeriod Period, bool Prepaid)> Entries()
    {
        (string Key, Domain.Billing.BillingTier Tier, Domain.Billing.BillingPeriod Period, bool Prepaid)[] all =
        [
            (ProMonthly, Domain.Billing.BillingTier.Pro, Domain.Billing.BillingPeriod.Monthly, false),
            (ProYearly, Domain.Billing.BillingTier.Pro, Domain.Billing.BillingPeriod.Yearly, false),
            (ProYearlyPrepaid, Domain.Billing.BillingTier.Pro, Domain.Billing.BillingPeriod.Yearly, true),
            (PremiumMonthly, Domain.Billing.BillingTier.Premium, Domain.Billing.BillingPeriod.Monthly, false),
            (PremiumYearly, Domain.Billing.BillingTier.Premium, Domain.Billing.BillingPeriod.Yearly, false),
            (PremiumYearlyPrepaid, Domain.Billing.BillingTier.Premium, Domain.Billing.BillingPeriod.Yearly, true),
            (BusinessMonthly, Domain.Billing.BillingTier.Business, Domain.Billing.BillingPeriod.Monthly, false),
            (BusinessYearly, Domain.Billing.BillingTier.Business, Domain.Billing.BillingPeriod.Yearly, false),
        ];
        return all.Where(e => !string.IsNullOrWhiteSpace(e.Key));
    }
}

/// <summary>The fake gateway's settings.</summary>
public sealed record FakeBillingOptions
{
    /// <summary><c>Billing:Fake:WebhookSecret</c>: the HMAC key of fake webhook signatures (tests sign with it).</summary>
    public string WebhookSecret { get; init; } = "whsec_fake_fridgefork";
}

/// <summary>The statutory withdrawal rules (CRD art. 9–16). Every point needs lawyer review before production.</summary>
public sealed record WithdrawalOptions
{
    /// <summary><c>Billing:Withdrawal:PeriodDays</c> (default 14).</summary>
    public int PeriodDays { get; init; } = 14;

    /// <summary><c>Billing:Withdrawal:TimeZone</c> (default Europe/Helsinki): whose "end of day" the deadline is.</summary>
    public string TimeZone { get; init; } = "Europe/Helsinki";

    /// <summary>
    /// <c>Billing:Withdrawal:ProportionateCompensationEnabled</c> (default false; off until legal sign-off): whether a
    /// withdrawal may deduct the art. 14(3) compensation at all.
    /// </summary>
    public bool ProportionateCompensationEnabled { get; init; }

    /// <summary>
    /// <c>Billing:Withdrawal:StartNowDefaultTicked</c> (default true). Since the deferred start was removed (D7) there is no
    /// box: every consent is stored with <c>InitiallyTicked</c> = true, so none qualifies for compensation. Kept only for the
    /// withdrawal rules engine and the calculation record; the quote no longer returns it.
    /// </summary>
    public bool StartNowDefaultTicked { get; init; } = true;

    /// <summary><c>Billing:Withdrawal:ApprovedConsentWordingVersions</c>: consent wordings a lawyer approved (compensation needs one).</summary>
    public IReadOnlyList<string> ApprovedConsentWordingVersions { get; init; } = [];

    /// <summary>The deadline's time zone; falls back to UTC when the id is unknown on this machine.</summary>
    public TimeZoneInfo ResolveTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(TimeZone);
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.Utc;
        }
        catch (InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }
}

/// <summary>
/// The trial of a prepaid year (D5): the buyer gets access for <c>Plans:TrialDays</c> without paying. The contract confirmation
/// has the link to pay for the year at once; the billing job (<c>Billing:Jobs:Enabled</c>) reminds those who have not paid on the
/// configured days, and an unpaid trial ends at its end.
/// </summary>
public sealed record PrepaidTrialOptions
{
    /// <summary>
    /// <c>Billing:PrepaidTrial:PayLinkDays</c>: the trial days (counted from the start, day 0) on which a reminder with the pay
    /// link is e-mailed while the year is unpaid; empty (the default) means days 4 and 6. (Empty by default because the configuration binder appends to a
    /// non-empty default list.)
    /// </summary>
    public IReadOnlyList<int> PayLinkDays { get; init; } = [];

    /// <summary>The effective reminder days, smallest first, each 1..60.</summary>
    public IReadOnlyList<int> EffectivePayLinkDays() =>
        [.. (PayLinkDays.Count == 0 ? [4, 6] : PayLinkDays).Where(d => d is >= 1 and <= 60).Distinct().Order()];
}

/// <summary>Reminder e-mails before a prepaid year ends (W2c).</summary>
public sealed record RenewalReminderOptions
{
    /// <summary><c>Billing:RenewalReminders:Enabled</c> (default false): e-mail a renewal link before a prepaid year ends.</summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// <c>Billing:RenewalReminders:DaysBefore</c>: the reminder days before the year ends; empty (the default) means 14 and 3.
    /// (Empty by default because the configuration binder appends to a non-empty default list.)
    /// </summary>
    public IReadOnlyList<int> DaysBefore { get; init; } = [];

    /// <summary>The effective reminder days, largest first, each 1..60.</summary>
    public IReadOnlyList<int> EffectiveDaysBefore() =>
        [.. (DaysBefore.Count == 0 ? [14, 3] : DaysBefore).Where(d => d is >= 1 and <= 60).Distinct().OrderDescending()];

    /// <summary><c>Billing:RenewalReminders:LinkValidDaysAfterEnd</c> (default 30): how long after the year's end the renewal link still works.</summary>
    public int LinkValidDaysAfterEnd { get; init; } = 30;
}

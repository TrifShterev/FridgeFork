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

    /// <summary><c>Billing:Stripe:*</c>.</summary>
    public StripeBillingOptions Stripe { get; init; } = new();

    /// <summary><c>Billing:Fake:*</c> (the fake gateway only).</summary>
    public FakeBillingOptions Fake { get; init; } = new();

    /// <summary><c>Billing:Withdrawal:*</c>.</summary>
    public WithdrawalOptions Withdrawal { get; init; } = new();

    /// <summary><c>Billing:RenewalReminders:*</c> (prepaid years).</summary>
    public RenewalReminderOptions RenewalReminders { get; init; } = new();

    /// <summary><c>Billing:Jobs:*</c>: the billing background job (deferred prepaid starts, ended prepaid years, unsent confirmations).</summary>
    public BillingJobOptions Jobs { get; init; } = new();

    /// <summary>
    /// <c>Billing:AccessGraceDays</c> (default 3, 0..14): auto-renewing subscriptions get <c>ProExpiresAt</c> = period end +
    /// this many days, so a late SEPA debit or a payment retry does not cut access. Prepaid years get no grace. An ended or
    /// withdrawn subscription still removes access at once.
    /// </summary>
    public int AccessGraceDays { get; init; } = 3;

    /// <summary>The plan expiry of an auto-renewing period that ends at <paramref name="periodEndUtc"/>.</summary>
    public DateTime AutoRenewAccessUntil(DateTime periodEndUtc) => periodEndUtc.AddDays(Math.Clamp(AccessGraceDays, 0, 14));
}

/// <summary>The billing background job (<c>BillingJobsWorker</c>).</summary>
public sealed record BillingJobOptions
{
    /// <summary>
    /// <c>Billing:Jobs:Enabled</c> (default true; false in Testing, where tests call the handlers directly): start prepaid
    /// years whose deferred start has come, end prepaid years that are over, re-send unsent confirmations.
    /// </summary>
    public bool Enabled { get; init; } = true;

    /// <summary><c>Billing:Jobs:InitialDelayMinutes</c> (default 2): no database call before this, so start-up and the build-time OpenAPI run stay light.</summary>
    public int InitialDelayMinutes { get; init; } = 2;

    /// <summary><c>Billing:Jobs:IntervalMinutes</c> (default 15, at least 1).</summary>
    public int IntervalMinutes { get; init; } = 15;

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

    /// <summary><c>Billing:Stripe:TaxCode</c> (default <c>txcd_10103000</c>, SaaS for personal use): the tax code of quotes.</summary>
    public string TaxCode { get; init; } = "txcd_10103000";

    /// <summary><c>Billing:Stripe:CheckoutSessionMinutes</c> (default 60, Stripe allows 30..1,440): how long a checkout link works.</summary>
    public int CheckoutSessionMinutes { get; init; } = 60;

    /// <summary><c>Billing:Stripe:WebhookToleranceSeconds</c> (default 300): the accepted age of a webhook signature.</summary>
    public int WebhookToleranceSeconds { get; init; } = 300;

    public override string ToString() => "StripeBillingOptions { }";
}

/// <summary>The Stripe price lookup keys per plan.</summary>
public sealed record StripeLookupKeys
{
    public string ProMonthly { get; init; } = "pro_monthly";

    public string ProYearly { get; init; } = "pro_yearly";

    public string PremiumMonthly { get; init; } = "premium_monthly";

    public string PremiumYearly { get; init; } = "premium_yearly";

    /// <summary>One-time price for the prepaid Pro year (Checkout <c>mode=payment</c>).</summary>
    public string ProYearlyPrepaid { get; init; } = "pro_yearly_prepaid";

    /// <summary>One-time price for the prepaid Premium year.</summary>
    public string PremiumYearlyPrepaid { get; init; } = "premium_yearly_prepaid";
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
    /// <c>Billing:Withdrawal:StartNowDefaultTicked</c> (default true, a user decision): the "start now" box is shown ticked.
    /// A pre-ticked box is not an express request, so consents given while this is true never qualify for compensation.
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

using System.Text.Json;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Abstractions.Users;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Billing;

/// <summary>What one run of a billing job step did.</summary>
/// <param name="Processed">Rows acted on.</param>
/// <param name="Failed">Rows that failed (logged; retried next run).</param>
public sealed record BillingJobResult(int Processed, int Failed);

/// <summary>
/// Job step: prepaid years whose deferred start has come (<see cref="IBillingStore.ListPrepaidDueToStartAsync"/>: paid,
/// PendingStart, <c>ServiceStartsAt</c> ≤ now) become Active and grant the tier until the year's end. Audited
/// (<c>billing.prepaid-started</c>). A year whose payment was refunded in full never starts: it becomes Ended. The customer
/// does not wait for this step (<see cref="PrepaidYears"/> already gives access by the clock); it writes the same result
/// down. The row becomes Active last: until then the next run finds it again and finishes what is missing. Each row is read
/// again under its customer lock (<see cref="SubscriptionWrites"/>); one that is not due any more is skipped and not counted.
/// Called by the billing job and directly by tests.
/// </summary>
public sealed partial class StartDuePrepaidHandler(
    IBillingStore store,
    SubscriptionWrites writes,
    SubscriptionAccess access,
    BillingAudit audit,
    BillingOptions options,
    TimeProvider timeProvider,
    ILogger<StartDuePrepaidHandler> logger)
{
    public async Task<BillingJobResult> HandleAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var due = await store.ListPrepaidDueToStartAsync(now, Math.Clamp(options.Jobs.BatchSize, 1, 1000), cancellationToken);
        int processed = 0, failed = 0;
        foreach (var subscription in due)
        {
            try
            {
                if (await writes.WithCurrentAsync(subscription, (row, ct) => StartAsync(row, now, ct), cancellationToken))
                {
                    processed++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogStartFailed(logger, ex, subscription.Id);
                failed++;
            }
        }

        return new BillingJobResult(processed, failed);
    }

    /// <summary>False when the row is not due any more (the conditions of <see cref="IBillingStore.ListPrepaidDueToStartAsync"/>).</summary>
    private async Task<bool> StartAsync(Subscription subscription, DateTime now, CancellationToken cancellationToken)
    {
        if (subscription is not { Status: SubscriptionStatus.PendingStart, RenewalMode: RenewalMode.Prepaid, ServiceStartsAt: { } start }
            || start > now
            || !await store.HasPaymentsAsync(subscription.Id, cancellationToken))
        {
            return false;
        }

        var payment = await store.FindInitialPaymentAsync(subscription.Id, cancellationToken);
        if (payment is not null && PrepaidYears.IsRefunded(payment))
        {
            subscription.Status = SubscriptionStatus.Ended;
            subscription.CanceledAt ??= now;
            await store.UpdateSubscriptionAsync(subscription, cancellationToken);
            LogRefundedYearEnded(logger, subscription.Id);
            return true;
        }

        subscription.Status = SubscriptionStatus.Active;
        subscription.ServiceStartedAt ??= start;
        subscription.CurrentPeriodStart ??= payment?.PeriodStart ?? start;
        subscription.CurrentPeriodEnd ??= payment?.PeriodEnd ?? start.AddYears(1);
        await access.GrantAsync(subscription, subscription.CurrentPeriodEnd.Value, "prepaid-start", cancellationToken);
        await audit.WriteOnceAsync(
            new AuditEntry(
                null,
                AuditActions.BillingPrepaidStarted,
                "Subscription",
                subscription.Id.ToString(),
                null,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["accessUntil"] = Utc.From(subscription.CurrentPeriodEnd.Value),
                })),
            cancellationToken);
        await store.UpdateSubscriptionAsync(subscription, cancellationToken);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Prepaid subscription {SubscriptionId} was refunded in full before its start; ended without access")]
    private static partial void LogRefundedYearEnded(ILogger logger, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Starting prepaid subscription {SubscriptionId} failed; retried next run")]
    private static partial void LogStartFailed(ILogger logger, Exception exception, Guid subscriptionId);
}

/// <summary>
/// Job step: Active prepaid years whose period is over become Ended (the plan itself already lapsed with
/// <c>ProExpiresAt</c>; a renewal that started meanwhile keeps its own access), so the account can buy again. Each row is read
/// again under its customer lock (<see cref="SubscriptionWrites"/>); one that is not over any more is skipped and not counted.
/// </summary>
public sealed partial class EndExpiredPrepaidHandler(
    IBillingStore store,
    SubscriptionWrites writes,
    BillingOptions options,
    TimeProvider timeProvider,
    ILogger<EndExpiredPrepaidHandler> logger)
{
    private static readonly DateTime Epoch = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public async Task<BillingJobResult> HandleAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var over = await store.ListPrepaidEndingAsync(Epoch, now, Math.Clamp(options.Jobs.BatchSize, 1, 1000), cancellationToken);
        int processed = 0, failed = 0;
        foreach (var subscription in over)
        {
            try
            {
                if (await writes.WithCurrentAsync(subscription, (row, ct) => EndAsync(row, now, ct), cancellationToken))
                {
                    processed++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogEndFailed(logger, ex, subscription.Id);
                failed++;
            }
        }

        return new BillingJobResult(processed, failed);
    }

    /// <summary>False when the row is not over any more.</summary>
    private async Task<bool> EndAsync(Subscription subscription, DateTime now, CancellationToken cancellationToken)
    {
        if (!PrepaidYears.IsOver(subscription, now))
        {
            return false;
        }

        subscription.Status = SubscriptionStatus.Ended;
        await store.UpdateSubscriptionAsync(subscription, cancellationToken);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Ending the finished prepaid subscription {SubscriptionId} failed; retried next run")]
    private static partial void LogEndFailed(ILogger logger, Exception exception, Guid subscriptionId);
}

/// <summary>
/// Job step: re-sends the durable contract confirmation (CRD art. 8(7)) for consents linked to a subscription whose
/// confirmation was never recorded (a mail failure at webhook time), oldest first. Consents younger than 10 minutes are
/// left to the webhook still running, and so is one that a webhook is sending at this moment: both sides claim the consent
/// before they send (<see cref="SubscriptionAccess.SendConfirmationAsync"/>). A claim that was given back after a failed send,
/// or is older than 10 minutes, is free again. A contract that is over by now (withdrawn, ended) gets no confirmation any more.
/// </summary>
public sealed class ResendConfirmationsHandler(IBillingStore store, SubscriptionAccess access, BillingOptions options, TimeProvider timeProvider)
{
    public async Task<BillingJobResult> HandleAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var consents = await store.ListUnconfirmedConsentsAsync(now.AddMinutes(-10), Math.Clamp(options.Jobs.BatchSize, 1, 1000), cancellationToken);
        int processed = 0, failed = 0;
        foreach (var consent in consents)
        {
            if (consent.SubscriptionId is not { } id || await store.GetSubscriptionAsync(id, cancellationToken) is not { } subscription
                || subscription.Status is SubscriptionStatus.Withdrawn or SubscriptionStatus.Ended)
            {
                continue;
            }

            switch (await access.SendConfirmationAsync(subscription, consent, cancellationToken))
            {
                case ConfirmationOutcome.Sent or ConfirmationOutcome.AlreadySent:
                    processed++;
                    break;
                case ConfirmationOutcome.Failed:
                    failed++;
                    break;
                case ConfirmationOutcome.InProgress:
                    break; // a webhook is sending it: neither done nor failed here
            }
        }

        return new BillingJobResult(processed, failed);
    }
}

/// <summary>
/// Job step (only with <c>Billing:RenewalReminders:Enabled</c>): e-mails a renewal link 14 and 3 days
/// (<c>Billing:RenewalReminders:DaysBefore</c>) before a prepaid year ends. Each subscription gets each reminder once
/// (<see cref="IBillingStore.TryClaimRenewalReminderAsync"/>; when the job ran late, only the nearest reminder is sent and
/// the earlier ones are claimed silently). Skipped: accounts that renewed already (a later prepaid year exists), deleted
/// accounts, company members and staff. Sends nothing while the store cannot record claims.
/// </summary>
public sealed partial class SendPrepaidRenewalRemindersHandler(
    IBillingStore store,
    IUserAdministration users,
    IUserAccounts accounts,
    PrepaidPayLinks links,
    IEmailSender email,
    BillingOptions options,
    AppOptions app,
    TimeProvider timeProvider,
    ILogger<SendPrepaidRenewalRemindersHandler> logger)
{
    /// <summary>The renewal endpoint's path at the API (<see cref="AppOptions.NormalizedApiBaseUrl"/>).</summary>
    public const string RenewPath = "/api/v1/billing/renew";

    public async Task<BillingJobResult> HandleAsync(CancellationToken cancellationToken)
    {
        var reminders = options.RenewalReminders;
        if (!reminders.Enabled || app.NormalizedApiBaseUrl() is null)
        {
            return new BillingJobResult(0, 0);
        }

        if (!store.SupportsRenewalReminderClaims)
        {
            LogNoClaims(logger);
            return new BillingJobResult(0, 0);
        }

        var stages = reminders.EffectiveDaysBefore(); // largest first
        if (stages.Count == 0)
        {
            return new BillingJobResult(0, 0);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var ending = await store.ListPrepaidEndingAsync(now, now.AddDays(stages[0]), Math.Clamp(options.Jobs.BatchSize, 1, 1000), cancellationToken);
        int processed = 0, failed = 0;
        foreach (var subscription in ending)
        {
            try
            {
                if (await SendForAsync(subscription, stages, now, cancellationToken))
                {
                    processed++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogReminderFailed(logger, ex, subscription.Id);
                failed++;
            }
        }

        return new BillingJobResult(processed, failed);
    }

    private async Task<bool> SendForAsync(Subscription subscription, IReadOnlyList<int> stages, DateTime now, CancellationToken ct)
    {
        if (subscription.CurrentPeriodEnd is not { } end
            || links.Create(subscription, end.AddDays(Math.Clamp(options.RenewalReminders.LinkValidDaysAfterEnd, 1, 90))) is not { } url)
        {
            return false;
        }

        // The nearest stage that has been reached: e.g. 2 days left → the 3-day reminder.
        var left = end - now;
        var stage = stages.Where(d => left <= TimeSpan.FromDays(d)).DefaultIfEmpty(-1).Min();
        if (stage < 0)
        {
            return false;
        }

        var renewed = (await store.ListSubscriptionsAsync(subscription.UserId, ct))
            .Any(s => s.Id != subscription.Id && s.ContractConcludedAt > subscription.ContractConcludedAt && BillingPlans.IsRunning(s.Status));
        var target = await users.FindAsync(subscription.UserId, ct);
        var account = await accounts.FindByIdAsync(subscription.UserId, ct);
        if (renewed || target is null || target.IsDeleted || target.IsOrganizationMember || target.IsCompanyAdmin
            || target.Level >= RoleLevel.Admin || account is null)
        {
            return false;
        }

        if (!await store.TryClaimRenewalReminderAsync(subscription.Id, stage, now, ct))
        {
            return false;
        }

        foreach (var earlier in stages.Where(d => d > stage))
        {
            _ = await store.TryClaimRenewalReminderAsync(subscription.Id, earlier, now, ct); // late run: never send them after this one
        }

        var consent = await store.FindConsentForSubscriptionAsync(subscription.Id, ct);
        var language = account.PreferredLanguage ?? consent?.Language ?? Language.En;
        await email.SendAsync(
            PrepaidRenewalReminderEmail.Create(
                account.Email, language, subscription.Tier, end, url, BillingPlans.ContractRef(subscription.Id), options.Withdrawal.ResolveTimeZone()),
            ct);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Prepaid renewal reminders are enabled but the billing store cannot record reminder claims yet; nothing sent")]
    private static partial void LogNoClaims(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Renewal reminder for subscription {SubscriptionId} failed; retried next run")]
    private static partial void LogReminderFailed(ILogger logger, Exception exception, Guid subscriptionId);
}

/// <summary>Where <c>GET /billing/renew</c> sends the browser.</summary>
/// <param name="Location">The provider's checkout page, or a page of the web app explaining what went wrong.</param>
/// <param name="Failure">Null on success; else <c>invalid</c>, <c>unavailable</c>, <c>already-renewed</c> or <c>not-eligible</c>.</param>
public sealed record RenewPrepaidResult(Uri Location, string? Failure);

/// <summary>
/// Use case: the renewal link of a prepaid reminder (<c>GET /api/v1/billing/renew?token=…</c>, anonymous: the signed token
/// names the account and the subscription). Creates a fresh prepaid checkout for the same tier, yearly, and sends the
/// browser there. The new year is a new contract with its own 14-day withdrawal period; it starts when the current year
/// ends (the webhook defers it), and its consent carries <see cref="ConsentWording.RenewalLinkVersion"/> (no box was shown),
/// so a withdrawal is always refunded in full. Failures go to the web app's plan tab with <c>renew=&lt;reason&gt;</c>.
/// <para>
/// The same link pays for the year of a prepaid free trial that still runs (<see cref="PrepaidPayLinks"/>, in the contract
/// confirmation and the trial reminders): no new contract, the webhook records the payment on the trial's row and the paid year
/// starts when the trial ends. Its consent (<see cref="ConsentWording.TrialPayLinkVersion"/>) is linked to the subscription only
/// by that webhook. Opening the link proves nothing: a linked consent is one the customer gets a confirmation for.
/// </para>
/// </summary>
public sealed class RenewPrepaidHandler(
    IRenewalLinkTokens tokens,
    IBillingStore store,
    IPaymentGateway gateway,
    IUserAccounts accounts,
    IUserProfiles profiles,
    IUserAdministration users,
    BillingOptions options,
    AppOptions app,
    TimeProvider timeProvider)
{
    /// <summary>The country the stored quote is made for (VAT is computed by the provider from the address it collects).</summary>
    public const string QuoteCountry = "FI";

    public async Task<RenewPrepaidResult> HandleAsync(string? token, Language requestLanguage, CancellationToken cancellationToken)
    {
        var baseUrl = app.NormalizedBaseUrl()
            ?? throw new InvalidOperationException("App:PublicWebBaseUrl is required for the renewal link.");
        RenewPrepaidResult Fail(string reason, Language language) =>
            new(new Uri($"{baseUrl}/{language.ToCode()}/account?tab=plan&renew={reason}"), reason);

        if (tokens.Validate(token) is not { } claims)
        {
            return Fail("invalid", requestLanguage);
        }

        var account = await accounts.FindByIdAsync(claims.UserId, cancellationToken);
        var target = await users.FindAsync(claims.UserId, cancellationToken);
        var language = account?.PreferredLanguage ?? requestLanguage;
        if (!options.CheckoutEnabled)
        {
            return Fail("unavailable", language);
        }

        var subscription = await store.GetSubscriptionAsync(claims.SubscriptionId, cancellationToken);
        if (account is null || target is null || target.IsDeleted || subscription is null || subscription.UserId != claims.UserId
            || subscription.RenewalMode != RenewalMode.Prepaid
            || subscription.Status is not (SubscriptionStatus.Active or SubscriptionStatus.Ended or SubscriptionStatus.Trialing))
        {
            return Fail("invalid", language);
        }

        if (target.IsOrganizationMember || target.IsCompanyAdmin || target.Level >= RoleLevel.Admin)
        {
            return Fail("not-eligible", language);
        }

        var current = await store.FindCurrentSubscriptionAsync(claims.UserId, cancellationToken);
        if (current is not null && current.Id != subscription.Id)
        {
            return Fail("already-renewed", language);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var hasPayments = await store.HasPaymentsAsync(subscription.Id, cancellationToken);
        var trialPayment = subscription.Status == SubscriptionStatus.Trialing && subscription.TrialEndsAt is not null && !hasPayments;
        if (subscription.Status == SubscriptionStatus.Trialing && !trialPayment)
        {
            return Fail("invalid", language);
        }

        if (subscription.TrialEndsAt is { } trialEnds && now <= trialEnds && hasPayments)
        {
            return Fail("already-renewed", language); // the trial's pay link, used again after the year was paid
        }

        var knownCustomer = await store.FindProviderCustomerIdAsync(claims.UserId, gateway.Provider, cancellationToken);
        var profile = await profiles.GetAsync(claims.UserId, cancellationToken);
        var customerId = await gateway.GetOrCreateCustomerAsync(
            new BillingCustomer(claims.UserId, account.Email, account.DisplayName, language, Country: BillingCountry.Normalize(profile?.CountryCode)),
            knownCustomer,
            cancellationToken);
        if (trialPayment && subscription.ProviderCustomerId != customerId)
        {
            // The trial started without the provider. Before its pay page exists, the row names the customer whose webhooks will
            // change it, so every other change of the row waits for the same lock (SubscriptionWrites). A change that began
            // without a customer runs under the row lock: it finishes first.
            try
            {
                _ = await store.RunExclusiveAsync(
                    HandlePaymentWebhookHandler.RowLock(subscription.Id),
                    HandlePaymentWebhookHandler.LockTimeout,
                    async ct =>
                    {
                        await store.SetProviderCustomerAsync(subscription.Id, customerId, ct);
                        return true;
                    },
                    cancellationToken);
            }
            catch (BillingBusyException)
            {
                return Fail("unavailable", language); // a browser follows this link: a page, not the 503 of the API
            }
        }

        var quote = await gateway.QuoteAsync(new QuoteRequest(subscription.Tier, BillingPeriod.Yearly, PaymentMethodGroup.Prepaid, QuoteCountry, subscription.Region), cancellationToken);
        var consentId = Guid.CreateVersion7();
        var lang = language.ToCode();
        var session = await gateway.CreateCheckoutAsync(
            new CheckoutRequest(
                customerId,
                subscription.Tier,
                BillingPeriod.Yearly,
                PaymentMethodGroup.Prepaid,
                new CheckoutMetadata(claims.UserId, consentId, subscription.Tier, BillingPeriod.Yearly, StartImmediately: true, subscription.Region),
                TrialDays: null,
                language,
                QuoteCountry,
                $"{baseUrl}/{lang}/checkout/return?session_id={{CHECKOUT_SESSION_ID}}",
                $"{baseUrl}/{lang}/account?tab=plan&renew=canceled",
                (trialPayment ? "trial-pay-" : "renewal-") + consentId.ToString("N"),
                subscription.Region),
            cancellationToken);

        var note = trialPayment ? ConsentWording.TrialPayText(language) : ConsentWording.RenewalText(language);
        await store.AddConsentAsync(
            new ImmediateStartConsent
            {
                Id = consentId,
                UserId = claims.UserId,
                CheckoutId = session.CheckoutId,
                SubscriptionId = null, // linked by the webhook once the checkout is completed
                Ticked = true,
                InitiallyTicked = true, // no box was shown: never an express request, so never compensation
                ConsentedAt = now,
                WordingVersion = trialPayment ? ConsentWording.TrialPayLinkVersion : ConsentWording.RenewalLinkVersion,
                WordingTextHash = ConsentWording.Hash(note),
                Language = language,
                Tier = subscription.Tier,
                Period = BillingPeriod.Yearly,
                QuotedGross = quote.AmountGross,
                Currency = quote.Currency,
            },
            cancellationToken);

        return new RenewPrepaidResult(session.Url, null);
    }
}

/// <summary>
/// Job step (with <c>Billing:Jobs:Enabled</c>): reminds the customer of a running prepaid free trial (D5) that is <b>not paid
/// yet</b> to pay for the year. The pay link itself went out with the contract confirmation at the start of the trial
/// (<see cref="SubscriptionAccess.SendConfirmationAsync"/>); the reminders carry it again on the configured
/// trial days (<c>Billing:PrepaidTrial:PayLinkDays</c>, default 4 and 6, counted from the trial start). Each stage is sent
/// once (<see cref="IBillingStore.TryClaimRenewalReminderAsync"/> with <see cref="ClaimOffset"/> + day, so the claims never
/// collide with the renewal reminders); a late run sends only the latest stage reached. The link
/// (<c>GET /billing/renew?token=…</c>) works until the trial end and opens a payment page for the yearly prepaid price of
/// the account's region. Skipped: deleted accounts, company members and staff. Sends nothing while the store cannot record
/// claims.
/// </summary>
public sealed partial class SendPrepaidTrialPayLinksHandler(
    IBillingStore store,
    IUserAdministration users,
    IUserAccounts accounts,
    PrepaidPayLinks links,
    IEmailSender email,
    BillingOptions options,
    PlansOptions plans,
    AppOptions app,
    TimeProvider timeProvider,
    ILogger<SendPrepaidTrialPayLinksHandler> logger)
{
    /// <summary>Added to the trial day in the reminder-claim key (the renewal reminders use the plain days before the end).</summary>
    public const int ClaimOffset = 1000;

    public async Task<BillingJobResult> HandleAsync(CancellationToken cancellationToken)
    {
        var stages = options.PrepaidTrial.EffectivePayLinkDays(); // smallest first
        if (app.NormalizedApiBaseUrl() is null || stages.Count == 0)
        {
            return new BillingJobResult(0, 0);
        }

        if (!store.SupportsRenewalReminderClaims)
        {
            LogNoClaims(logger);
            return new BillingJobResult(0, 0);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var running = await store.ListPrepaidTrialsAsync(now, now.AddDays(Math.Max(plans.TrialDays, 1) + 1), Math.Clamp(options.Jobs.BatchSize, 1, 1000), cancellationToken);
        int processed = 0, failed = 0;
        foreach (var subscription in running)
        {
            try
            {
                if (await SendForAsync(subscription, stages, now, cancellationToken))
                {
                    processed++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogPayLinkFailed(logger, ex, subscription.Id);
                failed++;
            }
        }

        return new BillingJobResult(processed, failed);
    }

    private async Task<bool> SendForAsync(Subscription subscription, IReadOnlyList<int> stages, DateTime now, CancellationToken ct)
    {
        if (subscription.TrialEndsAt is not { } trialEnd || trialEnd <= now || subscription.ServiceStartedAt is not { } started
            || links.Create(subscription, trialEnd) is not { } url)
        {
            return false;
        }

        // The latest stage reached: e.g. day 6.5 → the day-6 link.
        var elapsed = now - started;
        var stage = stages.Where(d => elapsed >= TimeSpan.FromDays(d)).DefaultIfEmpty(-1).Max();
        if (stage < 0 || await store.HasPaymentsAsync(subscription.Id, ct))
        {
            return false;
        }

        var target = await users.FindAsync(subscription.UserId, ct);
        var account = await accounts.FindByIdAsync(subscription.UserId, ct);
        if (target is null || target.IsDeleted || target.IsOrganizationMember || target.IsCompanyAdmin
            || target.Level >= RoleLevel.Admin || account is null)
        {
            return false;
        }

        if (!await store.TryClaimRenewalReminderAsync(subscription.Id, ClaimOffset + stage, now, ct))
        {
            return false;
        }

        foreach (var earlier in stages.Where(d => d < stage))
        {
            _ = await store.TryClaimRenewalReminderAsync(subscription.Id, ClaimOffset + earlier, now, ct); // late run: never send them after this one
        }

        var consent = await store.FindConsentForSubscriptionAsync(subscription.Id, ct);
        var language = account.PreferredLanguage ?? consent?.Language ?? Language.En;
        var yearly = plans.PricesFor(subscription.Region).For(subscription.Tier, BillingPeriod.Yearly);
        await email.SendAsync(
            PrepaidTrialPaymentEmail.Create(
                account.Email,
                language,
                subscription.Tier,
                trialEnd,
                yearly,
                plans.Currency,
                url,
                BillingPlans.ContractRef(subscription.Id),
                options.Withdrawal.ResolveTimeZone()),
            ct);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Prepaid trial payment reminders are due but the billing store cannot record reminder claims yet; nothing sent")]
    private static partial void LogNoClaims(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Prepaid trial payment reminder for subscription {SubscriptionId} failed; retried next run")]
    private static partial void LogPayLinkFailed(ILogger logger, Exception exception, Guid subscriptionId);
}

/// <summary>
/// Job step (with <c>Billing:Jobs:Enabled</c>): prepaid free trials whose end has passed unpaid become
/// <see cref="SubscriptionStatus.Ended"/> (access already lapsed with <c>ProExpiresAt</c> = the trial end; the paid role is
/// removed here too), so the account can buy again. Audited (<c>billing.trial-lapsed</c>). A payment that still arrives
/// through a pay link opened before the end activates the year (the webhook). The row becomes Ended last: until then the next
/// run finds it again and finishes what is missing. Each row is read again under its customer lock
/// (<see cref="SubscriptionWrites"/>); one that is paid or over by then is skipped and not counted.
/// </summary>
public sealed partial class EndExpiredPrepaidTrialsHandler(
    IBillingStore store,
    SubscriptionWrites writes,
    SubscriptionAccess access,
    BillingAudit audit,
    BillingOptions options,
    TimeProvider timeProvider,
    ILogger<EndExpiredPrepaidTrialsHandler> logger)
{
    private static readonly DateTime Epoch = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public async Task<BillingJobResult> HandleAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var over = await store.ListPrepaidTrialsAsync(Epoch, now, Math.Clamp(options.Jobs.BatchSize, 1, 1000), cancellationToken);
        int processed = 0, failed = 0;
        foreach (var subscription in over)
        {
            try
            {
                if (await writes.WithCurrentAsync(subscription, (row, ct) => EndAsync(row, now, ct), cancellationToken))
                {
                    processed++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogEndFailed(logger, ex, subscription.Id);
                failed++;
            }
        }

        return new BillingJobResult(processed, failed);
    }

    /// <summary>False when the row is no unpaid, finished trial any more (<see cref="IBillingStore.ListPrepaidTrialsAsync"/>).</summary>
    private async Task<bool> EndAsync(Subscription subscription, DateTime now, CancellationToken cancellationToken)
    {
        if (subscription is not { Status: SubscriptionStatus.Trialing, RenewalMode: RenewalMode.Prepaid, TrialEndsAt: { } trialEnd }
            || trialEnd >= now
            || await store.HasPaymentsAsync(subscription.Id, cancellationToken)) // paid meanwhile: the webhook activates it
        {
            return false;
        }

        subscription.Status = SubscriptionStatus.Ended;
        subscription.CanceledAt ??= trialEnd;
        await access.RevokeAsync(subscription, "trial-ended-unpaid", cancellationToken);
        await audit.WriteOnceAsync(
            new AuditEntry(
                null,
                AuditActions.BillingTrialLapsed,
                "Subscription",
                subscription.Id.ToString(),
                null,
                JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["trialEndsAt"] = Utc.From(trialEnd),
                })),
            cancellationToken);
        await store.UpdateSubscriptionAsync(subscription, cancellationToken);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Ending the unpaid prepaid trial {SubscriptionId} failed; retried next run")]
    private static partial void LogEndFailed(ILogger logger, Exception exception, Guid subscriptionId);
}

/// <summary>
/// Job step (with <c>Billing:Jobs:Enabled</c>): stops the renewal of subscriptions whose account is deleted
/// (<see cref="IBillingStore.ListRenewingOfDeletedAccountsAsync"/>). A deletion does this itself (<see cref="AccountRenewals"/>);
/// this step finds what it could not see, e.g. a payment page that was open during the deletion and was paid after it. Audited
/// like a deletion, without an actor; no e-mail. A row with nothing to stop is not counted.
/// </summary>
public sealed partial class StopDeletedAccountRenewalsHandler(
    IBillingStore store,
    IPaymentGateway gateway,
    AccountRenewals renewals,
    BillingOptions options,
    ILogger<StopDeletedAccountRenewalsHandler> logger)
{
    public async Task<BillingJobResult> HandleAsync(CancellationToken cancellationToken)
    {
        var renewing = await store.ListRenewingOfDeletedAccountsAsync(
            gateway.Provider, Math.Clamp(options.Jobs.BatchSize, 1, 1000), cancellationToken);
        int processed = 0, failed = 0;
        foreach (var subscription in renewing)
        {
            try
            {
                if (await renewals.StopOneAsync(subscription, actorId: null, ip: null, cancellationToken) is not null)
                {
                    processed++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogStopFailed(logger, ex, subscription.Id);
                failed++;
            }
        }

        return new BillingJobResult(processed, failed);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Stopping the renewal of subscription {SubscriptionId} of a deleted account failed; retried next run")]
    private static partial void LogStopFailed(ILogger logger, Exception exception, Guid subscriptionId);
}

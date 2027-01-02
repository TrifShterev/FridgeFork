using System.Text.Json;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Application.Common;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Billing;

/// <summary>How <see cref="SubscriptionAccess.SendConfirmationAsync"/> ended.</summary>
public enum ConfirmationOutcome
{
    /// <summary>This call sent the e-mail and recorded it.</summary>
    Sent = 0,

    /// <summary>It was sent before.</summary>
    AlreadySent = 1,

    /// <summary>Another webhook delivery or the job is sending it right now: nothing done here.</summary>
    InProgress = 2,

    /// <summary>Not sent (the e-mail failed, or there is no web address or no account); the job tries again.</summary>
    Failed = 3,
}

/// <summary>
/// Turns subscription facts into entitlements and durable confirmations. The only place billing changes a role: through
/// <c>IUserAdministration.SetRoleAsync</c> (role + <c>ProExpiresAt</c>), so capabilities keep one source. Shared by
/// the webhook handler and the W2c withdrawal processor.
/// <para>
/// <b>Repeatable.</b> Every change is decided from the account as it is under its row lock and is written together with its
/// audit row. Calling a method again with the same facts finds the wanted state and writes nothing, so a webhook that failed
/// half way can simply run from the start.
/// </para>
/// </summary>
public sealed partial class SubscriptionAccess(
    IUserAdministration users,
    IUserAccounts accounts,
    IBillingStore store,
    PrepaidPayLinks payLinks,
    IEmailSender email,
    BillingOptions options,
    AppOptions app,
    TimeProvider timeProvider,
    ILogger<SubscriptionAccess> logger)
{
    /// <summary>
    /// How long a claimed confirmation may stay unsent before someone else may send it: far longer than an e-mail takes, so
    /// only a process that died in between is overtaken.
    /// </summary>
    public static readonly TimeSpan ConfirmationClaimLifetime = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Gives the account the subscription's tier until <paramref name="accessUntilUtc"/> and clears a pending plan request.
    /// Accounts that are gone, Admin+ or company members are left alone. An account that already has exactly this access
    /// (also as the higher tier that was bought, while a scheduled Premium → Pro move waits for the renewal) is not written
    /// again. When another running subscription of the same user gives more (a higher tier, or the same one for longer), the
    /// account gets that instead. Audited as <c>billing.access-granted</c>.
    /// </summary>
    public async Task GrantAsync(Subscription subscription, DateTime accessUntilUtc, string paymentKind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (subscription.OrganizationId is not null)
        {
            return; // a Business subscription belongs to the organization: OrganizationBillingSync, never a personal role
        }

        var own = new PlanAccess(BillingPlans.LevelOf(subscription.Tier), await BoughtLevelAsync(subscription, cancellationToken), accessUntilUtc);
        var wanted = PlanAccess.Best(own, await OtherAccessAsync(subscription, cancellationToken));
        var skipped = false;
        var account = await users.SetRoleAsync(
            subscription.UserId,
            account =>
            {
                skipped = account.IsDeleted || account.Level >= RoleLevel.Admin || account.IsOrganizationMember;
                if (skipped || wanted.IsHeldBy(account))
                {
                    return null;
                }

                return new RoleChange(
                    wanted.Level,
                    wanted.Until,
                    ClearPlanRequest: true,
                    new AuditEntry(
                        null,
                        AuditActions.BillingAccessGranted,
                        "User",
                        subscription.UserId.ToString(),
                        null,
                        Details(new()
                        {
                            ["subscriptionId"] = subscription.Id,
                            ["from"] = Wire(account.Level),
                            ["to"] = Wire(wanted.Level),
                            ["proExpiresAt"] = Utc.From(wanted.Until),
                            ["payment"] = paymentKind,
                        })));
            },
            cancellationToken);
        if (account is null || skipped)
        {
            LogGrantSkipped(logger, subscription.Id);
        }
    }

    /// <summary>
    /// Moves the end of the plan the subscription already gave (<c>ProExpiresAt</c>) to <paramref name="accessUntilUtc"/>:
    /// the exact period end when the renewal is stopped, period end + grace when it is turned back on
    /// (<see cref="BillingOptions.AccessUntil"/>). Only the date moves: the account keeps its current level, never raised,
    /// lowered or granted here. The account must be on this subscription's plan, that is its <b>stored</b> level is
    /// <list type="bullet">
    /// <item>the subscription's tier, or</item>
    /// <item>above it and the tier that was bought (the linked <see cref="ImmediateStartConsent.Tier"/>): after a scheduled
    /// Premium → Pro move the subscription is already Pro while the account stays Premium until the renewal.</item>
    /// </list>
    /// Any other level (e.g. set by hand) is left alone, as are accounts that are deleted, staff or company members, a
    /// subscription that has not started, an account without an expiry or with the same one, and organization
    /// subscriptions (<see cref="OrganizationBillingSync"/>). The date is never moved before the end that another running
    /// subscription of the same user gives for this level. Audited as <c>billing.access-end-changed</c>.
    /// </summary>
    public async Task AdjustAccessEndAsync(Subscription subscription, DateTime accessUntilUtc, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (subscription.OrganizationId is not null || subscription.ServiceStartedAt is null)
        {
            return;
        }

        var own = new PlanAccess(BillingPlans.LevelOf(subscription.Tier), await BoughtLevelAsync(subscription, cancellationToken), accessUntilUtc);
        var other = await OtherAccessAsync(subscription, cancellationToken);
        _ = await users.SetRoleAsync(
            subscription.UserId,
            account =>
            {
                if (account.IsDeleted || account.IsOrganizationMember || account.ProExpiresAt is not { } before || !own.Gives(account.Level))
                {
                    return null;
                }

                var until = other is not null && other.Level >= account.Level && other.Until > own.Until ? other.Until : own.Until;
                return until == before
                    ? null
                    : new RoleChange(
                        account.Level,
                        until,
                        ClearPlanRequest: false,
                        new AuditEntry(
                            null,
                            AuditActions.BillingAccessEndChanged,
                            "User",
                            subscription.UserId.ToString(),
                            null,
                            Details(new()
                            {
                                ["subscriptionId"] = subscription.Id,
                                ["proExpiresAtBefore"] = Utc.From(before),
                                ["proExpiresAt"] = Utc.From(until),
                                ["reason"] = reason,
                            })));
            },
            cancellationToken);
    }

    /// <summary>
    /// What a running subscription gives: its tier until a date. <see cref="BoughtLevel"/> is the higher tier that was bought
    /// while a scheduled move to the lower one waits for the renewal (the account keeps it until then), else the same level.
    /// </summary>
    private sealed record PlanAccess(RoleLevel Level, RoleLevel BoughtLevel, DateTime Until)
    {
        /// <summary>True for a level this subscription gave.</summary>
        public bool Gives(RoleLevel level) => level == Level || level == BoughtLevel;

        /// <summary>True when the account has exactly this access already.</summary>
        public bool IsHeldBy(ManagedUser account) => Gives(account.Level) && account.ProExpiresAt == Until;

        /// <summary>The higher level wins, then the later end; the first one when they are equal.</summary>
        public static PlanAccess Best(PlanAccess first, PlanAccess? second) =>
            second is null || second.Level < first.Level || (second.Level == first.Level && second.Until <= first.Until) ? first : second;
    }

    /// <summary>
    /// The access that the user's <b>other</b> running personal subscriptions give now, or null. Normally there is none (the
    /// checkout refuses a second subscription), but two checkouts can be paid side by side, and the last event of an old
    /// subscription can arrive after a new one has started.
    /// </summary>
    private async Task<PlanAccess?> OtherAccessAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        PlanAccess? best = null;
        foreach (var other in await store.ListSubscriptionsAsync(subscription.UserId, cancellationToken))
        {
            if (other.Id == subscription.Id || BillingPlans.IsOrganization(other) || !BillingPlans.IsRunning(other.Status))
            {
                continue;
            }

            DateTime? until;
            if (other.Status == SubscriptionStatus.PendingStart)
            {
                // Waiting for a payment: nothing. A paid prepaid year whose start has come counts by the clock.
                var payment = await store.FindInitialPaymentAsync(other.Id, cancellationToken);
                until = PrepaidYears.HasStarted(other, payment, now) ? PrepaidYears.PeriodEnd(other, payment) : null;
            }
            else
            {
                until = other is { ServiceStartedAt: not null, CurrentPeriodEnd: { } end } ? options.AccessUntil(other, end) : null;
            }

            if (until is { } ends && ends > now)
            {
                var access = new PlanAccess(BillingPlans.LevelOf(other.Tier), await BoughtLevelAsync(other, cancellationToken), ends);
                best = best is null ? access : PlanAccess.Best(best, access);
            }
        }

        return best;
    }

    /// <summary>The level of the tier that was bought when it is above the subscription's present tier, else the present one.</summary>
    private async Task<RoleLevel> BoughtLevelAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        var level = BillingPlans.LevelOf(subscription.Tier);
        return await store.FindConsentForSubscriptionAsync(subscription.Id, cancellationToken) is { } consent
            && BillingPlans.LevelOf(consent.Tier) > level
                ? BillingPlans.LevelOf(consent.Tier)
                : level;
    }

    /// <summary>
    /// The tier behind <paramref name="level"/> when the subscription gave it: its own tier, or the higher tier that was
    /// bought while a scheduled move to the lower one waits for the renewal; null when the level comes from elsewhere. The
    /// consent is read only when the level is above the tier; without one the answer is null. A bought tier is Pro or
    /// Premium, so Admin and above never match.
    /// </summary>
    private async Task<BillingTier?> GivenTierAsync(Subscription subscription, RoleLevel level, CancellationToken cancellationToken)
    {
        var tierLevel = BillingPlans.LevelOf(subscription.Tier);
        if (level <= tierLevel)
        {
            return level == tierLevel ? subscription.Tier : null;
        }

        var consent = await store.FindConsentForSubscriptionAsync(subscription.Id, cancellationToken);
        return consent is not null && level == BillingPlans.LevelOf(consent.Tier) ? consent.Tier : null;
    }

    /// <summary>
    /// Removes the paid role (back to User, no expiry) when the account's stored level is still a paid one (Pro / Premium).
    /// When another running subscription of the same user gives access, the account keeps (or gets) exactly that access.
    /// Admin+ and accounts that are gone are left alone. Audited as <c>billing.access-ended</c>.
    /// <para>
    /// Call it <b>before</b> the subscription is saved as Ended or Withdrawn: that save is what makes a repeated event or call
    /// stop early, so nothing may be missing when it happens.
    /// </para>
    /// </summary>
    public async Task RevokeAsync(Subscription subscription, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (subscription.OrganizationId is not null)
        {
            return; // a Business subscription belongs to the organization: OrganizationBillingSync, never a personal role
        }

        var other = await OtherAccessAsync(subscription, cancellationToken);
        _ = await users.SetRoleAsync(
            subscription.UserId,
            account =>
            {
                if (!PlanLevels.HasPlanExpiry(account.Level) || (other is not null && other.IsHeldBy(account)))
                {
                    return null;
                }

                var details = new Dictionary<string, object?>
                {
                    ["subscriptionId"] = subscription.Id,
                    ["from"] = Wire(account.Level),
                    ["reason"] = reason,
                };
                if (other is not null)
                {
                    details["to"] = Wire(other.Level);
                    details["proExpiresAt"] = Utc.From(other.Until);
                }

                return new RoleChange(
                    other?.Level ?? RoleLevel.User,
                    other?.Until,
                    ClearPlanRequest: false,
                    new AuditEntry(null, AuditActions.BillingAccessEnded, "User", subscription.UserId.ToString(), null, Details(details)));
            },
            cancellationToken);
    }

    /// <summary>
    /// Sends the art. 8(7) confirmation once per consent and records <see cref="ImmediateStartConsent.ConfirmationSentAt"/>.
    /// The consent is claimed first (one atomic update), so of several webhook deliveries and the job only one sends; the
    /// others get <see cref="ConfirmationOutcome.InProgress"/>. A failed send is logged and the claim released, so the next
    /// delivery or the job tries again at once; until then it stays unrecorded (the consent then never qualifies for
    /// compensation, which favours the consumer). It never fails the webhook. A claim whose process died is free again after
    /// <see cref="ConfirmationClaimLifetime"/>.
    /// <para>
    /// The confirmation of a prepaid free trial carries the link to pay for the year at once (<see cref="PrepaidPayLinks"/>,
    /// valid until the trial ends). Sent late, it leaves the link out when there is nothing left to pay. The confirmation of the
    /// payment made through that link (<see cref="ConsentWording.TrialPayLinkVersion"/>) never has one.
    /// </para>
    /// </summary>
    public async Task<ConfirmationOutcome> SendConfirmationAsync(Subscription subscription, ImmediateStartConsent consent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentNullException.ThrowIfNull(consent);
        if (consent.ConfirmationSentAt is not null)
        {
            return ConfirmationOutcome.AlreadySent;
        }

        var baseUrl = app.NormalizedBaseUrl();
        var account = await accounts.FindByIdAsync(subscription.UserId, cancellationToken);
        if (baseUrl is null || account is null)
        {
            LogConfirmationSkipped(logger, subscription.Id);
            return ConfirmationOutcome.Failed;
        }

        var trialEnd = RunningTrialEnd(subscription, consent);
        var contract = new ContractConfirmation(
            BillingPlans.ContractRef(subscription.Id),
            subscription.Tier,
            subscription.Period,
            subscription.RenewalMode,
            consent.QuotedGross,
            consent.Currency,
            subscription.ContractConcludedAt,
            subscription.WithdrawalDeadline ?? subscription.ContractConcludedAt,
            consent.Ticked,
            consent.Ticked ? ShownText(consent) : null,
            options.Withdrawal.ResolveTimeZone(),
            string.Equals(consent.WordingVersion, ConsentWording.RenewalLinkVersion, StringComparison.Ordinal)
                ? ConsentWording.RenewalText(consent.Language)
                : string.Equals(consent.WordingVersion, ConsentWording.TrialPayLinkVersion, StringComparison.Ordinal)
                ? ConsentWording.TrialPayText(consent.Language)
                : null,
            trialEnd,
            await TrialPayUrlAsync(subscription, trialEnd, cancellationToken));

        var claimedAt = timeProvider.GetUtcNow().UtcDateTime;
        if (!await store.TryClaimConfirmationAsync(consent.Id, claimedAt, claimedAt - ConfirmationClaimLifetime, cancellationToken))
        {
            // Sent meanwhile, or being sent by another delivery. If that one fails, it releases the claim and the job resends.
            return await store.GetConsentAsync(consent.Id, cancellationToken) is { ConfirmationSentAt: not null }
                ? ConfirmationOutcome.AlreadySent
                : ConfirmationOutcome.InProgress;
        }

        try
        {
            await email.SendAsync(SubscriptionConfirmationEmail.Create(account.Email, consent.Language, contract, baseUrl), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A cancelled send keeps its claim: nobody knows whether the mail server took the message, so the job decides
            // after the claim's lifetime instead of a retry sending it a second time at once.
            LogConfirmationFailed(logger, ex, subscription.Id);
            await store.ReleaseConfirmationClaimAsync(consent.Id, claimedAt, CancellationToken.None);
            return ConfirmationOutcome.Failed;
        }

        // The e-mail is out: record it even when the caller has given up by now.
        await store.MarkConfirmationSentAsync(consent.Id, timeProvider.GetUtcNow().UtcDateTime, CancellationToken.None);
        return ConfirmationOutcome.Sent;
    }

    /// <summary>
    /// The trial end that the confirmation of <paramref name="consent"/> tells the customer about, or null: the trial still has to
    /// run (the job can send the confirmation late), and the consent must be the one that started it, not the one of the payment
    /// for the year after it.
    /// </summary>
    private DateTime? RunningTrialEnd(Subscription subscription, ImmediateStartConsent consent) =>
        subscription is { Status: SubscriptionStatus.Trialing, TrialEndsAt: { } trialEnd }
        && trialEnd > timeProvider.GetUtcNow().UtcDateTime
        && !string.Equals(consent.WordingVersion, ConsentWording.TrialPayLinkVersion, StringComparison.Ordinal)
            ? trialEnd
            : null;

    /// <summary>The link to pay for the year of a prepaid trial that runs until <paramref name="trialEnd"/>, or null when it is paid or no prepaid trial.</summary>
    private async Task<string?> TrialPayUrlAsync(Subscription subscription, DateTime? trialEnd, CancellationToken cancellationToken) =>
        trialEnd is { } validUntil
        && subscription is { RenewalMode: RenewalMode.Prepaid, OrganizationId: null }
        && !await store.HasPaymentsAsync(subscription.Id, cancellationToken)
            ? payLinks.Create(subscription, validUntil)
            : null;

    /// <summary>
    /// Sends the cancellation confirmation. It names the plan the account keeps until <paramref name="accessUntilUtc"/>:
    /// normally the subscription's tier, but after a scheduled Premium → Pro move the subscription is already Pro while the
    /// account stays Premium until then, so it says Premium. In every other case (a role set by hand, a subscription that
    /// has not started, no consent) the subscription's tier is named. While the free trial still runs, the e-mail says that
    /// the trial is cancelled and nothing will be charged. That is a promise, so three things must hold: our row is in the
    /// trial (<see cref="BillingPlans.InFreeTrial"/>), no failed payment is open, and the provider's answer to the
    /// cancellation (<paramref name="providerStatus"/>) still says trialing. The last one covers a trial ended early at the
    /// provider whose invoice we have not heard about yet. Otherwise the usual text is sent. When looking up that plan or
    /// sending fails, no e-mail goes out and the failure is logged, never thrown.
    /// </summary>
    public async Task SendCancellationAsync(
        Subscription subscription,
        ProviderSubscriptionStatus providerStatus,
        DateTime accessUntilUtc,
        Language language,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        var baseUrl = app.NormalizedBaseUrl();
        var account = await accounts.FindByIdAsync(subscription.UserId, cancellationToken);
        if (baseUrl is null || account is null)
        {
            return;
        }

        try
        {
            await email.SendAsync(
                CancellationConfirmedEmail.Create(
                    account.Email,
                    language,
                    await KeptTierAsync(subscription, cancellationToken),
                    accessUntilUtc,
                    BillingPlans.ContractRef(subscription.Id),
                    options.Withdrawal.ResolveTimeZone(),
                    baseUrl,
                    InUnbilledTrial(subscription, providerStatus, timeProvider.GetUtcNow().UtcDateTime)),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogCancellationFailed(logger, ex, subscription.Id);
        }
    }

    /// <summary>
    /// Tells the customer that the renewal is on again after they resumed a cancelled subscription
    /// (<see cref="SubscriptionResumedEmail"/>). The plan is named by the same rule as in the cancellation e-mail
    /// (<see cref="SendCancellationAsync"/>), and "nothing is charged before the trial ends" is promised under the same three
    /// conditions. The next charge is the trial end, else the period end; when a failed payment is open or that date is not
    /// ahead, nobody knows it, so the e-mail names none. A failed lookup or send is logged, never thrown.
    /// </summary>
    public async Task SendResumedAsync(
        Subscription subscription,
        ProviderSubscriptionStatus providerStatus,
        Language language,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        try
        {
            var baseUrl = app.NormalizedBaseUrl();
            var account = await accounts.FindByIdAsync(subscription.UserId, cancellationToken);
            if (baseUrl is null || account is null)
            {
                return;
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var freeTrial = InUnbilledTrial(subscription, providerStatus, now);
            await email.SendAsync(
                SubscriptionResumedEmail.Create(
                    account.Email,
                    language,
                    await KeptTierAsync(subscription, cancellationToken),
                    freeTrial ? subscription.TrialEndsAt : BillingPlans.NextCharge(subscription, subscription.CurrentPeriodEnd, now),
                    freeTrial,
                    BillingPlans.ContractRef(subscription.Id),
                    options.Withdrawal.ResolveTimeZone(),
                    baseUrl),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogResumedFailed(logger, ex, subscription.Id);
        }
    }

    /// <summary>
    /// The plan the account has from this subscription: the higher tier that was bought while a scheduled move to the lower one
    /// waits for the renewal, else the subscription's tier.
    /// </summary>
    internal async Task<BillingTier> KeptTierAsync(Subscription subscription, CancellationToken cancellationToken) =>
        (subscription.ServiceStartedAt is not null && await users.FindAsync(subscription.UserId, cancellationToken) is { } holder
            ? await GivenTierAsync(subscription, holder.Level, cancellationToken)
            : null)
        ?? subscription.Tier;

    /// <summary>
    /// True only when the free trial runs and surely nothing was or will be charged before its end: our row, the open payment
    /// failures and the provider (<paramref name="providerStatus"/>) agree.
    /// </summary>
    private static bool InUnbilledTrial(Subscription subscription, ProviderSubscriptionStatus providerStatus, DateTime nowUtc) =>
        providerStatus == ProviderSubscriptionStatus.Trialing
        && BillingPlans.InFreeTrial(subscription, nowUtc)
        && BillingPlans.OpenPaymentFailure(subscription) is null;

    /// <summary>
    /// The failed-payment notice (<see cref="PaymentFailedEmail"/>) for the subscription's account (for a Business
    /// subscription: the Owner who holds it, as the trial-ending reminder) in the account's language: the plan, the
    /// open <paramref name="amount"/>, the automatic retry, the link to pay the open invoice (<paramref name="payUrl"/>, the
    /// provider's hosted page; else the Plan page, or the Company page for Business) and that the plan ends if the payment
    /// cannot be collected. Null (logged) without a web address or an account. All lookups happen here and may throw, so the
    /// caller prepares the notice before it records the failure, and sends it (<see cref="SendPaymentFailedAsync"/>) after.
    /// </summary>
    public async Task<EmailMessage?> PreparePaymentFailedAsync(Subscription subscription, decimal amount, string currency, string? payUrl, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        var baseUrl = app.NormalizedBaseUrl();
        var account = await accounts.FindByIdAsync(subscription.UserId, cancellationToken);
        if (baseUrl is null || account is null)
        {
            LogPaymentFailedSkipped(logger, subscription.Id);
            return null;
        }

        var consent = await store.FindConsentForSubscriptionAsync(subscription.Id, cancellationToken);
        var language = account.PreferredLanguage ?? consent?.Language ?? Language.En;
        var accountUrl = subscription.OrganizationId is null
            ? $"{baseUrl}/{language.ToCode()}/account?tab=plan"
            : $"{baseUrl}/{language.ToCode()}/company";
        return PaymentFailedEmail.Create(
            account.Email,
            language,
            subscription.Tier,
            amount,
            currency,
            payUrl,
            accountUrl,
            BillingPlans.ContractRef(subscription.Id));
    }

    /// <summary>Sends a prepared failed-payment notice. A failure is logged, never thrown (the webhook never fails because of an e-mail).</summary>
    public async Task SendPaymentFailedAsync(Subscription subscription, EmailMessage notice, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentNullException.ThrowIfNull(notice);
        try
        {
            await email.SendAsync(notice, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogPaymentFailedEmailFailed(logger, ex, subscription.Id);
        }
    }

    /// <summary>
    /// Sends the trial-ending reminder (<see cref="TrialEndingEmail"/>) to the subscription's account (for a Business
    /// subscription: the Owner who holds it). <paramref name="amount"/> is the list price × quantity: incl. VAT for
    /// Pro / Premium, excl. VAT for Business. After a scheduled Premium → Pro move the subscription is already Pro while the
    /// account stays Premium until the trial ends, so the e-mail names the Premium trial and Pro as the plan that starts then.
    /// In every other case (a role set by hand, no consent, a Business subscription) only the subscription's tier is named.
    /// A failed send is logged, never thrown. A failed lookup before it is thrown: the webhook event stays unprocessed and the
    /// provider delivers it again, so the notice of the coming charge is not lost.
    /// </summary>
    public async Task SendTrialEndingAsync(Subscription subscription, DateTime trialEndsAtUtc, decimal amount, string currency, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        var baseUrl = app.NormalizedBaseUrl();
        var account = await accounts.FindByIdAsync(subscription.UserId, cancellationToken);
        if (baseUrl is null || account is null)
        {
            return;
        }

        var consent = await store.FindConsentForSubscriptionAsync(subscription.Id, cancellationToken);
        var language = account.PreferredLanguage ?? consent?.Language ?? Language.En;
        var cancelUrl = subscription.OrganizationId is null ? null : $"{baseUrl}/{language.ToCode()}/company";
        var trialTier = subscription is { OrganizationId: null, ServiceStartedAt: not null }
            && await users.FindAsync(subscription.UserId, cancellationToken) is { } holder
                ? await GivenTierAsync(subscription, holder.Level, cancellationToken)
                : null;
        try
        {
            await email.SendAsync(
                TrialEndingEmail.Create(
                    account.Email,
                    language,
                    subscription.Tier,
                    subscription.Period,
                    trialEndsAtUtc,
                    amount,
                    currency,
                    BillingPlans.ContractRef(subscription.Id),
                    options.Withdrawal.ResolveTimeZone(),
                    baseUrl,
                    cancelUrl,
                    trialTier),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogTrialEndingFailed(logger, ex, subscription.Id);
        }
    }

    /// <summary>
    /// The consent text the buyer saw, found by the stored version and hash; null when it is not known (then the confirmation
    /// quotes nothing, because a quote is evidence).
    /// </summary>
    private static string? ShownText(ImmediateStartConsent consent) =>
        ConsentWording.FindShown(consent.WordingVersion, consent.Language, consent.WordingTextHash);

    private static string Wire(RoleLevel level) => JsonNamingPolicy.CamelCase.ConvertName(level.ToString());

    private static string Details(Dictionary<string, object?> values) => JsonSerializer.Serialize(values);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Billing access not granted for subscription {SubscriptionId}: the account is gone, staff or a company member")]
    private static partial void LogGrantSkipped(ILogger logger, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Subscription confirmation not sent for {SubscriptionId}: no web base URL or no account")]
    private static partial void LogConfirmationSkipped(ILogger logger, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Subscription confirmation e-mail failed for {SubscriptionId}")]
    private static partial void LogConfirmationFailed(ILogger logger, Exception exception, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cancellation e-mail failed for {SubscriptionId}")]
    private static partial void LogCancellationFailed(ILogger logger, Exception exception, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Resumed-subscription e-mail failed for {SubscriptionId}")]
    private static partial void LogResumedFailed(ILogger logger, Exception exception, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed-payment e-mail not sent for {SubscriptionId}: no web base URL or no account")]
    private static partial void LogPaymentFailedSkipped(ILogger logger, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed-payment e-mail failed for {SubscriptionId}")]
    private static partial void LogPaymentFailedEmailFailed(ILogger logger, Exception exception, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Trial-ending e-mail failed for {SubscriptionId}")]
    private static partial void LogTrialEndingFailed(ILogger logger, Exception exception, Guid subscriptionId);
}

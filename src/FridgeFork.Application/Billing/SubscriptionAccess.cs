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

/// <summary>
/// Turns subscription facts into entitlements and durable confirmations. The only place billing changes a role: through
/// <see cref="IUserAdministration.SetRoleAsync"/> (role + <c>ProExpiresAt</c>), so capabilities keep one source. Shared by
/// the webhook handler and the W2c withdrawal processor.
/// </summary>
public sealed partial class SubscriptionAccess(
    IUserAdministration users,
    IUserAccounts accounts,
    IBillingStore store,
    IEmailSender email,
    IAuditLogWriter audit,
    BillingOptions options,
    AppOptions app,
    TimeProvider timeProvider,
    ILogger<SubscriptionAccess> logger)
{
    /// <summary>
    /// Gives the account the subscription's tier until <paramref name="accessUntilUtc"/> and clears a pending plan request.
    /// Accounts that are gone, Admin+ or company members are left alone. Audited as <c>billing.access-granted</c>.
    /// </summary>
    public async Task GrantAsync(Subscription subscription, DateTime accessUntilUtc, string paymentKind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (subscription.OrganizationId is not null)
        {
            return; // a Business subscription belongs to the organization: OrganizationBillingSync, never a personal role
        }

        var account = await users.FindAsync(subscription.UserId, cancellationToken);
        if (account is null || account.IsDeleted || account.Level >= RoleLevel.Admin || account.IsOrganizationMember)
        {
            LogGrantSkipped(logger, subscription.Id);
            return;
        }

        var level = BillingPlans.LevelOf(subscription.Tier);
        _ = await users.SetRoleAsync(subscription.UserId, level, accessUntilUtc, clearPlanRequest: true, cancellationToken);
        await audit.WriteAsync(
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
                    ["to"] = Wire(level),
                    ["proExpiresAt"] = Utc.From(accessUntilUtc),
                    ["payment"] = paymentKind,
                })),
            cancellationToken);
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
    /// subscriptions (<see cref="OrganizationBillingSync"/>). Audited as <c>billing.access-end-changed</c>.
    /// </summary>
    public async Task AdjustAccessEndAsync(Subscription subscription, DateTime accessUntilUtc, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (subscription.OrganizationId is not null || subscription.ServiceStartedAt is null)
        {
            return;
        }

        var account = await users.FindAsync(subscription.UserId, cancellationToken);
        if (account is null || account.IsDeleted || account.IsOrganizationMember
            || account.ProExpiresAt is not { } before || before == accessUntilUtc
            || await GivenTierAsync(subscription, account.Level, cancellationToken) is null)
        {
            return;
        }

        _ = await users.SetRoleAsync(subscription.UserId, account.Level, accessUntilUtc, clearPlanRequest: false, cancellationToken);
        await audit.WriteAsync(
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
                    ["proExpiresAt"] = Utc.From(accessUntilUtc),
                    ["reason"] = reason,
                })),
            cancellationToken);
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
    /// Admin+ and accounts that are gone are left alone. Audited as <c>billing.access-ended</c>.
    /// </summary>
    public async Task RevokeAsync(Subscription subscription, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (subscription.OrganizationId is not null)
        {
            return; // a Business subscription belongs to the organization: OrganizationBillingSync, never a personal role
        }

        var account = await users.FindAsync(subscription.UserId, cancellationToken);
        if (account is null || !PlanLevels.HasPlanExpiry(account.Level))
        {
            return;
        }

        _ = await users.SetRoleAsync(subscription.UserId, RoleLevel.User, proExpiresAt: null, clearPlanRequest: false, cancellationToken);
        await audit.WriteAsync(
            new AuditEntry(
                null,
                AuditActions.BillingAccessEnded,
                "User",
                subscription.UserId.ToString(),
                null,
                Details(new()
                {
                    ["subscriptionId"] = subscription.Id,
                    ["from"] = Wire(account.Level),
                    ["reason"] = reason,
                })),
            cancellationToken);
    }

    /// <summary>
    /// Sends the art. 8(7) confirmation once per consent and records <see cref="ImmediateStartConsent.ConfirmationSentAt"/>.
    /// A failed send is logged and left unrecorded (the consent then never qualifies for compensation, which favours the
    /// consumer); it never fails the webhook.
    /// </summary>
    public async Task SendConfirmationAsync(Subscription subscription, ImmediateStartConsent consent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentNullException.ThrowIfNull(consent);
        if (consent.ConfirmationSentAt is not null)
        {
            return;
        }

        var baseUrl = app.NormalizedBaseUrl();
        var account = await accounts.FindByIdAsync(subscription.UserId, cancellationToken);
        if (baseUrl is null || account is null)
        {
            LogConfirmationSkipped(logger, subscription.Id);
            return;
        }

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
            subscription.Status == SubscriptionStatus.Trialing
                && !string.Equals(consent.WordingVersion, ConsentWording.TrialPayLinkVersion, StringComparison.Ordinal)
                ? subscription.TrialEndsAt
                : null);

        try
        {
            await email.SendAsync(SubscriptionConfirmationEmail.Create(account.Email, consent.Language, contract, baseUrl), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogConfirmationFailed(logger, ex, subscription.Id);
            return;
        }

        await store.MarkConfirmationSentAsync(consent.Id, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
    }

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
            var keptTier = subscription.ServiceStartedAt is not null
                && await users.FindAsync(subscription.UserId, cancellationToken) is { } holder
                    ? await GivenTierAsync(subscription, holder.Level, cancellationToken)
                    : null;
            var freeTrial = providerStatus == ProviderSubscriptionStatus.Trialing
                && BillingPlans.InFreeTrial(subscription, timeProvider.GetUtcNow().UtcDateTime)
                && BillingPlans.OpenPaymentFailure(subscription) is null;
            await email.SendAsync(
                CancellationConfirmedEmail.Create(
                    account.Email,
                    language,
                    keptTier ?? subscription.Tier,
                    accessUntilUtc,
                    BillingPlans.ContractRef(subscription.Id),
                    options.Withdrawal.ResolveTimeZone(),
                    baseUrl,
                    freeTrial),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogCancellationFailed(logger, ex, subscription.Id);
        }
    }

    /// <summary>
    /// Sends the failed-payment notice (<see cref="PaymentFailedEmail"/>) to the subscription's account (for a Business
    /// subscription: the company admin who bought it, as the trial-ending reminder) in the account's language: the plan, the
    /// open <paramref name="amount"/>, the automatic retry, the link to pay the open invoice (<paramref name="payUrl"/>, the
    /// provider's hosted page; else the Plan page, or the Company page for Business) and that the plan ends if the payment
    /// cannot be collected. Failures are logged, never thrown (the webhook never fails because of an e-mail).
    /// </summary>
    public async Task SendPaymentFailedAsync(Subscription subscription, decimal amount, string currency, string? payUrl, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        var baseUrl = app.NormalizedBaseUrl();
        var account = await accounts.FindByIdAsync(subscription.UserId, cancellationToken);
        if (baseUrl is null || account is null)
        {
            LogPaymentFailedSkipped(logger, subscription.Id);
            return;
        }

        var consent = await store.FindConsentForSubscriptionAsync(subscription.Id, cancellationToken);
        var language = account.PreferredLanguage ?? consent?.Language ?? Language.En;
        var accountUrl = subscription.OrganizationId is null
            ? $"{baseUrl}/{language.ToCode()}/account?tab=plan"
            : $"{baseUrl}/{language.ToCode()}/company";
        try
        {
            await email.SendAsync(
                PaymentFailedEmail.Create(
                    account.Email,
                    language,
                    subscription.Tier,
                    amount,
                    currency,
                    payUrl,
                    accountUrl,
                    BillingPlans.ContractRef(subscription.Id)),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogPaymentFailedEmailFailed(logger, ex, subscription.Id);
        }
    }

    /// <summary>
    /// Sends the trial-ending reminder (<see cref="TrialEndingEmail"/>) to the subscription's account (for a Business
    /// subscription: the company admin who bought it). <paramref name="amount"/> is the list price × quantity: incl. VAT for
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

    /// <summary>The consent text the buyer saw: the current wording variant whose hash matches, else the base text.</summary>
    private static string ShownText(ImmediateStartConsent consent)
    {
        foreach (var compensation in new[] { false, true })
        {
            var text = ConsentWording.Text(consent.Language, compensation);
            if (string.Equals(ConsentWording.Hash(text), consent.WordingTextHash, StringComparison.Ordinal))
            {
                return text;
            }
        }

        return ConsentWording.Text(consent.Language, compensationMayApply: false);
    }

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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed-payment e-mail not sent for {SubscriptionId}: no web base URL or no account")]
    private static partial void LogPaymentFailedSkipped(ILogger logger, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed-payment e-mail failed for {SubscriptionId}")]
    private static partial void LogPaymentFailedEmailFailed(ILogger logger, Exception exception, Guid subscriptionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Trial-ending e-mail failed for {SubscriptionId}")]
    private static partial void LogTrialEndingFailed(ILogger logger, Exception exception, Guid subscriptionId);
}

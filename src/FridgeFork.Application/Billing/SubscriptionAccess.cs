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

    /// <summary>Sends the cancellation confirmation; failures are logged, never thrown.</summary>
    public async Task SendCancellationAsync(Subscription subscription, DateTime accessUntilUtc, Language language, CancellationToken cancellationToken)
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
                    subscription.Tier,
                    accessUntilUtc,
                    BillingPlans.ContractRef(subscription.Id),
                    options.Withdrawal.ResolveTimeZone(),
                    baseUrl),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogCancellationFailed(logger, ex, subscription.Id);
        }
    }

    /// <summary>
    /// Sends the trial-ending reminder (<see cref="TrialEndingEmail"/>) to the subscription's account (for a Business
    /// subscription: the company admin who bought it); failures are logged, never thrown.
    /// </summary>
    public async Task SendTrialEndingAsync(Subscription subscription, DateTime trialEndsAtUtc, decimal amountGross, string currency, CancellationToken cancellationToken)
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
        try
        {
            await email.SendAsync(
                TrialEndingEmail.Create(
                    account.Email,
                    language,
                    subscription.Tier,
                    subscription.Period,
                    trialEndsAtUtc,
                    amountGross,
                    currency,
                    BillingPlans.ContractRef(subscription.Id),
                    options.Withdrawal.ResolveTimeZone(),
                    baseUrl,
                    cancelUrl),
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Trial-ending e-mail failed for {SubscriptionId}")]
    private static partial void LogTrialEndingFailed(ILogger logger, Exception exception, Guid subscriptionId);
}

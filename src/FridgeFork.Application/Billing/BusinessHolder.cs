using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Domain.Billing;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Billing;

/// <summary>
/// Who holds an organization's Business subscription (<see cref="Subscription.UserId"/> of its rows): always a live Owner,
/// while there is one. The payment e-mails go to the holder.
/// </summary>
public static class BusinessHolder
{
    /// <summary>The subscription that counts: the running one, else the newest; null without any.</summary>
    public static Subscription? Current(IEnumerable<Subscription> subscriptions)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        return subscriptions
            .OrderByDescending(s => BillingPlans.IsRunning(s.Status))
            .ThenByDescending(s => s.ContractConcludedAt)
            .FirstOrDefault();
    }

    /// <summary>
    /// The Owner every row has to move to, or null when nothing moves: no rows, nobody to take them, or every holder is a live
    /// Owner. The present holder keeps them while it is a live Owner; else the named Owner gets them, else the longest-serving.
    /// </summary>
    /// <param name="subscriptions">The organization's Business rows.</param>
    /// <param name="liveOwners">Its live Owners, the longest-serving first.</param>
    /// <param name="named">The Owner the SuperAdmin has just named, or null.</param>
    public static Guid? NextHolder(IReadOnlyCollection<Subscription> subscriptions, IReadOnlyList<Guid> liveOwners, Guid? named)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(liveOwners);
        return subscriptions.Count == 0 || subscriptions.All(s => liveOwners.Contains(s.UserId))
            ? null
            : FirstLive(liveOwners, Current(subscriptions)?.UserId, named);
    }

    /// <summary>The first of <paramref name="candidates"/> who is a live Owner, else the longest-serving one, else null.</summary>
    public static Guid? FirstLive(IReadOnlyList<Guid> liveOwners, params ReadOnlySpan<Guid?> candidates)
    {
        ArgumentNullException.ThrowIfNull(liveOwners);
        foreach (var candidate in candidates)
        {
            if (candidate is { } id && liveOwners.Contains(id))
            {
                return id;
            }
        }

        return liveOwners.Count == 0 ? null : liveOwners[0];
    }
}

/// <summary>
/// Keeps an organization's Business subscription with a live Owner (<see cref="BusinessHolder"/>) and tells the payment provider
/// whom to write to. Called after everything that changes the Owners, and by every webhook of a Business subscription
/// (<see cref="OrganizationBillingSync"/>), which also catches a purchase that finished while the Owner changed.
/// <para>
/// <b>Lock.</b> The webhooks of one provider customer run one after another under a lock. An Owner change takes the same lock
/// around the whole change (<see cref="RunExclusiveAsync"/>) before any row lock, so no webhook works with the old Owner in
/// between. The methods here never take it themselves (it is not re-entrant).
/// </para>
/// </summary>
public sealed partial class BusinessHolderSync(
    IOrganizationStore organizations,
    IBillingStore store,
    ICompanyAdminRoles owners,
    IUserAccounts accounts,
    IPaymentGateway gateway,
    BillingOptions options,
    TimeProvider timeProvider,
    ILogger<BusinessHolderSync> logger)
{
    /// <summary>
    /// Runs <paramref name="work"/> while the webhooks of the organization's provider customer wait. Without a customer (no
    /// Business subscription yet) it just runs.
    /// </summary>
    /// <exception cref="BillingBusyException">A webhook held the lock too long; <paramref name="work"/> has not run.</exception>
    public async Task<T> RunExclusiveAsync<T>(Guid organizationId, Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        var subscriptions = await store.ListOrganizationSubscriptionsAsync(organizationId, cancellationToken);
        return BusinessReads.CustomerIdOf(subscriptions, gateway.Provider) is { } customerId
            ? await store.RunExclusiveAsync(
                HandlePaymentWebhookHandler.CustomerLock(gateway.Provider, customerId), HandlePaymentWebhookHandler.LockTimeout, work, cancellationToken)
            : await work(cancellationToken);
    }

    /// <summary>
    /// Moves the organization's Business rows to a live Owner when their holder is not one any more, and then gives the
    /// provider's customer the new holder's e-mail. Repeatable.
    /// </summary>
    /// <param name="organizationId">The organization.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="named">The Owner the SuperAdmin has just named. While they hold the rows, the provider is told (again).</param>
    /// <param name="alreadyMoved">The rows moved in the caller's transaction: only the provider is still to be told.</param>
    /// <returns>The Owner the rows moved to now, or null when nothing moved.</returns>
    public async Task<Guid?> EnsureAsync(
        Guid organizationId, CancellationToken cancellationToken, Guid? named = null, bool alreadyMoved = false)
    {
        var subscriptions = await store.ListOrganizationSubscriptionsAsync(organizationId, cancellationToken);
        if (BusinessHolder.Current(subscriptions) is not { } current
            || await organizations.GetAsync(organizationId, cancellationToken) is not { } detail)
        {
            return null;
        }

        var moved = await MoveAsync(detail, subscriptions, named, cancellationToken);
        var holder = moved ?? current.UserId;
        if ((moved is not null || alreadyMoved || holder == named)
            && BusinessReads.CustomerIdOf(subscriptions, gateway.Provider) is { } customerId)
        {
            await TellProviderAsync(detail, customerId, holder, cancellationToken);
        }

        return moved;
    }

    /// <summary>
    /// <see cref="EnsureAsync"/> for a webhook that works on <paramref name="subscription"/>: the copy gets the new holder too, so
    /// the e-mails that follow go to them. A personal subscription is left alone.
    /// </summary>
    public async Task FollowAsync(Subscription subscription, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (subscription.OrganizationId is { } organizationId && await EnsureAsync(organizationId, cancellationToken) is { } holder)
        {
            subscription.UserId = holder;
        }
    }

    /// <summary>
    /// The live Owner to buy or hold a subscription: <paramref name="wanted"/> when they are one, else the present holder, else the
    /// longest-serving. Null when the organization has nobody.
    /// </summary>
    public async Task<Guid?> ChooseAsync(
        OrganizationDetail detail, IReadOnlyCollection<Subscription> subscriptions, Guid wanted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(detail);
        return BusinessHolder.FirstLive(
            await InOrderAsync(detail.Id, LiveOwnersOf(detail), cancellationToken), wanted, BusinessHolder.Current(subscriptions)?.UserId);
    }

    /// <summary>
    /// Makes the Owner <paramref name="holder"/> the contact of the organization's customer at the provider. Nothing while the
    /// provider is not configured; a provider failure is logged.
    /// </summary>
    public async Task TellProviderAsync(OrganizationDetail detail, string customerId, Guid holder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(detail);
        if (options.ProviderConfigured && await accounts.FindByIdAsync(holder, cancellationToken) is { } account)
        {
            await TellProviderAsync(
                customerId,
                new BillingCustomer(holder, account.Email, detail.Name, BusinessReads.LanguageFor(account, detail.CountryCode), detail.Id),
                cancellationToken);
        }
    }

    /// <summary>Makes <paramref name="contact"/> the customer's contact at the provider. Never throws for a provider failure: it is logged.</summary>
    public async Task TellProviderAsync(string customerId, BillingCustomer contact, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contact);
        try
        {
            if (!await gateway.SetOrganizationContactAsync(customerId, contact, cancellationToken))
            {
                LogNotOrganizationCustomer(logger, contact.OrganizationId);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogContactFailed(logger, ex, contact.OrganizationId, contact.UserId);
        }
    }

    private async Task<Guid?> MoveAsync(
        OrganizationDetail detail, IReadOnlyList<Subscription> subscriptions, Guid? named, CancellationToken cancellationToken)
    {
        var liveOwners = LiveOwnersOf(detail);
        if (liveOwners.Count == 0)
        {
            if (subscriptions.Any(s => BillingPlans.IsRunning(s.Status)))
            {
                LogNobody(logger, detail.Id);
            }

            return null;
        }

        // The usual case: nothing moves, whatever the order of the Owners.
        if (BusinessHolder.NextHolder(subscriptions, liveOwners, named) is null
            || BusinessHolder.NextHolder(subscriptions, await InOrderAsync(detail.Id, liveOwners, cancellationToken), named) is not { } holder)
        {
            return null;
        }

        var rows = await store.MoveOrganizationSubscriptionsAsync(detail.Id, holder, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
        LogMoved(logger, rows, detail.Id, holder);
        return holder;
    }

    private static List<Guid> LiveOwnersOf(OrganizationDetail detail) =>
        [.. detail.CompanyAdmins.Where(a => !a.IsDeleted).Select(a => a.UserId)];

    /// <summary>The live Owners, the longest-serving first; the order is only looked up when there is more than one.</summary>
    private async Task<IReadOnlyList<Guid>> InOrderAsync(Guid organizationId, List<Guid> liveOwners, CancellationToken cancellationToken) =>
        liveOwners.Count < 2 ? liveOwners : await owners.ListLiveOwnersAsync(organizationId, cancellationToken);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Rows} Business subscription rows of organization {OrganizationId} moved to its Owner {UserId}")]
    private static partial void LogMoved(ILogger logger, int rows, Guid organizationId, Guid userId);

    [LoggerMessage(Level = LogLevel.Warning, Message =
        "Organization {OrganizationId} has a running Business subscription and no live Owner. Name an Owner")]
    private static partial void LogNobody(ILogger logger, Guid organizationId);

    [LoggerMessage(Level = LogLevel.Warning, Message =
        "The payment provider still writes to the former Owner of organization {OrganizationId}: the contact {UserId} could not be stored there. Name the Owner again to repeat it")]
    private static partial void LogContactFailed(ILogger logger, Exception exception, Guid? organizationId, Guid userId);

    [LoggerMessage(Level = LogLevel.Warning, Message =
        "The payment provider's customer of organization {OrganizationId} is gone or not tagged with it; its contact was not changed")]
    private static partial void LogNotOrganizationCustomer(ILogger logger, Guid? organizationId);
}

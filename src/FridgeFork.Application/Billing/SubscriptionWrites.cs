using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Billing;
using Microsoft.Extensions.Logging;

namespace FridgeFork.Application.Billing;

/// <summary>
/// The only way an action or a job writes a stored <see cref="Subscription"/>. A webhook can save the same row at the same
/// moment, and a save writes every column, so a copy that was read earlier would undo the webhook. The work therefore runs
/// under the customer lock of the webhooks (<see cref="HandlePaymentWebhookHandler"/>), on the row as it is <b>inside</b> that
/// lock, and changes only what the action decides.
/// <para>
/// <b>No customer yet.</b> A prepaid trial starts without the provider, so its row has no customer lock until its pay page is
/// opened. As long as the row names no customer, the row lock (<see cref="HandlePaymentWebhookHandler.RowLock"/>) protects it,
/// and the pay link and its webhook store the customer under that lock.
/// </para>
/// <para>
/// <b>Lock order:</b> <c>checkout-prepaid:{user}</c> (<see cref="StartCheckoutHandler"/>), the customer lock, the row lock, the
/// organization's row, then account rows by ascending id. So nobody waits for the customer lock while holding the row lock. The
/// locks are not re-entrant: what runs inside (<see cref="SubscriptionAccess"/>, <see cref="OrganizationBillingSync"/>,
/// <see cref="BusinessHolderSync.EnsureAsync"/>) never takes one.
/// </para>
/// </summary>
public sealed partial class SubscriptionWrites(IBillingStore store, ILogger<SubscriptionWrites> logger)
{
    /// <summary>
    /// Runs <paramref name="work"/> with the current row of <paramref name="seen"/>, while the webhooks of its customer wait. For
    /// a row without a provider customer, the webhook that would store one waits.
    /// </summary>
    /// <exception cref="BillingBusyException">The lock was not granted in time; <paramref name="work"/> has not run.</exception>
    public async Task<T> WithCurrentAsync<T>(
        Subscription seen, Func<Subscription, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(work);
        var customerId = seen.ProviderCustomerId;
        if (customerId is null)
        {
            var (result, storedMeanwhile) = await store.RunExclusiveAsync(
                HandlePaymentWebhookHandler.RowLock(seen.Id),
                HandlePaymentWebhookHandler.LockTimeout,
                async ct =>
                {
                    var current = await ReadAsync(seen.Id, ct);
                    return current.ProviderCustomerId is { } known
                        ? (Result: default(T), Customer: known)
                        : (Result: await work(current, ct), Customer: null);
                },
                cancellationToken);
            if (storedMeanwhile is null)
            {
                return result!;
            }

            // A pay page was opened meanwhile, so its webhooks may be on the way. Their lock comes before the row lock, which is
            // released by now.
            customerId = storedMeanwhile;
        }

        return await store.RunExclusiveAsync(
            HandlePaymentWebhookHandler.CustomerLock(seen.Provider, customerId),
            HandlePaymentWebhookHandler.LockTimeout,
            async ct => await work(await ReadAsync(seen.Id, ct), ct),
            cancellationToken);
    }

    /// <summary>
    /// Saves a change the provider has <b>already accepted</b>, and then runs <paramref name="follow"/> (the access or the
    /// organization) inside the same lock. Returns the row as it is now:
    /// <list type="bullet">
    /// <item>A row that is over by now (Ended, Withdrawn) is never brought back: nothing is saved and
    /// <paramref name="follow"/> does not run.</item>
    /// <item>When the lock is not granted, "try again" would be wrong, because the change is made and the provider's own event
    /// about it writes the row. So <paramref name="change"/> is applied to <paramref name="seen"/> in memory only, and the
    /// caller answers normally.</item>
    /// </list>
    /// </summary>
    public async Task<Subscription> SaveAcceptedAsync(
        Subscription seen,
        Func<Subscription, CancellationToken, Task> change,
        Func<Subscription, CancellationToken, Task>? follow,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(change);
        try
        {
            return await WithCurrentAsync(
                seen,
                async (row, ct) =>
                {
                    if (!BillingPlans.IsRunning(row.Status))
                    {
                        return row;
                    }

                    await change(row, ct);
                    await store.UpdateSubscriptionAsync(row, ct);
                    if (follow is not null)
                    {
                        await follow(row, ct);
                    }

                    return row;
                },
                cancellationToken);
        }
        catch (BillingBusyException ex)
        {
            LogLeftToTheEvent(logger, ex, seen.Id);
            await change(seen, cancellationToken);
            return seen;
        }
    }

    /// <summary>The same for a change that needs no reads of its own.</summary>
    public Task<Subscription> SaveAcceptedAsync(
        Subscription seen,
        Action<Subscription> change,
        Func<Subscription, CancellationToken, Task>? follow,
        CancellationToken cancellationToken) =>
        SaveAcceptedAsync(
            seen,
            (row, _) =>
            {
                change(row);
                return Task.CompletedTask;
            },
            follow,
            cancellationToken);

    /// <summary>
    /// What a cancellation at the period end (<paramref name="snapshot"/>: the provider's answer) changes on a row. A
    /// cancellation time or a period end that a webhook has stored already stays.
    /// </summary>
    public static void StopRenewal(Subscription row, SubscriptionSnapshot snapshot, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(snapshot);
        row.Status = SubscriptionStatus.CancelAtPeriodEnd;
        row.CanceledAt ??= nowUtc;
        row.CurrentPeriodEnd ??= snapshot.CurrentPeriodEnd;
    }

    private async Task<Subscription> ReadAsync(Guid subscriptionId, CancellationToken cancellationToken) =>
        await store.GetSubscriptionAsync(subscriptionId, cancellationToken)
        ?? throw new EntityNotFoundException("Subscription", subscriptionId.ToString());

    [LoggerMessage(Level = LogLevel.Warning, Message =
        "The payment provider accepted a change of subscription {SubscriptionId}, but another change held its lock: not saved here, the provider's event will do it")]
    private static partial void LogLeftToTheEvent(ILogger logger, Exception exception, Guid subscriptionId);
}

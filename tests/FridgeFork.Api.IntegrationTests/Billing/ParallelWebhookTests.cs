using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>A provider sends all events of one purchase at the same moment: every answer is 2xx and the plan is granted once.</summary>
[Collection(DatabaseCollection.A)]
[Trait("DbGroup", "A")]
[Trait("Category", "Database")]
public sealed class ParallelWebhookTests(SqlServerFixture database) : WebhookTestBase(database)
{
    private const int Rounds = 6;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AllEventsOfOnePurchase_AtOnce_AllSucceed_AndGrantOnce(bool trial)
    {
        await StartBillingAsync();
        var problems = new List<string>();
        for (var round = 0; round < Rounds; round++)
        {
            var (user, session) = await ConsumerAsync();
            var checkoutId = await StartCheckoutAsync(session.AccessToken, "proYearly", "autoRenew", trial);
            var events = await PurchaseEventsAsync(checkoutId);

            var answers = await DeliverTogetherAsync(events);

            problems.AddRange(answers.Where(a => (int)a.Status is < 200 or > 299).Select(a => $"round {round}: HTTP {(int)a.Status} {a.Body}"));
            var stored = await StoredUserAsync(user.Id);
            var subscriptions = await DbAsync(db => db.Subscriptions.AsNoTracking().Where(s => s.UserId == user.Id).ToListAsync(Token));
            var payments = await DbAsync(db => db.SubscriptionPayments.CountAsync(
                p => db.Subscriptions.Any(s => s.Id == p.SubscriptionId && s.UserId == user.Id), Token));
            var now = App.Clock.GetUtcNow().UtcDateTime;
            if (!await HasPaidRoleAsync(user.Id))
            {
                problems.Add($"round {round}: no paid role");
            }

            if (stored.ProExpiresAt is null || stored.ProExpiresAt < now.AddDays(trial ? 6 : 360))
            {
                problems.Add($"round {round}: ProExpiresAt {stored.ProExpiresAt:O}");
            }

            if (trial && stored.TrialUsedAt is null)
            {
                problems.Add($"round {round}: TrialUsedAt not set");
            }

            if (subscriptions.Count != 1)
            {
                problems.Add($"round {round}: {subscriptions.Count} subscription rows");
            }
            else
            {
                var row = subscriptions[0];
                var expected = trial ? SubscriptionStatus.Trialing : SubscriptionStatus.Active;
                if (row.Status != expected)
                {
                    problems.Add($"round {round}: status {row.Status}, expected {expected}");
                }

                if (row.CurrentPeriodEnd is null || row.CurrentPeriodEnd < now.AddDays(trial ? 6 : 360)
                    || (trial && row.CurrentPeriodEnd != row.TrialEndsAt))
                {
                    problems.Add($"round {round}: period end {row.CurrentPeriodEnd:O}, trial end {row.TrialEndsAt:O}");
                }
            }

            if (payments != (trial ? 0 : 1))
            {
                problems.Add($"round {round}: {payments} payment rows");
            }
        }

        problems.ShouldBeEmpty(string.Join("\n", problems));
    }

    /// <summary>The store on its own: what parallel webhook handlers do to one account, from separate request scopes.</summary>
    [Fact]
    public async Task ParallelRoleAndTrialWrites_OnOneAccount_AllSucceed()
    {
        await StartBillingAsync();
        var problems = new List<string>();
        for (var round = 0; round < Rounds; round++)
        {
            var (user, _) = await ConsumerAsync();
            var now = App.Clock.GetUtcNow().UtcDateTime;
            var expires = now.AddDays(7);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            async Task<bool> InScopeAsync(Func<IUserAdministration, Task<bool>> work)
            {
                await using var scope = App.Factory.Services.CreateAsyncScope();
                var users = scope.ServiceProvider.GetRequiredService<IUserAdministration>();
                await gate.Task.WaitAsync(Token);
                return await work(users);
            }

            var roleWrites = Enumerable.Range(0, 4).Select(_ => InScopeAsync(async users =>
                await users.SetRoleAsync(user.Id, RoleLevel.Pro, expires, clearPlanRequest: true, Token) is not null)).ToList();
            var trialWrites = Enumerable.Range(0, 4).Select(_ => InScopeAsync(users => users.MarkTrialUsedAsync(user.Id, now, Token))).ToList();
            var all = roleWrites.Concat(trialWrites).ToList();
            gate.SetResult();
            try
            {
                await Task.WhenAll(all);
            }
            catch (Exception)
            {
                // Reported per task below.
            }

            problems.AddRange(all.Where(t => t.IsFaulted).Select(t => $"round {round}: {t.Exception!.GetBaseException().Message}"));
            var marked = trialWrites.Count(t => t.IsCompletedSuccessfully && t.Result);
            if (marked != 1 && trialWrites.All(t => t.IsCompletedSuccessfully))
            {
                problems.Add($"round {round}: {marked} calls reported setting TrialUsedAt");
            }

            if (!await HasPaidRoleAsync(user.Id) || (await StoredUserAsync(user.Id)).TrialUsedAt is null)
            {
                problems.Add($"round {round}: role or TrialUsedAt missing afterwards");
            }
        }

        problems.ShouldBeEmpty(string.Join("\n", problems));
    }
}

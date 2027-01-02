using System.Net;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Billing;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// The Business subscription follows the Owner: its holder and the provider's contact, open checkout links, later webhooks and
/// e-mails, and Owner changes that run at the same time as each other and as webhooks.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class OwnerSubscriptionTests(SqlServerFixture database) : OwnerRoundTestBase(database)
{
    private async Task<Guid?> ContactOfAsync(Guid organizationId) =>
        Fake.CustomerContact((await RowAsync(organizationId)).ProviderCustomerId!)?.UserId;

    [Fact]
    public async Task Replace_MovesTheHolderAndTheProviderContact_AndLaterMailGoesToTheNewOwner()
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = await SubscribeAsync(tenant.OrganizationId, superAdmin);
        var successor = await MemberAsync(tenant.OrganizationId);
        (await ContactOfAsync(tenant.OrganizationId)).ShouldBe(tenant.Admin.Id);

        await AssignOkAsync(superAdmin, tenant.OrganizationId, successor.User.Id, replace: tenant.Admin.Id);

        (await RowAsync(tenant.OrganizationId)).UserId.ShouldBe(successor.User.Id);
        (await ContactOfAsync(tenant.OrganizationId)).ShouldBe(successor.User.Id);
        using (var business = await GetAsync(Business(tenant.OrganizationId), superAdmin))
        {
            var dto = await JsonOkAsync(business);
            dto.GetProperty("ownerUserId").GetGuid().ShouldBe(successor.User.Id);
            dto.GetProperty("ownerEmail").GetString().ShouldBe(successor.User.Email);
        }

        var formerBefore = SubjectsTo(tenant.Admin.Email).Count();
        var successorBefore = SubjectsTo(successor.User.Email).Count();
        await CompleteAsync(sessionId, "trialWillEnd");
        SubjectsTo(successor.User.Email).Count().ShouldBe(successorBefore + 1, "the trial-ending e-mail");
        await CompleteAsync(sessionId, "paymentFailed");
        SubjectsTo(successor.User.Email).Count().ShouldBe(successorBefore + 2, "the payment-failed e-mail");
        SubjectsTo(tenant.Admin.Email).Count().ShouldBe(formerBefore);
    }

    [Fact]
    public async Task AWebhook_RepairsARowThatStillNamesAFormerOwner()
    {
        var (tenant, superAdmin) = await StartAsync();
        await SubscribeAsync(tenant.OrganizationId, superAdmin);
        var successor = await MemberAsync(tenant.OrganizationId);
        await AssignOkAsync(superAdmin, tenant.OrganizationId, successor.User.Id, replace: tenant.Admin.Id);
        await DbAsync(db => db.Subscriptions.Where(s => s.OrganizationId == tenant.OrganizationId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.UserId, tenant.Admin.Id), Token));
        var row = await RowAsync(tenant.OrganizationId);
        using (var business = await GetAsync(Business(tenant.OrganizationId), superAdmin))
        {
            (await JsonOkAsync(business)).GetProperty("ownerUserId").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null, "the holder is no Owner");
        }

        var (status, body) = await DeliverAsync(Fake.CreateDelivery("evt_repair", "customer.subscription.updated", row.ProviderSubscriptionId));

        status.ShouldBe(HttpStatusCode.OK, body);
        (await RowAsync(tenant.OrganizationId)).UserId.ShouldBe(successor.User.Id);
    }

    [Fact]
    public async Task APurchaseThatFinishesAfterTheReplacement_BelongsToTheNewOwner()
    {
        var (tenant, superAdmin) = await StartAsync();
        var sessionId = SessionIdOf(await FollowAsync(await SendLinkAsync(tenant.OrganizationId, superAdmin)));
        var successor = await MemberAsync(tenant.OrganizationId);
        await AssignOkAsync(superAdmin, tenant.OrganizationId, successor.User.Id, replace: tenant.Admin.Id);

        await CompleteAsync(sessionId);

        (await RowAsync(tenant.OrganizationId)).UserId.ShouldBe(successor.User.Id);
        (await ContactOfAsync(tenant.OrganizationId)).ShouldBe(successor.User.Id);
    }

    [Fact]
    public async Task ALinkSentBeforeTheReplacement_WorksForTheNewOwner()
    {
        var (tenant, superAdmin) = await StartAsync();
        var link = await SendLinkAsync(tenant.OrganizationId, superAdmin);
        var successor = await MemberAsync(tenant.OrganizationId);
        await AssignOkAsync(superAdmin, tenant.OrganizationId, successor.User.Id, replace: tenant.Admin.Id);

        await CompleteAsync(SessionIdOf(await FollowAsync(link)));

        (await RowAsync(tenant.OrganizationId)).UserId.ShouldBe(successor.User.Id);
        (await ContactOfAsync(tenant.OrganizationId)).ShouldBe(successor.User.Id);
    }

    [Fact]
    public async Task ALink_OfACompanyWithoutAnyOwner_IsInvalid()
    {
        var (tenant, superAdmin) = await StartAsync();
        var link = await SendLinkAsync(tenant.OrganizationId, superAdmin);
        using (var revoke = await RevokeAsync(superAdmin, tenant.OrganizationId, tenant.Admin.Id))
        {
            revoke.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        (await FollowAsync(link)).ShouldContain("business=invalid");
    }

    [Fact]
    public async Task AProviderFailureOnTheContact_IsStill200_AndTheSameCallSendsItAgain()
    {
        var (tenant, superAdmin) = await StartAsync();
        await SubscribeAsync(tenant.OrganizationId, superAdmin);
        var successor = await MemberAsync(tenant.OrganizationId);
        GatewayFault.Arm(nameof(IPaymentGateway.SetOrganizationContactAsync), () => new PaymentProviderException("down (test)"));

        await AssignOkAsync(superAdmin, tenant.OrganizationId, successor.User.Id, replace: tenant.Admin.Id);

        GatewayFault.Fired.ShouldBeGreaterThan(0);
        (await RowAsync(tenant.OrganizationId)).UserId.ShouldBe(successor.User.Id);
        (await ContactOfAsync(tenant.OrganizationId)).ShouldBe(tenant.Admin.Id, "the provider did not take it");

        GatewayFault.Disarm();
        await AssignOkAsync(superAdmin, tenant.OrganizationId, successor.User.Id, replace: tenant.Admin.Id);

        (await ContactOfAsync(tenant.OrganizationId)).ShouldBe(successor.User.Id);
    }

    // ---------------------------------------------------------------- at the same time

    [Fact]
    public async Task TwoRevokesAtOnce_LeaveExactlyOneOwner()
    {
        var (tenant, superAdmin) = await StartAsync();
        await SubscribeAsync(tenant.OrganizationId, superAdmin);
        var second = await MemberAsync(tenant.OrganizationId);
        for (var round = 0; round < 4; round++)
        {
            await AssignOkAsync(superAdmin, tenant.OrganizationId, tenant.Admin.Id);
            await AssignOkAsync(superAdmin, tenant.OrganizationId, second.User.Id);

            var answers = await Task.WhenAll(
                RevokeAsync(superAdmin, tenant.OrganizationId, tenant.Admin.Id),
                RevokeAsync(superAdmin, tenant.OrganizationId, second.User.Id));

            answers.Select(a => a.StatusCode).ShouldBe([HttpStatusCode.NoContent, HttpStatusCode.Conflict], ignoreOrder: true, $"round {round}");
            var owners = new[] { await IsOwnerAsync(tenant.Admin.Id), await IsOwnerAsync(second.User.Id) };
            owners.Count(o => o).ShouldBe(1, $"round {round}");
            (await RowAsync(tenant.OrganizationId)).UserId.ShouldBe(owners[0] ? tenant.Admin.Id : second.User.Id);
        }
    }

    [Fact]
    public async Task TwoReplacementsOfTheSameOwnerAtOnce_BothSucceed_AndALiveOwnerHolds()
    {
        var (tenant, superAdmin) = await StartAsync();
        await SubscribeAsync(tenant.OrganizationId, superAdmin);
        var first = await MemberAsync(tenant.OrganizationId);
        var second = await MemberAsync(tenant.OrganizationId);

        var answers = await Task.WhenAll(
            AssignAsync(superAdmin, tenant.OrganizationId, first.User.Id, replace: tenant.Admin.Id),
            AssignAsync(superAdmin, tenant.OrganizationId, second.User.Id, replace: tenant.Admin.Id));

        answers.ShouldAllBe(a => a.StatusCode == HttpStatusCode.OK);
        (await IsOwnerAsync(tenant.Admin.Id)).ShouldBeFalse();
        (await IsOwnerAsync(first.User.Id)).ShouldBeTrue();
        (await IsOwnerAsync(second.User.Id)).ShouldBeTrue();
        (await RowAsync(tenant.OrganizationId)).UserId.ShouldBeOneOf(first.User.Id, second.User.Id);
    }

    [Fact]
    public async Task AReplacement_AtTheSameTimeAsWebhooksOfTheRunningSubscription_IsNotUndone()
    {
        var (tenant, superAdmin) = await StartAsync();
        await SubscribeAsync(tenant.OrganizationId, superAdmin);
        var owner = tenant.Admin.Id;
        var next = (await MemberAsync(tenant.OrganizationId)).User.Id;
        var providerSubscriptionId = (await RowAsync(tenant.OrganizationId)).ProviderSubscriptionId;
        for (var round = 0; round < 4; round++)
        {
            var deliveries = Enumerable.Range(0, 5)
                .Select(i => DeliverAsync(Fake.CreateDelivery($"evt_run_{round}_{i}", "customer.subscription.updated", providerSubscriptionId)))
                .ToList();
            var assign = AssignAsync(superAdmin, tenant.OrganizationId, next, replace: owner);

            var delivered = await Task.WhenAll(deliveries);
            using var assigned = await assign;

            delivered.ShouldAllBe(d => d.Status == HttpStatusCode.OK);
            assigned.StatusCode.ShouldBe(HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync(Token));
            (await RowAsync(tenant.OrganizationId)).UserId.ShouldBe(next, $"round {round}");
            (await ContactOfAsync(tenant.OrganizationId)).ShouldBe(next, $"round {round}");
            (owner, next) = (next, owner);
        }
    }

    [Fact]
    public async Task AReplacement_AtTheSameTimeAsThePurchaseWebhooks_EndsWithTheNewOwnerHolding()
    {
        var (tenant, superAdmin) = await StartAsync();
        var problems = new List<string>();
        for (var round = 0; round < 4; round++)
        {
            var company = round == 0 ? tenant : await NewTenantAsync($"Race {round}");
            var sessionId = SessionIdOf(await FollowAsync(await SendLinkAsync(company.OrganizationId, superAdmin)));
            var successor = await MemberAsync(company.OrganizationId);
            var events = Fake.Simulate(sessionId, Infrastructure.Payments.FakeCheckoutOutcome.Paid);

            var assign = AssignAsync(superAdmin, company.OrganizationId, successor.User.Id, replace: company.Admin.Id);
            var delivered = await Task.WhenAll(events.Select(DeliverAsync));
            using var assigned = await assign;

            problems.AddRange(delivered.Where(d => d.Status != HttpStatusCode.OK).Select(d => $"round {round}: webhook {(int)d.Status} {d.Body}"));
            assigned.StatusCode.ShouldBe(HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync(Token));
            var row = await RowAsync(company.OrganizationId);
            if (row.UserId != successor.User.Id)
            {
                problems.Add($"round {round}: the row is held by the former Owner");
            }

            if (Fake.CustomerContact(row.ProviderCustomerId!)?.UserId != successor.User.Id)
            {
                problems.Add($"round {round}: the provider writes to the former Owner");
            }
        }

        problems.ShouldBeEmpty(string.Join("\n", problems));
    }
}

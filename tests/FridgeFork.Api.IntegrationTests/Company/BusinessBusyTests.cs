using FridgeFork.Api.IntegrationTests.Billing;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Infrastructure.Payments;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// The SuperAdmin's Business changes after the provider accepted them: a busy customer lock (normal answer, the provider's event
/// writes the row) and a subscription that is over by then (audit row, no e-mail, nothing brought back).
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class BusinessBusyTests(SqlServerFixture database) : OwnerRoundTestBase(database)
{
    private readonly Fault _fault = new();
    private readonly Interleave _hook = new();

    private async Task<(Tenant Tenant, string SuperAdmin, string SessionId)> SubscribedAsync()
    {
        await StartAsync(
            ShoppingSeed.SeedAsync,
            new Dictionary<string, string?>
            {
                ["App:PublicWebBaseUrl"] = "https://fridgefork.test",
                ["Billing:CheckoutEnabled"] = "true",
            },
            BillingFaults.Wire(_fault, _hook));
        var tenant = await NewTenantAsync();
        var superAdmin = (await SuperAdminAsync()).AccessToken;
        var sessionId = await SubscribeAsync(tenant.OrganizationId, superAdmin);
        return (tenant, superAdmin, sessionId);
    }

    private Task<HttpResponseMessage> ChangeAsync(string action, Guid organizationId, string superAdmin) =>
        action == "kitchens"
            ? SendAsync(HttpMethod.Put, Business(organizationId, "-kitchens"), superAdmin, new { kitchens = 5 })
            : SendAsync(HttpMethod.Post, Business(organizationId, "-cancel"), superAdmin, new { });

    private Task<(int?, DateTime?)> OrganizationStateAsync(Guid id) =>
        DbAsync(async db =>
        {
            var organization = await db.Organizations.AsNoTracking().SingleAsync(o => o.Id == id, Token);
            return ((int?)organization.BusinessKitchens, (DateTime?)organization.BusinessExpiresAt);
        });

    private static string AuditOf(string action) =>
        action == "kitchens" ? "organizations.business-kitchens-changed" : "organizations.business-canceled";

    [Theory]
    [InlineData("kitchens")]
    [InlineData("cancel")]
    public async Task ABusyLock_AfterTheProviderAccepted_AnswersNormally_AndTheEventWritesTheRow(string action)
    {
        var (tenant, superAdmin, _) = await SubscribedAsync();
        var before = await RowAsync(tenant.OrganizationId);
        _fault.Arm(nameof(IBillingStore.RunExclusiveAsync), () => new BillingBusyException());

        using var response = await ChangeAsync(action, tenant.OrganizationId, superAdmin);
        var dto = await JsonOkAsync(response);

        _fault.Fired.ShouldBeGreaterThan(0);
        _fault.Disarm();
        if (action == "kitchens")
        {
            dto.GetProperty("kitchens").GetInt32().ShouldBe(5);
            (await RowAsync(tenant.OrganizationId)).Quantity.ShouldBe(before.Quantity);
        }
        else
        {
            dto.GetProperty("cancelAtPeriodEnd").GetBoolean().ShouldBeTrue();
            (await RowAsync(tenant.OrganizationId)).Status.ShouldBe(before.Status);
        }

        (await App.AuditAsync(AuditOf(action))).Count.ShouldBe(1);
        var (status, body) = await DeliverAsync(Fake.CreateDelivery("evt_later", "customer.subscription.updated", before.ProviderSubscriptionId));
        ((int)status).ShouldBe(200, body);
        var stored = await RowAsync(tenant.OrganizationId);
        if (action == "kitchens")
        {
            stored.Quantity.ShouldBe(5);
        }
        else
        {
            stored.Status.ShouldBe(SubscriptionStatus.CancelAtPeriodEnd);
        }
    }

    [Theory]
    [InlineData("kitchens")]
    [InlineData("cancel")]
    public async Task ASubscriptionThatIsOverByThen_IsNotBroughtBack_ButTheSuperAdminsActionIsAudited(string action)
    {
        var (tenant, superAdmin, sessionId) = await SubscribedAsync();
        var member = action == "kitchens" ? nameof(IPaymentGateway.SetQuantityAsync) : nameof(IPaymentGateway.CancelAtPeriodEndAsync);
        var mailsAfterTheEnd = 0;
        // The rows as the "ended" event left them (it reads the provider, so it may well have the new kitchens).
        Subscription? afterEvent = null;
        (int?, DateTime?) organizationAfterEvent = default;
        _hook.During(member, async () =>
        {
            foreach (var delivery in Fake.Simulate(sessionId, FakeCheckoutOutcome.End))
            {
                var (status, body) = await DeliverAsync(delivery);
                ((int)status).ShouldBe(200, body);
            }

            mailsAfterTheEnd = App.Emails.Sent.Count;
            afterEvent = await RowAsync(tenant.OrganizationId);
            organizationAfterEvent = await OrganizationStateAsync(tenant.OrganizationId);
        });

        using var response = await ChangeAsync(action, tenant.OrganizationId, superAdmin);
        await JsonOkAsync(response);
        await _hook.FinishAsync();

        var row = await RowAsync(tenant.OrganizationId);
        row.Status.ShouldBe(SubscriptionStatus.Ended);
        row.Quantity.ShouldBe(afterEvent.ShouldNotBeNull().Quantity);
        row.CanceledAt.ShouldBe(afterEvent!.CanceledAt);
        (await OrganizationStateAsync(tenant.OrganizationId)).ShouldBe(organizationAfterEvent, "the action changes nothing any more");
        App.Emails.Sent.Count.ShouldBe(mailsAfterTheEnd, "the action itself sends no e-mail");
        (await App.AuditAsync(AuditOf(action))).Count.ShouldBe(1);
    }
}

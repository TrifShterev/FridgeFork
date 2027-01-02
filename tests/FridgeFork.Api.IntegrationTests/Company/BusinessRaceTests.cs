using FridgeFork.Api.IntegrationTests.Billing;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Domain.Organizations;
using FridgeFork.Infrastructure.Payments;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Api.IntegrationTests.Company;

/// <summary>
/// The SuperAdmin's changes of a Business subscription with a webhook of the same subscription in the middle of them (races 4
/// and 5 of the billing-row-races round, see <see cref="Interleave"/>): both changes must be there afterwards.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class BusinessRaceTests(SqlServerFixture database) : OwnerRoundTestBase(database)
{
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
            Interleave.Wire(_hook));
        var tenant = await NewTenantAsync();
        var superAdmin = (await SuperAdminAsync()).AccessToken;
        var sessionId = await SubscribeAsync(tenant.OrganizationId, superAdmin);
        return (tenant, superAdmin, sessionId);
    }

    private FakeWebhookDelivery Prepare(string sessionId, FakeCheckoutOutcome outcome, string type) =>
        Fake.Simulate(sessionId, outcome).Single(d => d.Body.Contains($"\"{type}\"", StringComparison.Ordinal));

    private Task<Organization> OrganizationAsync(Guid id) =>
        DbAsync(db => db.Organizations.AsNoTracking().SingleAsync(o => o.Id == id, Token));

    [Fact]
    public async Task R04_ChangingTheKitchens_WithAFailedPaymentInTheMiddle_KeepsTheFailureMark()
    {
        var (tenant, superAdmin, sessionId) = await SubscribedAsync();
        var failed = Prepare(sessionId, FakeCheckoutOutcome.PaymentFailed, "invoice.payment_failed");
        var invoiceId = Fake.OpenInvoiceOf((await RowAsync(tenant.OrganizationId)).ProviderSubscriptionId!);
        _hook.DeliverDuring(nameof(IPaymentGateway.SetQuantityAsync), DeliverAsync, failed);

        using var response = await SendAsync(HttpMethod.Put, Business(tenant.OrganizationId, "-kitchens"), superAdmin, new { kitchens = 5 });
        var dto = await JsonOkAsync(response);
        await _hook.FinishAsync();

        var row = await RowAsync(tenant.OrganizationId);
        row.Quantity.ShouldBe(5);
        row.PaymentFailedInvoiceId.ShouldBe(invoiceId, "the failed-payment mark of the webhook must stay");
        row.PaymentFailedAt.ShouldNotBeNull();
        (await OrganizationAsync(tenant.OrganizationId)).BusinessKitchens.ShouldBe(5);
        dto.GetProperty("kitchens").GetInt32().ShouldBe(5);
    }

    [Theory]
    [InlineData("failedPayment")]
    [InlineData("paidRenewal")]
    public async Task R05_CancellingBusiness_WithAWebhookInTheMiddle_KeepsItsChange(string webhook)
    {
        var (tenant, superAdmin, sessionId) = await SubscribedAsync();
        var before = await RowAsync(tenant.OrganizationId);
        var delivery = webhook == "failedPayment"
            ? Prepare(sessionId, FakeCheckoutOutcome.PaymentFailed, "invoice.payment_failed")
            : Prepare(sessionId, FakeCheckoutOutcome.Renew, "invoice.paid");
        var providerEnd = (await Fake.GetSubscriptionAsync(before.ProviderSubscriptionId!, Token))!.CurrentPeriodEnd!.Value;
        var invoiceId = webhook == "failedPayment" ? Fake.OpenInvoiceOf(before.ProviderSubscriptionId!) : null;
        _hook.DeliverDuring(nameof(IPaymentGateway.CancelAtPeriodEndAsync), DeliverAsync, delivery);

        using var response = await SendAsync(HttpMethod.Post, Business(tenant.OrganizationId, "-cancel"), superAdmin, new { });
        var dto = await JsonOkAsync(response);
        await _hook.FinishAsync();

        var row = await RowAsync(tenant.OrganizationId);
        row.Status.ShouldBe(SubscriptionStatus.CancelAtPeriodEnd);
        if (webhook == "failedPayment")
        {
            row.PaymentFailedInvoiceId.ShouldBe(invoiceId, "the failed-payment mark of the webhook must stay");
            row.PaymentFailedAt.ShouldNotBeNull();
        }
        else
        {
            row.CurrentPeriodEnd!.Value.ShouldBe(providerEnd, TimeSpan.FromSeconds(1), "the renewed period must not be moved back");
        }

        (await OrganizationAsync(tenant.OrganizationId)).BusinessExpiresAt!.Value
            .ShouldBe(row.CurrentPeriodEnd!.Value, TimeSpan.FromSeconds(1), "the organization ends exactly with the paid period");
        dto.GetProperty("cancelAtPeriodEnd").GetBoolean().ShouldBeTrue();
        (await App.AuditAsync("organizations.business-canceled")).Count.ShouldBe(1);
    }
}

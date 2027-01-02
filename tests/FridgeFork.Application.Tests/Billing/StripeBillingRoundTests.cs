using System.Net;
using System.Reflection;
using System.Text;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Billing;
using FridgeFork.Domain.Common;
using FridgeFork.Infrastructure.Payments;
using Microsoft.Extensions.Logging.Abstractions;
using Stripe;

namespace FridgeFork.Application.Tests.Billing;

/// <summary>
/// The Stripe gateway without Stripe: the customer id every handled webhook carries, and the change of a company customer's
/// contact against a stub HTTP handler. Nothing leaves the process.
/// </summary>
public sealed class StripeBillingRoundTests
{
    private const string WebhookSecret = "whsec_test_round";
    private static readonly Guid Organization = Guid.NewGuid();
    private static readonly Guid Owner = Guid.NewGuid();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static StripePaymentGateway Gateway() => new(
        new BillingOptions { Stripe = new StripeBillingOptions { SecretKey = "sk_test_not_a_real_key", WebhookSecret = WebhookSecret } },
        TimeProvider.System,
        NullLogger<StripePaymentGateway>.Instance);

    // ---------------------------------------------------------------- webhooks: data.object.customer

    [Theory]
    [InlineData("checkout.session.completed", "checkout.session")]
    [InlineData("checkout.session.async_payment_succeeded", "checkout.session")]
    [InlineData("checkout.session.async_payment_failed", "checkout.session")]
    [InlineData("payment_intent.succeeded", "payment_intent")]
    [InlineData("invoice.paid", "invoice")]
    [InlineData("invoice.payment_failed", "invoice")]
    [InlineData("customer.subscription.created", "subscription")]
    [InlineData("customer.subscription.updated", "subscription")]
    [InlineData("customer.subscription.deleted", "subscription")]
    [InlineData("customer.subscription.trial_will_end", "subscription")]
    [InlineData("charge.refunded", "charge")]
    public void EveryHandledEvent_CarriesTheCustomerOfItsObject(string type, string objectName)
    {
        using var gateway = Gateway();

        var parsed = Parse(gateway, type, $$"""{"id":"obj_1","object":"{{objectName}}","customer":"cus_42"}""");

        parsed.Kind.ShouldNotBe(PaymentEventKind.Ignored);
        parsed.CustomerId.ShouldBe("cus_42");
    }

    [Fact]
    public void ARefundEvent_NamesNoCustomer_ButItsPayment()
    {
        using var gateway = Gateway();

        var parsed = Parse(gateway, "refund.updated", """{"id":"re_1","object":"refund","payment_intent":"pi_9"}""");

        parsed.CustomerId.ShouldBeNull();
        parsed.PaymentRef.ShouldBe("pi_9");
    }

    private static PaymentEvent Parse(StripePaymentGateway gateway, string type, string dataObject)
    {
        var body = """{"id":"evt_1","object":"event","api_version":"2020-08-27","created":1798891200,"type":"TYPE","data":{"object":DATA} }"""
            .Replace("TYPE", type, StringComparison.Ordinal).Replace("DATA", dataObject, StringComparison.Ordinal);
        return gateway.ParseWebhook(body, FakePaymentGateway.Sign(body, WebhookSecret, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
    }

    // ---------------------------------------------------------------- the company customer's contact

    private sealed class StripeStub(HttpStatusCode getStatus, string customerJson) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string Body)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Calls.Add((request.Method, request.RequestUri!.AbsolutePath, WebUtility.UrlDecode(body)));
            var status = request.Method == HttpMethod.Get ? getStatus : HttpStatusCode.OK;
            var json = status == HttpStatusCode.NotFound
                ? """{"error":{"type":"invalid_request_error","code":"resource_missing","message":"No such customer"}}"""
                : customerJson;
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private static StripePaymentGateway Stubbed(StripeStub stub)
    {
        var gateway = Gateway();
        var client = new StripeClient(
            "sk_test_not_a_real_key", httpClient: new SystemNetHttpClient(new HttpClient(stub), maxNetworkRetries: 0, enableTelemetry: false));
        typeof(StripePaymentGateway).GetField("_client", BindingFlags.Instance | BindingFlags.NonPublic).ShouldNotBeNull().SetValue(gateway, client);
        return gateway;
    }

    private static string CustomerJson(string email, Guid? organization, Guid? user = null)
    {
        var metadata = new Dictionary<string, string> { ["fridgefork_user_id"] = (user ?? Owner).ToString("D") };
        if (organization is { } id)
        {
            metadata["fridgefork_org"] = id.ToString("D");
        }

        return System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["id"] = "cus_1",
            ["object"] = "customer",
            ["email"] = email,
            ["preferred_locales"] = new[] { "en" },
            ["metadata"] = metadata,
        });
    }

    private static BillingCustomer Contact(string email) => new(Owner, email, "Acme", Language.En, Organization);

    [Fact]
    public async Task ANewOwner_UpdatesTheEmailAndTheUserOfTheCompanyCustomer()
    {
        var stub = new StripeStub(HttpStatusCode.OK, CustomerJson("old@example.test", Organization, user: Guid.NewGuid()));
        using var gateway = Stubbed(stub);

        (await gateway.SetOrganizationContactAsync("cus_1", Contact("new@example.test"), Token)).ShouldBeTrue();

        var update = stub.Calls.Single(c => c.Method == HttpMethod.Post);
        update.Path.ShouldBe("/v1/customers/cus_1");
        update.Body.ShouldContain("email=new@example.test");
        update.Body.ShouldContain($"metadata[fridgefork_user_id]={Owner:D}");
        update.Body.ShouldNotContain("fridgefork_org");
    }

    [Fact]
    public async Task TheSameContact_IsNotWrittenAgain()
    {
        var stub = new StripeStub(HttpStatusCode.OK, CustomerJson("same@example.test", Organization));
        using var gateway = Stubbed(stub);

        (await gateway.SetOrganizationContactAsync("cus_1", Contact("same@example.test"), Token)).ShouldBeTrue();

        stub.Calls.ShouldAllBe(c => c.Method == HttpMethod.Get);
    }

    [Theory]
    [InlineData("untagged")]
    [InlineData("another-organization")]
    [InlineData("deleted")]
    [InlineData("missing")]
    public async Task ACustomerThatIsNotTheCompanys_IsLeftAlone(string kind)
    {
        var json = kind switch
        {
            "untagged" => CustomerJson("old@example.test", null),
            "another-organization" => CustomerJson("old@example.test", Guid.NewGuid()),
            _ => """{"id":"cus_1","object":"customer","deleted":true}""",
        };
        var stub = new StripeStub(kind == "missing" ? HttpStatusCode.NotFound : HttpStatusCode.OK, json);
        using var gateway = Stubbed(stub);

        (await gateway.SetOrganizationContactAsync("cus_1", Contact("new@example.test"), Token)).ShouldBeFalse();

        stub.Calls.ShouldNotBeEmpty();
        stub.Calls.ShouldAllBe(c => c.Method == HttpMethod.Get);
    }
}

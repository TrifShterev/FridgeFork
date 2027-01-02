using System.Net;
using System.Reflection;
using System.Text;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Billing;
using FridgeFork.Domain.Billing;
using FridgeFork.Infrastructure.Payments;
using Microsoft.Extensions.Logging.Abstractions;
using Stripe;

namespace FridgeFork.Application.Tests.Billing;

/// <summary>
/// Which errors of a Stripe refund prove that nothing was refunded (test 13 of the small gaps of the billing-row-races round):
/// a refusal, an unknown outcome (<see cref="PaymentProviderUnreachableException"/>), or the refund that was made after all.
/// A stub HTTP handler stands for Stripe; nothing leaves the process.
/// </summary>
public sealed class StripeRefundOutcomeTests
{
    private static readonly Guid RefundId = Guid.Parse("0a6f3a2e-6d4c-4f0e-9a6b-2f1d8c5b7e10");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class RefundStub(HttpStatusCode createStatus, string createBody, HttpStatusCode listStatus, string listBody) : HttpMessageHandler
    {
        public List<HttpMethod> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri!.AbsolutePath.ShouldBe("/v1/refunds");
            Calls.Add(request.Method);
            var (status, body) = request.Method == HttpMethod.Get ? (listStatus, listBody) : (createStatus, createBody);
            var type = body.StartsWith('<') ? "text/html" : "application/json";
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, type) });
        }
    }

    private static string Error(string type) => $$$"""{"error":{"type":"{{{type}}}","message":"test"}}""";

    private static string List(params string[] refunds) =>
        $$"""{"object":"list","has_more":false,"url":"/v1/refunds","data":[{{string.Join(',', refunds)}}]}""";

    private static string Refund(string id, Guid refundId) =>
        """{"id":"ID","object":"refund","amount":500,"currency":"eur","status":"succeeded","payment_intent":"pi_1","metadata":{"fridgefork_refund_id":"OURS"}}"""
            .Replace("ID", id, StringComparison.Ordinal).Replace("OURS", refundId.ToString("D"), StringComparison.Ordinal);

    private static async Task<(GatewayRefund? Made, Exception? Thrown, RefundStub Stub)> RefundAsync(
        HttpStatusCode createStatus, string createBody, HttpStatusCode listStatus = HttpStatusCode.OK, string? listBody = null)
    {
        var stub = new RefundStub(createStatus, createBody, listStatus, listBody ?? List());
        using var gateway = new StripePaymentGateway(
            new BillingOptions { Stripe = new StripeBillingOptions { SecretKey = "sk_test_not_a_real_key", WebhookSecret = "whsec_test" } },
            TimeProvider.System,
            NullLogger<StripePaymentGateway>.Instance);
        var client = new StripeClient(
            "sk_test_not_a_real_key", httpClient: new SystemNetHttpClient(new HttpClient(stub), maxNetworkRetries: 0, enableTelemetry: false));
        typeof(StripePaymentGateway).GetField("_client", BindingFlags.Instance | BindingFlags.NonPublic).ShouldNotBeNull().SetValue(gateway, client);

        try
        {
            return (await gateway.RefundAsync("pi_1", 5m, "EUR", RefundId, Token), null, stub);
        }
        catch (PaymentProviderException ex)
        {
            return (null, ex, stub);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    public async Task T13_AServerError_WhenTheListHasOurRefund_IsThatRefund(HttpStatusCode status, bool htmlBody)
    {
        var body = htmlBody ? "<html><body>Service unavailable</body></html>" : Error("api_error");

        var (made, thrown, stub) = await RefundAsync(
            status, body, listBody: List(Refund("re_other", Guid.NewGuid()), Refund("re_ours", RefundId)));

        thrown.ShouldBeNull();
        made.ShouldNotBeNull().ProviderRefundId.ShouldBe("re_ours");
        made.RefundId.ShouldBe(RefundId);
        made.Amount.ShouldBe(5m);
        made.Status.ShouldBe(RefundStatus.Succeeded);
        stub.Calls.ShouldBe([HttpMethod.Post, HttpMethod.Get]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T13_AServerError_WhenTheListDoesNotHaveOurRefund_IsARefusal(bool listHasAnotherRefund)
    {
        var list = listHasAnotherRefund ? List(Refund("re_other", Guid.NewGuid())) : List();

        var (made, thrown, stub) = await RefundAsync(HttpStatusCode.InternalServerError, Error("api_error"), listBody: list);

        made.ShouldBeNull();
        thrown.ShouldNotBeNull().ShouldNotBeOfType<PaymentProviderUnreachableException>("nothing was refunded");
        stub.Calls.ShouldBe([HttpMethod.Post, HttpMethod.Get]);
    }

    [Fact]
    public async Task T13_AServerError_WhenTheListFailsToo_IsAnUnknownOutcome()
    {
        var (made, thrown, stub) = await RefundAsync(
            HttpStatusCode.InternalServerError, Error("api_error"), HttpStatusCode.InternalServerError, Error("api_error"));

        made.ShouldBeNull();
        thrown.ShouldBeOfType<PaymentProviderUnreachableException>();
        stub.Calls.ShouldBe([HttpMethod.Post, HttpMethod.Get]);
    }

    [Fact]
    public async Task T13_AConflict_IsAnUnknownOutcome_WithoutAListCall()
    {
        var (made, thrown, stub) = await RefundAsync(HttpStatusCode.Conflict, Error("idempotency_error"));

        made.ShouldBeNull();
        thrown.ShouldBeOfType<PaymentProviderUnreachableException>();
        stub.Calls.ShouldBe([HttpMethod.Post]);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task T13_AnotherClientError_IsARefusal_WithoutAListCall(HttpStatusCode status)
    {
        var (made, thrown, stub) = await RefundAsync(status, Error("invalid_request_error"));

        made.ShouldBeNull();
        thrown.ShouldNotBeNull().ShouldNotBeOfType<PaymentProviderUnreachableException>();
        stub.Calls.ShouldBe([HttpMethod.Post]);
    }
}

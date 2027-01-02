using System.Reflection;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Billing;
using FridgeFork.Infrastructure.Payments;
using Microsoft.Extensions.Logging.Abstractions;
using Stripe;

namespace FridgeFork.Application.Tests.Billing;

/// <summary>
/// The Stripe gateway against an HTTP handler that fails: no answer from Stripe is an unknown outcome, a caller that cancels is
/// still a cancellation. Nothing leaves the process.
/// </summary>
public sealed class StripeConnectionLostTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class FailingHandler(Func<CancellationToken, Exception> failure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(failure(cancellationToken));
    }

    private static StripePaymentGateway Gateway(Func<CancellationToken, Exception> failure)
    {
        var gateway = new StripePaymentGateway(
            new BillingOptions { Stripe = new StripeBillingOptions { SecretKey = "sk_test_not_a_real_key", WebhookSecret = "whsec_test" } },
            TimeProvider.System,
            NullLogger<StripePaymentGateway>.Instance);
        var client = new StripeClient(
            "sk_test_not_a_real_key",
            httpClient: new SystemNetHttpClient(new HttpClient(new FailingHandler(failure)), maxNetworkRetries: 0, enableTelemetry: false));
        typeof(StripePaymentGateway).GetField("_client", BindingFlags.Instance | BindingFlags.NonPublic).ShouldNotBeNull().SetValue(gateway, client);
        return gateway;
    }

    [Theory]
    [InlineData("http")]
    [InlineData("io")]
    [InlineData("timeout")]
    public async Task NoAnswerFromStripe_IsUnreachable(string kind)
    {
        using var gateway = Gateway(_ => kind switch
        {
            "http" => new HttpRequestException("connection refused (test)"),
            "io" => new IOException("connection reset (test)"),
            _ => new TaskCanceledException("timed out (test)", new TimeoutException()),
        });

        await Should.ThrowAsync<PaymentProviderUnreachableException>(() => gateway.CancelAtPeriodEndAsync("sub_1", Token));
    }

    [Fact]
    public async Task ACancellationByTheCaller_StaysACancellation()
    {
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var gateway = Gateway(token =>
        {
            caller.Cancel();
            return new TaskCanceledException("cancelled (test)", null, token);
        });

        var thrown = await Should.ThrowAsync<Exception>(() => gateway.CancelAtPeriodEndAsync("sub_1", caller.Token));

        thrown.ShouldBeAssignableTo<OperationCanceledException>();
    }
}

using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Email;
using FridgeFork.Infrastructure.Payments;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>Makes one chosen member of <see cref="IUserAdministration"/> fail exactly once, then work again.</summary>
public sealed class FailOnce
{
    private string? _armed;

    /// <summary>True once the armed member was called and threw.</summary>
    public bool Fired { get; private set; }

    public void Arm(string member)
    {
        Fired = false;
        Volatile.Write(ref _armed, member);
    }

    internal void Check(string member)
    {
        // Compared by value (CompareExchange alone compares references); the exchange lets exactly one call disarm and fail.
        if (Volatile.Read(ref _armed) is { } armed && armed == member
            && ReferenceEquals(Interlocked.CompareExchange(ref _armed, null, armed), armed))
        {
            Fired = true;
            throw new InvalidOperationException($"Injected failure of {member} (test).");
        }
    }
}

/// <summary>Forwards every <see cref="IUserAdministration"/> call to the real store, after <see cref="FailOnce"/>.</summary>
public class FailingUserAdministration : DispatchProxy
{
    private IUserAdministration _inner = null!;
    private FailOnce _failure = null!;

    public static IUserAdministration Wrap(IUserAdministration inner, FailOnce failure)
    {
        var proxy = Create<IUserAdministration, FailingUserAdministration>();
        var self = (FailingUserAdministration)(object)proxy;
        self._inner = inner;
        self._failure = failure;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        _failure.Check(targetMethod.Name);
        try
        {
            return targetMethod.Invoke(_inner, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}

/// <summary>The capturing sender behind a slow transport (as real SMTP is), so concurrent senders really overlap.</summary>
public sealed class SlowEmailSender(CapturingEmailSender inner) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
        await inner.SendAsync(message, ct);
    }
}

/// <summary>Signed fake webhook deliveries sent to the real webhook endpoint, one at a time or all at once.</summary>
public abstract class WebhookTestBase(SqlServerFixture database) : BillingTestBase(database)
{
    protected const string Webhook = "/api/v1/billing/webhooks/stripe";

    protected FakePaymentGateway Fake => App.Factory.Services.GetRequiredService<FakePaymentGateway>();

    /// <summary>Decorates the registered user store so <paramref name="failure"/> can break one call of it.</summary>
    protected static Action<IServiceCollection> Breakable(FailOnce failure) => services =>
    {
        var real = services.Last(d => d.ServiceType == typeof(IUserAdministration));
        services.Remove(real);
        services.AddScoped(provider => FailingUserAdministration.Wrap(
            (IUserAdministration)ActivatorUtilities.CreateInstance(provider, real.ImplementationType!), failure));
    };

    protected static void SlowMail(IServiceCollection services)
    {
        foreach (var registered in services.Where(d => d.ServiceType == typeof(IEmailSender)).ToList())
        {
            services.Remove(registered);
        }

        services.AddSingleton<IEmailSender>(provider => new SlowEmailSender(provider.GetRequiredService<CapturingEmailSender>()));
    }

    protected async Task<(HttpStatusCode Status, string Body)> DeliverAsync(FakeWebhookDelivery delivery)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Webhook)
        {
            Content = new StringContent(delivery.Body, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Stripe-Signature", delivery.Signature);
        using var response = await App.Client.SendAsync(request, Token);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Token));
    }

    protected async Task ShouldSucceedAsync(FakeWebhookDelivery delivery)
    {
        var (status, body) = await DeliverAsync(delivery);
        ((int)status).ShouldBeInRange(200, 299, body);
    }

    protected async Task ShouldFailAsync(FakeWebhookDelivery delivery)
    {
        var (status, body) = await DeliverAsync(delivery);
        ((int)status).ShouldBeGreaterThanOrEqualTo(500, "the injected failure must make the provider retry: " + body);
    }

    /// <summary>All deliveries wait on one gate and are then sent together.</summary>
    protected async Task<(HttpStatusCode Status, string Body)[]> DeliverTogetherAsync(IReadOnlyList<FakeWebhookDelivery> deliveries)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = deliveries.Select(async delivery =>
        {
            await gate.Task.WaitAsync(Token);
            return await DeliverAsync(delivery);
        }).ToArray();
        gate.SetResult();
        return await Task.WhenAll(tasks);
    }

    /// <summary>
    /// Completes a checkout at the fake provider and returns every event of the purchase, including
    /// <c>customer.subscription.created</c> (which the fake itself only emits for trials). Nothing is delivered yet.
    /// </summary>
    protected async Task<List<FakeWebhookDelivery>> PurchaseEventsAsync(string checkoutId)
    {
        var deliveries = Fake.Simulate(checkoutId, FakeCheckoutOutcome.Paid).ToList();
        if (!deliveries.Any(d => d.Body.Contains("customer.subscription.created", StringComparison.Ordinal))
            && (await Fake.GetCheckoutAsync(checkoutId, Token))?.ProviderSubscriptionId is { } subscriptionId)
        {
            deliveries.Add(Fake.CreateDelivery("evt_test_" + Guid.NewGuid().ToString("N"), "customer.subscription.created", subscriptionId));
        }

        return deliveries;
    }
}

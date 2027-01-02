using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Infrastructure.Payments;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>
/// Puts another writer in the middle of an action: a test step that runs <b>once</b>, right after a chosen member of
/// <see cref="IPaymentGateway"/> or <see cref="IBillingStore"/> has returned its result and before the caller gets it.
/// <para>
/// The other writer (a webhook delivery, a withdrawal, a database change) is started and waited for until it is done or
/// <see cref="Patience"/> has passed; then the action goes on. So one test is valid for both kinds of code: without a lock the
/// other writer finishes in the middle; with a lock that the action holds there, it runs right after.
/// </para>
/// </summary>
public sealed class Interleave
{
    /// <summary>How long the action waits for the other writer before it goes on.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

    private Armed? _armed;
    private Task? _other;

    private sealed record Armed(string Member, Func<Task> Step);

    /// <summary>True once the armed member was called.</summary>
    public bool Fired { get; private set; }

    /// <summary>Runs <paramref name="step"/> (and waits for all of it) after the next call of <paramref name="member"/>.</summary>
    public void After(string member, Func<Task> step)
    {
        Fired = false;
        _other = null;
        Volatile.Write(ref _armed, new Armed(member, step));
    }

    /// <summary>Starts <paramref name="writer"/> after the next call of <paramref name="member"/> and gives it <see cref="Patience"/>.</summary>
    public void During(string member, Func<Task> writer) =>
        After(member, async () =>
        {
            _other = writer();
            _ = await Task.WhenAny(_other, Task.Delay(Patience));
        });

    /// <summary>Signed deliveries, one after another, as the writer in the middle; every one must be accepted.</summary>
    public void DeliverDuring(
        string member,
        Func<FakeWebhookDelivery, Task<(HttpStatusCode Status, string Body)>> deliver,
        params FakeWebhookDelivery[] deliveries) =>
        During(member, async () =>
        {
            foreach (var delivery in deliveries)
            {
                var (status, body) = await deliver(delivery);
                ((int)status).ShouldBeInRange(200, 299, "the webhook in the middle: " + body);
            }
        });

    /// <summary>Waits for the other writer to finish. Fails when the armed member was never called (the test would prove nothing).</summary>
    public async Task FinishAsync()
    {
        Fired.ShouldBeTrue($"the other writer never ran: '{_armed?.Member}' was not called");
        if (_other is not null)
        {
            await _other;
        }
    }

    internal Func<Task>? Take(string member)
    {
        var armed = Volatile.Read(ref _armed);
        if (armed is null || armed.Member != member || !ReferenceEquals(Interlocked.CompareExchange(ref _armed, null, armed), armed))
        {
            return null;
        }

        Fired = true;
        return armed.Step;
    }

    /// <summary>Wraps the billing store and the payment gateway of the API under test.</summary>
    public static Action<IServiceCollection> Wire(Interleave hook) => services =>
    {
        var real = services.Last(d => d.ServiceType == typeof(IBillingStore));
        services.Remove(real);
        services.AddScoped(provider => InterleaveProxy.Wrap(
            (IBillingStore)ActivatorUtilities.CreateInstance(provider, real.ImplementationType!), hook));
        services.RemoveAll<IPaymentGateway>();
        services.AddSingleton(provider => InterleaveProxy.Wrap<IPaymentGateway>(provider.GetRequiredService<FakePaymentGateway>(), hook));
    };
}

/// <summary>Forwards every call of <c>T</c> to the real service and runs the armed <see cref="Interleave"/> step after it.</summary>
public class InterleaveProxy : DispatchProxy
{
    private object _inner = null!;
    private Interleave _hook = null!;

    public static T Wrap<T>(T inner, Interleave hook)
        where T : class
    {
        var proxy = Create<T, InterleaveProxy>();
        var self = (InterleaveProxy)(object)proxy;
        self._inner = inner;
        self._hook = hook;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        object? result;
        try
        {
            result = targetMethod.Invoke(_inner, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }

        var returns = targetMethod.ReturnType;
        if (!typeof(Task).IsAssignableFrom(returns) || _hook.Take(targetMethod.Name) is not { } step)
        {
            return result;
        }

        if (!returns.IsGenericType)
        {
            return ThenAsync((Task)result!, step);
        }

        return typeof(InterleaveProxy)
            .GetMethod(nameof(ThenResultAsync), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(returns.GetGenericArguments()[0])
            .Invoke(null, [result, step]);
    }

    private static async Task ThenAsync(Task inner, Func<Task> step)
    {
        await inner;
        await step();
    }

    private static async Task<TResult> ThenResultAsync<TResult>(Task<TResult> inner, Func<Task> step)
    {
        var result = await inner;
        await step();
        return result;
    }
}

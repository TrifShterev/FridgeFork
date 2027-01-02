using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Infrastructure.Payments;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Api.IntegrationTests.Billing;

/// <summary>
/// The billing store and the payment gateway of the API behind both test proxies: <see cref="Fault"/> throws <b>instead of</b>
/// a call, <see cref="Interleave"/> runs a step <b>after</b> it.
/// </summary>
internal static class BillingFaults
{
    public static Action<IServiceCollection> Wire(Fault fault, Interleave hook) => services =>
    {
        var real = services.Last(d => d.ServiceType == typeof(IBillingStore));
        services.Remove(real);
        services.AddScoped(provider => ArmedProxy.Wrap(
            InterleaveProxy.Wrap((IBillingStore)ActivatorUtilities.CreateInstance(provider, real.ImplementationType!), hook), fault));
        services.RemoveAll<IPaymentGateway>();
        services.AddSingleton(provider => ArmedProxy.Wrap(
            InterleaveProxy.Wrap<IPaymentGateway>(provider.GetRequiredService<FakePaymentGateway>(), hook), fault));
    };

    /// <summary>Only the next call of <paramref name="member"/> throws.</summary>
    public static void ArmOnce(this Fault fault, string member, Func<Exception> exception) =>
        fault.Arm(member, () =>
        {
            fault.Disarm();
            return exception();
        });
}

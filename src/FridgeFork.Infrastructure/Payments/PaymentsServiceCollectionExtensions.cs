using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Application.Billing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Infrastructure.Payments;

/// <summary>The application-api DI seam for <c>Infrastructure/Payments</c>.</summary>
public static class PaymentsServiceCollectionExtensions
{
    /// <summary>
    /// Registers the <see cref="IPaymentGateway"/> singleton chosen by <see cref="BillingOptions.Provider"/> when it is first
    /// resolved (so test hosts override <c>Billing:*</c> per host): <see cref="FakePaymentGateway"/> (the default) or
    /// <see cref="StripePaymentGateway"/>. The fake is also registered as itself, for the Testing-only simulation endpoint.
    /// Also the renewal-link token protector (ASP.NET Core Data Protection). Nothing is read, constructed or called here
    /// (the build-time OpenAPI run builds this container). <see cref="IBillingStore"/> comes from <c>AddPersistence()</c>.
    /// </summary>
    public static IServiceCollection AddPayments(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<FakePaymentGateway>();
        services.TryAddSingleton<StripePaymentGateway>();
        services.TryAddSingleton<IPaymentGateway>(provider =>
            provider.GetRequiredService<BillingOptions>().Provider == BillingProvider.Stripe
                ? provider.GetRequiredService<StripePaymentGateway>()
                : provider.GetRequiredService<FakePaymentGateway>());

        services.AddDataProtection();
        services.TryAddSingleton<IRenewalLinkTokens, DataProtectionRenewalLinkTokens>();
        services.TryAddSingleton<IBusinessCheckoutTokens, DataProtectionBusinessCheckoutTokens>();
        return services;
    }
}

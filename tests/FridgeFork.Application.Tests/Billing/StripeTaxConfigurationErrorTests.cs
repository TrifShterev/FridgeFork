using FridgeFork.Infrastructure.Payments;

namespace FridgeFork.Application.Tests.Billing;

/// <summary>Which Stripe errors mean the account's tax set-up is incomplete (503 tax-not-configured) rather than a provider failure (502).</summary>
public sealed class StripeTaxConfigurationErrorTests
{
    [Theory]
    [InlineData("invalid_request_error", "stripe_tax_inactive", null, true)]
    [InlineData("invalid_request_error", "stripe_tax_inactive", "anything", true)]
    [InlineData("invalid_request_error", null, "You must set a head office address in your tax settings.", true)]
    [InlineData("invalid_request_error", null, "Please add an origin address before using Stripe Tax.", true)]
    [InlineData("invalid_request_error", null, "Stripe Tax is not activated. Activate it in your settings.", true)]
    [InlineData("invalid_request_error", null, "Stripe Tax must be activated first.", true)]
    [InlineData("invalid_request_error", "customer_tax_location_invalid", "The customer location is invalid.", false)]
    [InlineData("invalid_request_error", "taxes_calculation_failed", "Tax calculation failed.", false)]
    [InlineData("invalid_request_error", null, "No such price.", false)]
    [InlineData("invalid_request_error", null, null, false)]
    [InlineData("card_error", "stripe_tax_inactive", "head office", false)]
    [InlineData("api_error", null, "Stripe Tax is not activated. Activate it in settings.", false)]
    [InlineData(null, "stripe_tax_inactive", null, false)]
    public void IsTaxConfigurationError_SeparatesAccountTaxSetUpFromOtherErrors(string? type, string? code, string? message, bool expected) =>
        StripePaymentGateway.IsTaxConfigurationError(type, code, message).ShouldBe(expected);
}

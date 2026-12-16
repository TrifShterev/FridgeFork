using FridgeFork.Application.Abstractions.Billing;
using FridgeFork.Infrastructure.Payments;

namespace FridgeFork.Application.Tests.Billing;

/// <summary>Which Stripe errors mean "choose another billing country" (400 billing-country-unsupported) rather than a provider failure (502).</summary>
public sealed class StripeCountryRejectionTests
{
    [Theory]
    [InlineData("invalid_request_error", "customer_tax_location_invalid", null, true)]
    [InlineData("invalid_request_error", "postal_code_invalid", null, true)]
    [InlineData("invalid_request_error", null, "customer_details[address][postal_code]", true)]
    [InlineData("invalid_request_error", null, "customer_details[address]", true)]
    [InlineData("invalid_request_error", null, "customer_details[ip_address]", true)]
    [InlineData("invalid_request_error", null, "address[country]", true)]
    [InlineData("invalid_request_error", null, "address", true)]
    [InlineData("invalid_request_error", "parameter_invalid_empty", "customer_details[address][country]", true)]
    // Fall-through to the 502 mapping.
    [InlineData("invalid_request_error", null, "line_items[0][price]", false)]
    [InlineData("invalid_request_error", "resource_missing", "price", false)]
    [InlineData("invalid_request_error", null, null, false)]
    [InlineData("invalid_request_error", "taxes_calculation_failed", null, false)]
    [InlineData("api_error", "customer_tax_location_invalid", null, false)]
    [InlineData("card_error", null, "address[country]", false)]
    [InlineData(null, "postal_code_invalid", null, false)]
    public void IsCountryRejection_OnlyForLocationErrors(string? type, string? code, string? param, bool expected) =>
        StripePaymentGateway.IsCountryRejection(type, code, param).ShouldBe(expected);

    [Theory]
    [InlineData("bg", "BG")]
    [InlineData(" fi ", "FI")]
    [InlineData("De", "DE")]
    [InlineData("XX", "XX")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    [InlineData("B", null)]
    [InlineData("BGR", null)]
    [InlineData("1A", null)]
    [InlineData("Б1", null)]
    public void BillingCountry_Normalize(string? value, string? expected) =>
        BillingCountry.Normalize(value).ShouldBe(expected);
}
